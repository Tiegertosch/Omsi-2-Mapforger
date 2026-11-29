using System;
using System.Collections.Generic;
using System.Globalization;

namespace OmsiMapEditor.OMSI
{
    /// <summary>
    /// How a road piece with one mouth (ADR 106, M1 step 7) would sit in a road: the part of the main spline it replaces, its definition and
    /// built model, the object's place, the port the side road starts at and the height check. <see cref="Problem"/> says why it cannot go there.
    /// </summary>
    public sealed class OmsiRoadPieceInsertionPlan
    {
        /// <summary>The main spline's tile and the spline as it was planned on (kept, so the piece can be made again from it).</summary>
        public OmsiTileSummary Tile { get; internal set; }

        public OmsiSplineRecord Spline { get; internal set; }

        /// <summary>Where the side road meets the main road's centre line, in metres along the main spline.</summary>
        public double MouthDistance { get; internal set; }

        /// <summary>Where the main spline is cut before and after the piece, in metres along it; the piece fills exactly this part.</summary>
        public double CutStart { get; internal set; }

        public double CutEnd { get; internal set; }

        public OmsiRoadPieceDefinition Definition { get; internal set; }
        public OmsiRoadPieceModel Model { get; internal set; }

        /// <summary>The tile the object goes into (the one its origin lies in), its tile-local place, absolute height and heading.</summary>
        public OmsiTileSummary ObjectTile { get; internal set; }

        public double LocalX { get; internal set; }
        public double LocalY { get; internal set; }
        public double Height { get; internal set; }
        public double HeadingDegrees { get; internal set; }

        /// <summary>The port of the mouth in world metres: where the side road starts, leaving with this heading, height and gradient.</summary>
        public OmsiMapPoint PortPosition { get; internal set; }

        public double PortHeadingDegrees { get; internal set; }
        public double PortHeight { get; internal set; }
        public double PortGradientPercent { get; internal set; }

        public string SideProfilePath { get; internal set; }

        /// <summary>The new road's height at the mouth less the main road's surface at the mouth's edge.</summary>
        public double HeightDifference { get; internal set; }

        public OmsiJunctionHeightVerdict HeightVerdict { get; internal set; }

        /// <summary>Things to tell, such as the height difference warning or a mouth angle that had to be kept within limits.</summary>
        public List<string> Warnings { get; } = new List<string>();

        /// <summary>Why the piece cannot be inserted, or null.</summary>
        public string Problem { get; internal set; }

        /// <summary>True when the piece does not fit into the one spline the road has here (longer pieces of the main road would let it).</summary>
        public bool SplineTooShort { get; internal set; }

        public bool CanInsert => Problem == null && Model != null && Model.IsBuilt;
    }

    /// <summary>
    /// Plans a road piece with one mouth where a new road ends on an existing one (ADR 106, M1 step 7): the mouth on the side and at the
    /// angle the new road comes from, the corners as the layout makes them, the piece reaching 2 m past either corner (more when the layout
    /// needs it) and the height check for T junctions. The piece must lie within one spline of the main road. Nothing is written here.
    /// </summary>
    public static class OmsiRoadPieceInsertion
    {
        /// <summary>The piece reaches this far past the corners along the main road.</summary>
        public const double CornerMarginMeters = 2.0;

        /// <summary>How far around the mouth the main spline is laid out first, to find where the corners reach.</summary>
        private const double SurveyReachMeters = 80.0;

        private static readonly double[] Margins = { CornerMarginMeters, 6.0, 12.0, 24.0 };

