using System;
using System.Collections.Generic;

namespace OmsiMapEditor.OMSI
{
    /// <summary>What inserting a road piece did, step by step in order, for one undo step; or what stopped it.</summary>
    public sealed class OmsiRoadPieceInsertionResult
    {
        internal OmsiRoadPieceInsertionResult()
        {
        }

        /// <summary>Each an <see cref="OmsiSplineChange"/> or an <see cref="OmsiObjectChange"/>; undo them in reverse order, as one step.</summary>
        public IReadOnlyList<object> Steps { get; internal set; } = new object[0];

        /// <summary>The placed piece, or null when nothing changed.</summary>
        public OmsiObjectRecord Piece { get; internal set; }

        /// <summary>The piece's object file, relative to the installation; null when it was not written.</summary>
        public string AssetPath { get; internal set; }

        /// <summary>The side road built from the port, or null.</summary>
        public OmsiSplineChange SideRoad { get; internal set; }

        /// <summary>References that stop cutting the main road, such as objects on it or timetables naming it.</summary>
        public IReadOnlyList<OmsiReference> Blockers { get; internal set; } = new OmsiReference[0];

        /// <summary>Why the piece was refused, such as a chrono variant or a height difference; null otherwise.</summary>
        public string Problem { get; internal set; }

        public List<string> Warnings { get; } = new List<string>();
        public bool Succeeded => Piece != null;
    }

    /// <summary>What making a placed road piece again did, or what stopped it (nothing changed then).</summary>
    public sealed class OmsiRoadPieceRebuildResult
    {
        internal OmsiRoadPieceRebuildResult()
        {
        }

        /// <summary>The one step that gives the piece its new object file and renumbers rules, tracks and station links; null when stopped.</summary>
        public OmsiObjectChange Change { get; internal set; }

        public string AssetPath { get; internal set; }

        /// <summary>Why nothing changed: rules, tracks or station links on paths the piece no longer has, or a chrono variant.</summary>
        public List<string> Blockers { get; } = new List<string>();

        /// <summary>Rules removed with their paths, and similar notes.</summary>
        public List<string> Warnings { get; } = new List<string>();

        public bool Succeeded => Change != null;
    }