        /// <param name="mouthDistance">Where the new road meets the main spline's centre line, in metres along it.</param>
        /// <param name="towardsX">A world point the side road leaves towards, such as its other end; it sets the mouth's side and angle.</param>
        /// <param name="towardsY">See <paramref name="towardsX"/>.</param>
        /// <param name="sideRoadHeight">The new road's height where it meets the main road, as planned, for the height check.</param>
        /// <param name="readFile">Reads a file by its path relative to the installation (profiles, textures); null when it is missing.</param>
        /// <param name="connections">Turns to make (<see cref="OmsiRoadPiecePaths.Build"/>); null makes all of them.</param>
        public static OmsiRoadPieceInsertionPlan Plan(OmsiMapSummary summary, OmsiTileSummary tile, OmsiSplineRecord spline, double mouthDistance,
            double towardsX, double towardsY, double sideRoadHeight, string sideProfilePath, Func<string, byte[]> readFile, string friendlyName = null,
            ICollection<string> connections = null)
        {
            if (summary == null)
                throw new ArgumentNullException(nameof(summary));
            if (tile == null)
                throw new ArgumentNullException(nameof(tile));
            if (spline == null)
                throw new ArgumentNullException(nameof(spline));
            if (readFile == null)
                throw new ArgumentNullException(nameof(readFile));
            if (string.IsNullOrWhiteSpace(sideProfilePath))
                throw new ArgumentException("The side road's profile (.sli) is required.", nameof(sideProfilePath));

            var plan = new OmsiRoadPieceInsertionPlan
            {
                Tile = tile, Spline = Copy(spline), MouthDistance = mouthDistance, SideProfilePath = sideProfilePath
            };
            var length = spline.LengthMeters;
            if (double.IsNaN(mouthDistance) || mouthDistance <= 0.0 || mouthDistance >= length)
            {
                plan.Problem = "The new road does not meet spline " + Int(spline.Id) + " between its ends.";
                return plan;
            }
            var mainSli = readFile(spline.AssetPath);
            var sideSli = readFile(sideProfilePath);
            if (mainSli == null || sideSli == null)
            {
                plan.Problem = "The profile " + (mainSli == null ? spline.AssetPath : sideProfilePath) + " was not found in the installation.";
                return plan;
            }

            // Side and angle from the way the new road leaves the mouth point.
            OmsiMapGeometry.GetLocalFrameAt(spline, mouthDistance, out var centre, out var headingRadians);
            var size = summary.TileSizeMeters;
            var mouthWorld = OmsiMapGeometry.TileLocalToWorld(tile.X, tile.Y, centre.X, centre.Y, size);
            var bearing = Math.Atan2(towardsX - mouthWorld.X, towardsY - mouthWorld.Y) * 180.0 / Math.PI;
            var relative = OmsiRoadPlanner.Normalize(bearing - headingRadians * 180.0 / Math.PI);
            var side = relative >= 0.0 ? OmsiRoadPieceSide.Right : OmsiRoadPieceSide.Left;
            var angle = Math.Abs(relative);
            if (angle < OmsiRoadPieceMouth.MinimumAngle || angle > OmsiRoadPieceMouth.MaximumAngle)
            {
                var kept = Math.Max(OmsiRoadPieceMouth.MinimumAngle, Math.Min(OmsiRoadPieceMouth.MaximumAngle, angle));
                plan.Warnings.Add("The new road meets the main road at " + Degrees(angle) + "; the mouth is built at " + Degrees(kept) + ".");
                angle = kept;
            }

            // First a long piece, to see where the corners leave the main carriageway; then the piece from just before to just after them.
            var surveyStart = Math.Max(0.0, mouthDistance - SurveyReachMeters);
            var surveyEnd = Math.Min(length, mouthDistance + SurveyReachMeters);
            var survey = OmsiRoadPieceGenerator.Build(Definition(spline, surveyStart, surveyEnd, mouthDistance, side, angle, sideProfilePath), mainSli, sideSli,
                Copy(spline));
            if (survey.Layout == null || !survey.Layout.IsBuilt || survey.Layout.Corners.Count == 0)
            {
                plan.Problem = "The mouth cannot be laid out here: " + string.Join(" ", survey.Errors);
                return plan;
            }
            var first = double.MaxValue;
            var last = double.MinValue;
            foreach (var corner in survey.Layout.Corners)
            {
                first = Math.Min(first, surveyStart + corner.MainStation);
                last = Math.Max(last, surveyStart + corner.MainStation);
            }

            OmsiRoadPieceModel model = null;
            double cutStart = 0.0, cutEnd = 0.0;
            var errors = new List<string>();
            foreach (var margin in Margins)
            {
                cutStart = first - margin;
                cutEnd = last + margin;
                if (cutStart < -1e-9 || cutEnd > length + 1e-9)
                {
                    plan.SplineTooShort = true;
                    plan.Problem = "Spline " + Int(spline.Id) + " is too short here: the junction needs the road from " + Metres(cutStart) + " to " +
                                   Metres(cutEnd) + " along it, and it is " + Metres(length) + " long. A junction across the joint of two splines is not made yet.";
                    return plan;
                }
                // A cut this close to an end of the spline falls on the end, as cutting the road there would leave a sliver.
                if (cutStart < OmsiRoadPlanner.MinimumLength)
                    cutStart = 0.0;
                if (cutEnd > length - OmsiRoadPlanner.MinimumLength)
                    cutEnd = length;
                var definition = Definition(spline, cutStart, cutEnd, mouthDistance, side, angle, sideProfilePath);
                model = OmsiRoadPieceGenerator.Build(definition, mainSli, sideSli, Copy(spline), null, friendlyName, connections, readFile);
                if (model.IsBuilt)
                    break;
                errors = model.Errors;
            }
            if (model == null || !model.IsBuilt)
            {
                plan.Problem = "The road piece cannot be built here: " + string.Join(" ", errors);
                return plan;
            }
            plan.CutStart = cutStart;
            plan.CutEnd = cutEnd;
            plan.Model = model;
            plan.Definition = model.Definition;
            plan.Warnings.AddRange(model.Warnings);

            // The object stands on its origin, the main carriageway's edge at the mouth, in the tile that origin lies in.
            var frame = model.Layout.Frame;
            var origin = OmsiMapGeometry.TileLocalToWorld(tile.X, tile.Y, frame.OriginTileX, frame.OriginTileY, size);
            var target = summary.Tiles.Find(candidate => candidate.IsAvailable && candidate.X == (int)Math.Floor(origin.X / size) &&
                                                         candidate.Y == (int)Math.Floor(origin.Y / size)) ?? tile;
            plan.ObjectTile = target;
            plan.LocalX = origin.X - target.X * size;
            plan.LocalY = origin.Y - target.Y * size;
            plan.Height = frame.OriginHeight;
            plan.HeadingDegrees = frame.OriginHeadingRadians * 180.0 / Math.PI;

            var arm = model.Layout.Arm;
            plan.PortPosition = OmsiMapGeometry.TileLocalToWorld(tile.X, tile.Y, arm.PortTileX, arm.PortTileY, size);
            plan.PortHeadingDegrees = arm.PortHeadingRadians * 180.0 / Math.PI;
            plan.PortHeight = arm.PortHeight;
            plan.PortGradientPercent = arm.PortGradientPercent;

            // The height check for a T junction: the new road against the main road's surface at the mouth's edge.
            plan.HeightDifference = sideRoadHeight - frame.OriginHeight;
            plan.HeightVerdict = OmsiRoadJunctions.HeightVerdictOf(plan.HeightDifference);
            var apart = Metres(Math.Abs(plan.HeightDifference));
            if (plan.HeightVerdict == OmsiJunctionHeightVerdict.PassesOverOrUnder)
                plan.Problem = "The new road passes " + (plan.HeightDifference > 0 ? "over" : "under") + " road " + Int(spline.Id) + " (" + apart +
                               " apart in height): from " + Metres(OmsiRoadJunctions.NoJunctionHeightMeters) + " on there is no junction.";
            else if (plan.HeightVerdict == OmsiJunctionHeightVerdict.JoinsWithWarning)
                plan.Warnings.Add("Height difference " + apart + ": the side road is led onto the main road.");
            return plan;
        }