    public sealed partial class OmsiMapSession
    {
        /// <summary>
        /// Inserts a planned road piece (ADR 106, M1 step 7) as one undo step: cuts the main spline exactly at both ends of the piece, with no
        /// short leads, since the piece's ends lie on the cuts with the road's position, heading, height, gradient and cant; keeps the chain
        /// offset of the road after the piece, so its texture runs on; places the object at the end of its tile; and builds the side road from
        /// the port, leaving with its heading, height and gradient, to the end <paramref name="sideRoad"/> asks for. Every check, the side
        /// road's plan included, runs before anything changes; the piece's files are written to the installation
        /// (<see cref="OmsiGeneratedObjectStore.Write"/>) only after the cut, right before placing it.
        /// Refused with <see cref="OmsiRoadPieceInsertionResult.Problem"/>, and nothing changes, when the plan has a problem (such as a height
        /// difference from 3 m on), the side road cannot be planned, a chrono variant is edited, or the main spline comes from a chrono variant
        /// or is named by a chrono change. Objects riding on the part to cut and timetables naming it are returned as blockers. When a step
        /// fails, the steps before it are taken back, a piece folder written for it is removed, and the failure is thrown.
        /// </summary>
        /// <param name="sideRoad">The side road's end, height mode and shape; a copy starts at the port, the request itself is not changed.</param>
        /// <param name="sideEndJoin">A free spline end the side road runs into, or null.</param>
        public OmsiRoadPieceInsertionResult InsertRoadPiece(OmsiMapSummary summary, OmsiRoadPieceInsertionPlan plan, string projectName, OmsiRoadRequest sideRoad,
            OmsiSplineEnd sideEndJoin = null, bool sideAlignsTerrain = false, IOmsiTerrainHeights terrain = null)
        {
            if (summary == null)
                throw new ArgumentNullException(nameof(summary));
            if (plan == null)
                throw new ArgumentNullException(nameof(plan));
            if (sideRoad == null)
                throw new ArgumentNullException(nameof(sideRoad));
            RequireWorkspace();
            var result = new OmsiRoadPieceInsertionResult();
            result.Warnings.AddRange(plan.Warnings);
            if (!plan.CanInsert)
            {
                result.Problem = plan.Problem ?? "The road piece could not be built: " + string.Join(" ", plan.Model?.Errors ?? new List<string>());
                return result;
            }
            if (EditedVariant != null)
            {
                result.Problem = "Junctions are not made in a chrono variant: the road is built without one.";
                return result;
            }
            var spline = Find(summary, plan.Spline.Id, out var tile);
            if (spline == null)
            {
                result.Problem = "Spline " + Int(plan.Spline.Id) + " is no longer in the map; plan the junction again.";
                return result;
            }
            if (OriginOf(spline) != null)
            {
                result.Problem = "Road " + Int(spline.Id) + " comes from a chrono variant; no junction is made on it.";
                return result;
            }
            if (!SameGeometry(spline, plan.Spline))
            {
                result.Problem = "Spline " + Int(spline.Id) + " changed since the junction was planned; plan it again.";
                return result;
            }

            // Checked before anything is written: what names the spline (besides its neighbours) stops the cut.
            var blockers = new List<OmsiReference>();
            foreach (var reference in BuildReferenceIndex().To(spline.Id))
            {
                if (reference.Kind == SplineNeighbourReference)
                    continue;
                if (reference.Kind.IndexOf("chrono", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    result.Problem = "Road " + Int(spline.Id) + " is named by a chrono change (" + reference + "); no junction is made on it.";
                    return result;
                }
                blockers.Add(reference);
            }
            if (blockers.Count > 0)
            {
                result.Blockers = blockers;
                return result;
            }
            if (spline.AlignsTerrain && !ShapesTerrain(spline))
            {
                result.Problem = "Roads of the original map with terrain alignment cannot be cut yet: their terrain would change.";
                return result;
            }
            var installation = InstallationRoot();
            if (installation == null)
            {
                result.Problem = "The OMSI installation that holds the map was not found; the piece cannot be written.";
                return result;
            }

            var expectedChain = spline.ChainOffset.HasValue ? spline.ChainOffset.Value + plan.CutEnd : (double?)null;
            var chain = OmsiSplineChain.Around(summary, tile, spline, plan.CutEnd - plan.CutStart + 10.0);
            chain.FrameAt(plan.CutEnd, out var cutEnd, out _, out _);
            // The side road starts at the port, known from the plan, so it is planned before anything changes; the caller's request stays as it was.
            var request = sideRoad.Copy();
            request.StartX = plan.PortPosition.X;
            request.StartY = plan.PortPosition.Y;
            request.StartHeadingDegrees = plan.PortHeadingDegrees;
            request.StartHeight = plan.PortHeight;
            request.StartGradientPercent = plan.PortGradientPercent;
            var road = OmsiRoadPlanner.Plan(request, terrain);
            if (road.HasErrors || road.Pieces.Count == 0)
            {
                result.Problem = "The side road cannot be built from the junction: " + string.Join(" ", road.Issues.ConvertAll(issue => issue.Message));
                return result;
            }

            var steps = new List<object>();
            string assetPath = null;
            try
            {
                var cut = CutOut(summary, chain, plan.CutStart, plan.CutEnd, steps);
                if (cut != null)
                {
                    Revert(summary, steps);
                    result.Blockers = cut;
                    return result;
                }
                KeepChainAfterPiece(summary, cutEnd, expectedChain, steps);
                assetPath = OmsiGeneratedObjectStore.Write(installation, projectName, "Road piece " + Int(spline.Id), plan.Model.Generated);
                var placed = PlaceObject(summary, plan.ObjectTile, assetPath, plan.LocalX, plan.LocalY, plan.Height, plan.HeadingDegrees);
                steps.Add(placed);
                var side = CreateRoad(summary, road, plan.SideProfilePath, null, sideEndJoin, sideAlignsTerrain);
                steps.Add(side);
                foreach (var issue in road.Issues)
                    result.Warnings.Add(issue.Message);
                result.SideRoad = side;
                result.Steps = steps;
                result.Piece = placed.Record;
                result.AssetPath = assetPath;
                return result;
            }
            catch (Exception failure)
            {
                // The failure is thrown as it was; when taking back the steps before it fails too, both are reported together.
                RollBackAfter(failure, () =>
                {
                    Revert(summary, steps);
                    OmsiGeneratedObjectStore.Remove(installation, assetPath);
                });
                throw;
            }
        }

        /// <summary>
        /// Gives the road starting at the piece's end the chain offset it had there before the cut (the chain before plus the cut's distance),
        /// so its texture runs on from the piece's; rows along it move back by as much, so their objects stay. Null when nothing changes.
        /// </summary>
        private void KeepChainAfterPiece(OmsiMapSummary summary, OmsiMapPoint cutEnd, double? expected, List<object> steps)
        {
            if (!expected.HasValue)
                return;
            var start = OmsiSplineEnd.FindFree(summary, cutEnd.X, cutEnd.Y, 0.05);
            if (start == null || start.AtEnd || !start.Spline.ChainOffset.HasValue)
                return;
            var spline = start.Spline;
            var tile = start.Tile;
            var shift = expected.Value - spline.ChainOffset.Value;
            if (Math.Abs(shift) < 1e-4)
                return;
            var workspace = RequireWorkspace();
            var path = OmsiRelativePath.Normalize(tile.FileName);
            var before = workspace.ReadAllBytes(path);
            var file = OmsiRecordFile.Parse(before, OmsiTileRecordLayouts.Instance);
            var index = tile.Splines.IndexOf(spline);
            foreach (var view in OmsiTileRecords.Of<OmsiSplineView>(file))
                if (view.Id == spline.Id)
                    view.ChainOffset = expected.Value;
            foreach (var view in OmsiTileRecords.Of<OmsiSplineAttachmentView>(file))
                if (view.SplineIndex == index)
                    view.StartDistance += shift;
            var change = new OmsiSplineChange(OmsiSplineChangeKind.ChainOffsets);
            change.Files.Add(new OmsiObjectChange.FileState { RelativePath = path, Before = before, After = file.ToBytes() });
            change.Tiles.Add(tile);
            change.SplineIds.Add(spline.Id);
            WriteFiles(change.Files, false);
            // Added before the summary is brought up to date, so a failure there still takes the written file back.
            steps.Add(change);
            RefreshSplines(summary, change);
        }

        private static bool SameGeometry(OmsiSplineRecord left, OmsiSplineRecord right)
        {
            return Math.Abs(left.LengthMeters - right.LengthMeters) < 1e-6 && Math.Abs(left.LocalX - right.LocalX) < 1e-6 &&
                   Math.Abs(left.LocalY - right.LocalY) < 1e-6 && Math.Abs(left.HeadingDegrees - right.HeadingDegrees) < 1e-6 &&
                   Math.Abs(left.RadiusMeters - right.RadiusMeters) < 1e-6 && Math.Abs(left.Height - right.Height) < 1e-6 &&
                   Math.Abs(left.EndHeight - right.EndHeight) < 1e-6 &&
                   string.Equals(left.AssetPath, right.AssetPath, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Puts a road piece made again (<paramref name="model"/>, built from the placed piece's definition with its path keys) in place of the
        /// placed one, as one undo step, and renumbers what names its paths (ADR 106, M1 step 6): the [rule] and [kill_rule] records after it,
        /// the [track_entry]s of every track (.ttr) and the [stnlink_entry]s of StnLinks.cfg, with the new path lengths and the tile-wide path
        /// numbers of later elements. Every file is checked first; when anything names a path the piece no longer has, or the piece's paths
        /// before had no keys while it has rules, nothing is written, the object files included, and the reasons come back as blockers.
        /// </summary>
        public OmsiRoadPieceRebuildResult RebuildRoadPiece(OmsiMapSummary summary, OmsiTileSummary tile, OmsiObjectRecord piece, OmsiRoadPieceModel model,
            string projectName)
        {
            if (summary == null)
                throw new ArgumentNullException(nameof(summary));
            if (tile == null)
                throw new ArgumentNullException(nameof(tile));
            if (piece == null)
                throw new ArgumentNullException(nameof(piece));
            if (model == null)
                throw new ArgumentNullException(nameof(model));
            if (!model.IsBuilt || model.Paths == null)
                throw new ArgumentException("The piece made again was not built: " + string.Join(" ", model.Errors), nameof(model));
            var workspace = RequireWorkspace();
            var result = new OmsiRoadPieceRebuildResult();
            if (EditedVariant != null)
            {
                result.Blockers.Add("Road pieces are not made again in a chrono variant.");
                return result;
            }
            var mapping = model.Paths.Mapping;
            var lengths = model.Paths.Lengths;
            var tilePath = OmsiRelativePath.Normalize(tile.FileName);
            var tileBefore = workspace.ReadAllBytes(tilePath);
            var tileFile = OmsiRecordFile.Parse(tileBefore, OmsiTileRecordLayouts.Instance);
            var view = FindObject(tileFile, piece.Id, tile.FileName);
            var config = OmsiRecordFile.Parse(workspace.ReadAllBytes(GlobalConfigFileName), OmsiGlobalConfigLayouts.Instance);
            var tileIndex = TileIndexOf(config, tilePath);

            // All checks first.
            var rules = OmsiPathKeys.RemapRules(tileBefore, tileFile.Records.IndexOf(view.Record), mapping);
            result.Blockers.AddRange(rules.Blockers);
            result.Warnings.AddRange(rules.Warnings);
            int? numberBase = null;
            var count = AssetPathCount;
            if (count != null && OmsiTilePathNumbers.Of(tileFile, count).TryGetValue(piece.Id, out var first))
                numberBase = first;
            else
                result.Warnings.Add("The tile-wide path numbers in " + tilePath + " cannot be told; tracks keep the numbers of later elements.");
            var timetables = new List<KeyValuePair<string, OmsiPathRemapResult>>();
            var files = new List<string>(workspace.EnumerateFiles(TimetableFolder, "*.ttr", false));
            var links = TimetableFolder + "\\StnLinks.cfg";
            if (workspace.FileExists(links))
                files.Add(links);
            foreach (var file in files)
            {
                if (!workspace.FileExists(file))
                    continue;
                var remapped = OmsiPathKeys.RemapTimetable(workspace.ReadAllBytes(file), file, tileIndex, piece.Id, mapping, lengths, numberBase);
                result.Blockers.AddRange(remapped.Blockers);
                result.Warnings.AddRange(remapped.Warnings);
                if (remapped.Bytes != null)
                    timetables.Add(new KeyValuePair<string, OmsiPathRemapResult>(file, remapped));
            }
            if (result.Blockers.Count > 0)
                return result;

            var installation = InstallationRoot();
            if (installation == null)
            {
                result.Blockers.Add("The OMSI installation that holds the map was not found; the piece cannot be written.");
                return result;
            }
            var assetPath = OmsiGeneratedObjectStore.Write(installation, projectName, "Road piece " + Int(piece.Id), model.Generated);
            result.AssetPath = assetPath;

            var after = OmsiRecordFile.Parse(rules.Bytes ?? tileBefore, OmsiTileRecordLayouts.Instance);
            FindObject(after, piece.Id, tile.FileName).AssetPath = assetPath;
            var listIndex = tile.Objects.IndexOf(piece);
            var change = new OmsiObjectChange(OmsiObjectChangeKind.Replacement, tile, piece, listIndex < 0 ? tile.Objects.Count : listIndex)
            {
                AssetBefore = piece.AssetPath, AssetAfter = assetPath, RulesBefore = new List<OmsiPathRule>(piece.Rules), RulesAfter = new List<OmsiPathRule>()
            };
            foreach (var rule in piece.Rules)
            {
                var index = mapping.NewIndexOf(rule.PathIndex);
                if (index >= 0)
                    change.RulesAfter.Add(new OmsiPathRule(index, rule.Name, rule.Value, rule.Extra) { Kills = rule.Kills });
            }
            AddFile(change, tilePath, tileBefore, after.ToBytes());
            foreach (var pair in timetables)
                AddFile(change, pair.Key, workspace.ReadAllBytes(pair.Key), pair.Value.Bytes);
            WriteFiles(change, false);
            piece.AssetPath = assetPath;
            SetRules(piece, change.RulesAfter);
            result.Change = change;
            return result;
        }
    }
}