        /// <summary>A piece's definition for the part of a spline from <paramref name="from"/> to <paramref name="to"/>, as the spline draws it there.</summary>
        internal static OmsiRoadPieceDefinition Definition(OmsiSplineRecord spline, double from, double to, double mouthDistance, OmsiRoadPieceSide side,
            double angle, string sideProfilePath)
        {
            var section = OmsiRoadPieceGenerator.Section(spline, from, to);
            var definition = new OmsiRoadPieceDefinition
            {
                ProfilePath = spline.AssetPath, SplineId = spline.Id, StartStation = from, EndStation = to, Mirrored = spline.IsMirrored,
                Radius = spline.RadiusMeters, StartHeight = section.Height, EndHeight = section.EndHeight, StartGradient = section.GradientStartPercent,
                EndGradient = section.GradientEndPercent, StartCant = section.CantStartPercent, EndCant = section.CantEndPercent,
                StartSkew = section.SkewStart ?? 0.0, EndSkew = section.SkewEnd ?? 0.0, ChainOffset = section.ChainOffset ?? 0.0
            };
            definition.Mouths.Add(new OmsiRoadPieceMouth
            {
                Station = mouthDistance - from, Side = side, AngleDegrees = angle, ProfilePath = sideProfilePath, Mirrored = false
            });
            return definition;
        }

        /// <summary>A copy of a spline record, so planning keeps the spline as it was while the map's records are read anew.</summary>
        internal static OmsiSplineRecord Copy(OmsiSplineRecord spline)
        {
            return spline.Clone();
        }

        private static string Int(long value) => value.ToString(CultureInfo.InvariantCulture);
        private static string Metres(double value) => value.ToString("0.##", CultureInfo.InvariantCulture) + " m";
        private static string Degrees(double value) => value.ToString("0.#", CultureInfo.InvariantCulture) + "°";
    }
}
