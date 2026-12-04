using System;
using System.Collections.Generic;
using OmsiMapEditor.Core;
using OmsiMapEditor.OMSI;
using UnityEngine;

namespace OmsiMapEditor.World
{
    /// <summary>
    /// Placements by tile: each tile keeps the instances its objects, attached objects and rows give each kind until its
    /// records, the terrain under its objects or the kinds it waits for change, so an edit builds only the tiles it
    /// touched again. Each kind draws its tiles' instances in map order, objects before rows as before, and leaves out
    /// tiles whose box is outside the camera's view.
    /// </summary>
    public sealed partial class MapObjectRenderer
    {
        /// <summary>The instances one tile gives a kind, from its objects and attached objects or from its rows along splines.</summary>
        private sealed class Segment
        {
            public KindData Kind;
            public TilePlacements Owner;
            public bool Row;
            public Matrix4x4[] Instances = new Matrix4x4[0];
            public Matrix4x4[] CrossInstances = new Matrix4x4[0];
            public int Count;
            public SortedDictionary<int, PreviewInstance> Previews;
        }

        private sealed class PreviewInstance
        {
            public Bounds Bounds;
            public bool Visible;
        }

        /// <summary>A placed object, attached object or first object of a row that has attachment points, with its frame.</summary>
        private sealed class AttachParent
        {
            public OmsiTileSummary Tile;
            public int Id;
            public string AssetPath;
            public Matrix4x4 Frame;
            public OmsiObjectModel Model;
        }

        /// <summary>What one tile puts on the map, and what it was built from.</summary>
        private sealed class TilePlacements
        {
            public OmsiTileSummary Tile;
            public readonly Snapshot Records = new Snapshot();
            public readonly List<Segment> Objects = new List<Segment>();
            public readonly List<Segment> Rows = new List<Segment>();

            /// <summary>The tile's records in <see cref="instanceOf"/>.</summary>
            public readonly List<OmsiObjectRecord> Placed = new List<OmsiObjectRecord>();

            public readonly List<AttachParent> AttachParents = new List<AttachParent>();

            /// <summary>The terrain tiles its objects stand on.</summary>
            public readonly HashSet<long> GroundTiles = new HashSet<long>();

            /// <summary>Kinds its objects use that are not read yet; the tile is built again once they are.</summary>
            public readonly HashSet<string> MissingKinds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            public Bounds ObjectBounds;
            public bool HasObjectBounds;
            public Bounds RowBounds;
            public bool HasRowBounds;

            /// <summary>Built again at the next update, such as after a drag previewed its objects elsewhere.</summary>
            public bool Stale = true;

            public bool Visible;
            public int Pass;
        }

        /// <summary>
        /// The values something was built from, kept by value and by reference; describing them again tells whether one
        /// changed, without a hash that two different states could share.
        /// </summary>
        private sealed class Snapshot
        {
            private object[] references = new object[16];
            private double[] values = new double[16];
            private int referenceCount = -1;
            private int valueCount;
            private int referenceAt;
            private int valueAt;
            private bool writing;
            private bool differs;

            /// <summary>Starts comparing with the kept values, or with <paramref name="write"/> keeping new ones.</summary>
            public void Begin(bool write)
            {
                writing = write;
                differs = !write && referenceCount < 0;
                referenceAt = 0;
                valueAt = 0;
            }

            public void Add(object reference)
            {
                if (writing)
                {
                    if (referenceAt == references.Length)
                        Array.Resize(ref references, references.Length * 2);
                    references[referenceAt++] = reference;
                }
                else if (!differs)
                    differs = referenceAt >= referenceCount || !ReferenceEquals(references[referenceAt++], reference);
            }

            public void Add(double value)
            {
                if (writing)
                {
                    if (valueAt == values.Length)
                        Array.Resize(ref values, values.Length * 2);
                    values[valueAt++] = value;
                }
                else if (!differs)
                    differs = valueAt >= valueCount || values[valueAt++] != value;
            }

            /// <summary>After comparing, true when everything was the same; after writing, the new values are kept.</summary>
            public bool End()
            {
                if (!writing)
                    return !differs && referenceAt == referenceCount && valueAt == valueCount;
                if (referenceCount > referenceAt)
                    Array.Clear(references, referenceAt, referenceCount - referenceAt);
                referenceCount = referenceAt;
                valueCount = valueAt;
                writing = false;
                return true;
            }
        }

        private readonly Dictionary<OmsiTileSummary, TilePlacements> tilePlacements = new Dictionary<OmsiTileSummary, TilePlacements>();

        // Objects along splines by tile, laid out again only when splines or rows changed.
        private Dictionary<OmsiTileSummary, List<KeyValuePair<string, OmsiPlacedAttachment>>> rowsByTile;
        private readonly HashSet<string> rowKinds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private Snapshot rowRecords = new Snapshot();
        private bool recordsDirty = true;

        // Kinds uploaded and terrain read again since the last update; the tiles that wait for them are built again.
        private readonly HashSet<string> addedKinds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<long> changedGround = new HashSet<long>();

        // Each path text looked up once per update; comparing without case costs much more in Mono.
        private readonly Dictionary<string, KindData> kindOfText = new Dictionary<string, KindData>(StringComparer.Ordinal);
        private readonly HashSet<string> unrequestedKinds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<KindData, Segment> segmentOf = new Dictionary<KindData, Segment>();
        private readonly Dictionary<int, KeyValuePair<Matrix4x4, OmsiObjectModel>> framesById = new Dictionary<int, KeyValuePair<Matrix4x4, OmsiObjectModel>>();
        private readonly List<TilePlacements> rebuild = new List<TilePlacements>();
        private readonly List<OmsiTileSummary> goneTiles = new List<OmsiTileSummary>();
        private readonly Plane[] frustum = new Plane[6];
        private readonly HashSet<Segment> previewSegments = new HashSet<Segment>();
        private readonly Dictionary<OmsiObjectRecord, Matrix4x4> previewFrames = new Dictionary<OmsiObjectRecord, Matrix4x4>();
        private int placementPass;

        /// <summary>Builds the placements of a tile again at the next refresh, as after an edit of one of its objects.</summary>
        public void InvalidateTile(OmsiTileSummary tile)
        {
            if (tile != null && tilePlacements.TryGetValue(tile, out var placements))
                placements.Stale = true;
        }

        private void ClearPlacements()
        {
            previewSegments.Clear();
            previewFrames.Clear();
            tilePlacements.Clear();
            rowsByTile = null;
            rowKinds.Clear();
            rowFirsts = null;
            rowRecords = new Snapshot();
            recordsDirty = true;
            addedKinds.Clear();
            changedGround.Clear();
            instanceOf.Clear();
        }

        /// <summary>
        /// Instance matrices for every placement: position on the map, standing on the terrain unless absolute, turned
        /// clockwise by the heading as OMSI does. Only tiles that changed are built again. Unknown kinds, such as newly
        /// placed ones, are read first.
        /// </summary>
        private void UpdatePlacements()
        {
            using (PerformanceProfiler.Active.Scope(ProfilerScopeId.ObjectsPlacements))
            {
                kindOfText.Clear();
                unrequestedKinds.Clear();
                var checkRecords = recordsDirty || rowsByTile == null;
                recordsDirty = false;
                var rowsLaid = checkRecords && LayRows();

                // Records leave instanceOf before any tile adds its own, as an object may have moved between two changed tiles.
                placementPass++;
                rebuild.Clear();
                foreach (var tile in summary.Tiles)
                {
                    if (!tilePlacements.TryGetValue(tile, out var placements))
                        tilePlacements[tile] = placements = new TilePlacements { Tile = tile };
                    placements.Pass = placementPass;
                    if (!placements.Stale && !WaitsFor(placements))
                    {
                        if (!checkRecords)
                            continue;
                        List<KeyValuePair<int, KeyValuePair<string, OmsiPlacedAttachment>>> firsts = null;
                        rowFirsts?.TryGetValue(tile, out firsts);
                        placements.Records.Begin(false);
                        DescribeTile(placements.Records, tile, firsts);
                        if (placements.Records.End())
                            continue;
                    }
                    placements.Stale = true;
                    rebuild.Add(placements);
                }
                goneTiles.Clear();
                foreach (var pair in tilePlacements)
                    if (pair.Value.Pass != placementPass)
                        goneTiles.Add(pair.Key);
                foreach (var tile in goneTiles)
                {
                    var placements = tilePlacements[tile];
                    foreach (var item in placements.Placed)
                        instanceOf.Remove(item);
                    ClearPreviewSegments(placements);
                    tilePlacements.Remove(tile);
                }

                var budgetRebuilds = stream != null && !checkRecords && rebuild.Count > 1;
                var rebuiltCount = 0;
                if (budgetRebuilds)
                {
                    // Update tiles currently in view before off-screen tiles.
                    var visibleEnd = 0;
                    for (var index = 0; index < rebuild.Count; index++)
                    {
                        if (!rebuild[index].Visible)
                            continue;
                        if (index != visibleEnd)
                        {
                            var swap = rebuild[visibleEnd];
                            rebuild[visibleEnd] = rebuild[index];
                            rebuild[index] = swap;
                        }
                        visibleEnd++;
                    }
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    for (var index = 0; index < rebuild.Count; index++)
                    {
                        if (rebuiltCount > 0 && watch.Elapsed.TotalMilliseconds >= UploadBudgetMilliseconds)
                            break;
                        var placements = rebuild[index];
                        foreach (var item in placements.Placed)
                            instanceOf.Remove(item);
                        List<KeyValuePair<int, KeyValuePair<string, OmsiPlacedAttachment>>> firsts = null;
                        rowFirsts?.TryGetValue(placements.Tile, out firsts);
                        BuildTile(placements, firsts);
                        placements.Records.Begin(true);
                        DescribeTile(placements.Records, placements.Tile, firsts);
                        placements.Records.End();
                        rebuiltCount++;
                    }
                    if (rebuiltCount < rebuild.Count)
                        placementsDirty = true;
                }
                else
                {
                    foreach (var placements in rebuild)
                        foreach (var item in placements.Placed)
                            instanceOf.Remove(item);
                    foreach (var placements in rebuild)
                    {
                        List<KeyValuePair<int, KeyValuePair<string, OmsiPlacedAttachment>>> firsts = null;
                        rowFirsts?.TryGetValue(placements.Tile, out firsts);
                        BuildTile(placements, firsts);
                        placements.Records.Begin(true);
                        DescribeTile(placements.Records, placements.Tile, firsts);
                        placements.Records.End();
                    }
                    rebuiltCount = rebuild.Count;
                }
                if (rebuiltCount > 0 || goneTiles.Count > 0)
                    RestorePlacementPreviews();
                var rowsBuilt = rowsLaid;
                if (!rowsBuilt && addedKinds.Count > 0 && rowKinds.Count > 0)
                    foreach (var added in addedKinds)
                        if (rowKinds.Contains(added))
                        {
                            rowsBuilt = true;
                            break;
                        }
                if (rowsBuilt)
                    BuildRows();
                if (rebuiltCount > 0 || goneTiles.Count > 0 || rowsBuilt)
                    Assemble();
                addedKinds.Clear();
                changedGround.Clear();

                if (unrequestedKinds.Count > 0 && loading == null)
                {
                    var missing = new List<string>(unrequestedKinds);
                    requestedKinds.UnionWith(missing);
                    loadingGeneration = generation;
                    var root = installationRoot;
                    loading = System.Threading.Tasks.Task.Run(() =>
                    {
                        var data = new LoadData();
                        ReadKinds(missing, root, data);
                        return data;
                    });
                    placementsDirty = true;
                }
            }
        }

        // A rebuild can change segment indices or move a record to another tile. Rebind by record, not by index.
        private void RestorePlacementPreviews()
        {
            List<OmsiObjectRecord> removed = null;
            foreach (var preview in previewFrames)
            {
                if (!instanceOf.TryGetValue(preview.Key, out var place))
                {
                    if (removed == null)
                        removed = new List<OmsiObjectRecord>();
                    removed.Add(preview.Key);
                }
                else if (place.Segment.Previews?.ContainsKey(place.Index) != true)
                    ApplyPlacementPreview(place, preview.Value);
            }
            if (removed != null)
                foreach (var item in removed)
                    previewFrames.Remove(item);
        }

        /// <summary>True when the terrain under a tile's objects was read again or a kind it waits for arrived.</summary>
        private bool WaitsFor(TilePlacements placements)
        {
            if (changedGround.Count > 0)
                foreach (var key in placements.GroundTiles)
                    if (changedGround.Contains(key))
                        return true;
            if (addedKinds.Count > 0)
                foreach (var assetPath in placements.MissingKinds)
                    if (addedKinds.Contains(assetPath))
                        return true;
            return false;
        }

        /// <summary>Everything a tile's object instances depend on besides terrain and kinds.</summary>
        private static void DescribeTile(Snapshot snapshot, OmsiTileSummary tile,
            List<KeyValuePair<int, KeyValuePair<string, OmsiPlacedAttachment>>> firsts)
        {
            snapshot.Add(tile.X);
            snapshot.Add(tile.Y);
            snapshot.Add(tile.Objects.Count);
            foreach (var item in tile.Objects)
            {
                snapshot.Add(item);
                snapshot.Add(item.AssetPath);
                snapshot.Add(item.Id);
                snapshot.Add(item.LocalX);
                snapshot.Add(item.LocalY);
                snapshot.Add(item.Height);
                snapshot.Add(item.HeadingDegrees);
                snapshot.Add(item.PitchDegrees);
                snapshot.Add(item.BankDegrees);
            }
            snapshot.Add(tile.AttachedObjects.Count);
            foreach (var attached in tile.AttachedObjects)
            {
                snapshot.Add(attached);
                snapshot.Add(attached.AssetPath);
                snapshot.Add(attached.Id);
                snapshot.Add(attached.ParentId);
                snapshot.Add(attached.AttachPointIndex);
                snapshot.Add(attached.HeadingDegrees);
                snapshot.Add(attached.PitchDegrees);
                snapshot.Add(attached.BankDegrees);
            }
            snapshot.Add(firsts?.Count ?? 0);
            if (firsts == null)
                return;
            foreach (var first in firsts)
            {
                var placed = first.Value.Value;
                snapshot.Add(first.Key);
                snapshot.Add(first.Value.Key);
                snapshot.Add(placed.WorldX);
                snapshot.Add(placed.WorldY);
                snapshot.Add(placed.Height);
                snapshot.Add(placed.HeadingDegrees);
                snapshot.Add(placed.PitchDegrees);
                snapshot.Add(placed.BankDegrees);
            }
        }

        /// <summary>Everything the layout of rows along splines depends on: the splines and the row records of all tiles.</summary>
        private static void DescribeRows(Snapshot snapshot, OmsiMapSummary map)
        {
            snapshot.Add(map.Tiles.Count);
            foreach (var tile in map.Tiles)
            {
                snapshot.Add(tile);
                snapshot.Add(tile.X);
                snapshot.Add(tile.Y);
                snapshot.Add(tile.Splines.Count);
                foreach (var spline in tile.Splines)
                {
                    snapshot.Add(spline);
                    snapshot.Add(spline.Id);
                    snapshot.Add(spline.PreviousId);
                    snapshot.Add(spline.NextId);
                    snapshot.Add(spline.LocalX);
                    snapshot.Add(spline.LocalY);
                    snapshot.Add(spline.Height);
                    snapshot.Add(spline.EndHeight);
                    snapshot.Add(spline.GradientStartPercent);
                    snapshot.Add(spline.GradientEndPercent);
                    snapshot.Add(spline.CantStartPercent);
                    snapshot.Add(spline.CantEndPercent);
                    snapshot.Add(spline.HeadingDegrees);
                    snapshot.Add(spline.LengthMeters);
                    snapshot.Add(spline.RadiusMeters);
                    snapshot.Add(spline.IsSplineH ? 1 : 0);
                    snapshot.Add(spline.IsMirrored ? 1 : 0);
                    snapshot.Add(spline.ChainOffset ?? double.MinValue);
                }
                snapshot.Add(tile.SplineAttachments.Count);
                foreach (var row in tile.SplineAttachments)
                {
                    snapshot.Add(row);
                    snapshot.Add(row.AssetPath);
                    snapshot.Add(row.Id);
                    snapshot.Add(row.SplineIndex);
                    snapshot.Add(row.LateralOffset);
                    snapshot.Add(row.Height);
                    snapshot.Add(row.StartDistance);
                    snapshot.Add(row.HeadingDegrees);
                    snapshot.Add(row.Interval);
                    snapshot.Add(row.Range);
                    snapshot.Add(row.IsRepeater ? 1 : 0);
                    snapshot.Add(row.Tilt ? 1 : 0);
                }
            }
        }

        /// <summary>True when any tile in <paramref name="changedTiles"/> or an adjacent tile has spline attachments or laid rows.</summary>
        private bool HasAffectedSplineRows(IReadOnlyList<OmsiTileSummary> changedTiles)
        {
            for (var index = 0; index < changedTiles.Count; index++)
            {
                var tile = changedTiles[index];
                if (tile == null)
                    continue;
                if (tile.SplineAttachments.Count > 0)
                    return true;
                if (rowsByTile.TryGetValue(tile, out var rows) && rows.Count > 0)
                    return true;
            }

            foreach (var tile in summary.Tiles)
            {
                var hasRows = tile.SplineAttachments.Count > 0 || (rowsByTile.TryGetValue(tile, out var rows) && rows.Count > 0);
                if (!hasRows)
                    continue;
                for (var index = 0; index < changedTiles.Count; index++)
                {
                    var changed = changedTiles[index];
                    if (changed != null && Math.Abs(tile.X - changed.X) <= 1 && Math.Abs(tile.Y - changed.Y) <= 1)
                        return true;
                }
            }
            return false;
        }

        /// <summary>Lays out the rows along splines when splines or rows changed; true when it did.</summary>
        private bool LayRows()
        {
            if (rowsByTile != null)
            {
                rowRecords.Begin(false);
                DescribeRows(rowRecords, summary);
                if (rowRecords.End())
                    return false;
            }
            rowsByTile = new Dictionary<OmsiTileSummary, List<KeyValuePair<string, OmsiPlacedAttachment>>>();
            rowKinds.Clear();
            rowFirsts = new Dictionary<OmsiTileSummary, List<KeyValuePair<int, KeyValuePair<string, OmsiPlacedAttachment>>>>();
            var layout = new OmsiSplineAttachmentLayout(summary);
            foreach (var tile in summary.Tiles)
                foreach (var row in tile.SplineAttachments)
                {
                    var placedRow = layout.Place(tile, row);
                    if (placedRow.Count > 0)
                    {
                        rowKinds.Add(row.AssetPath);
                        if (!rowsByTile.TryGetValue(tile, out var rows))
                            rowsByTile[tile] = rows = new List<KeyValuePair<string, OmsiPlacedAttachment>>();
                        foreach (var placed in placedRow)
                            rows.Add(new KeyValuePair<string, OmsiPlacedAttachment>(row.AssetPath, placed));
                    }
                    // A continuation shares its row's ID: only the row's own record carries objects.
                    if (row.IsRepeater || placedRow.Count == 0)
                        continue;
                    if (!rowFirsts.TryGetValue(tile, out var firsts))
                        rowFirsts[tile] = firsts = new List<KeyValuePair<int, KeyValuePair<string, OmsiPlacedAttachment>>>();
                    firsts.Add(new KeyValuePair<int, KeyValuePair<string, OmsiPlacedAttachment>>(row.Id,
                        new KeyValuePair<string, OmsiPlacedAttachment>(row.AssetPath, placedRow[0])));
                }
            rowRecords.Begin(true);
            DescribeRows(rowRecords, summary);
            rowRecords.End();
            return true;
        }

        /// <summary>The kind drawn for a path, or null; a kind not read yet is noted for the tile and read later.</summary>
        private KindData KindOf(string assetPath, HashSet<string> missingKinds, bool requestIfMissing = true)
        {
            if (!kindOfText.TryGetValue(assetPath, out var kind))
            {
                kinds.TryGetValue(assetPath, out kind);
                kindOfText[assetPath] = kind;
            }
            if (kind == null)
            {
                if (requestIfMissing && !requestedKinds.Contains(assetPath))
                    unrequestedKinds.Add(assetPath);
                missingKinds?.Add(assetPath);
            }
            return kind;
        }

        private void ClearPreviewSegments(TilePlacements placements)
        {
            if (previewSegments.Count == 0)
                return;
            foreach (var segment in placements.Objects)
                if (segment.Previews != null)
                    previewSegments.Remove(segment);
        }

        private void BuildTile(TilePlacements placements, List<KeyValuePair<int, KeyValuePair<string, OmsiPlacedAttachment>>> firsts)
        {
            var tile = placements.Tile;
            ClearPreviewSegments(placements);
            placements.Objects.Clear();
            placements.Placed.Clear();
            placements.AttachParents.Clear();
            placements.GroundTiles.Clear();
            placements.MissingKinds.Clear();
            placements.HasObjectBounds = false;
            placements.Stale = false;
            segmentOf.Clear();
            framesById.Clear();
            var inWindow = visibilityWindow.ContainsTile(tile.X, tile.Y);
            foreach (var item in tile.Objects)
            {
                var kind = KindOf(item.AssetPath, placements.MissingKinds, inWindow);
                if (kind == null || kind.Mesh == null)
                    continue;
                var frame = PlacementFrame(kind.Model, tile, item.LocalX, item.LocalY, item.Height, item.HeadingDegrees,
                    item.PitchDegrees, item.BankDegrees);
                if (!kind.Model.HasAbsoluteHeight)
                    placements.GroundTiles.Add(TileKey((int)Math.Floor((tile.X * tileSize + item.LocalX) / tileSize),
                        (int)Math.Floor((tile.Y * tileSize + item.LocalY) / tileSize)));
                framesById[item.Id] = new KeyValuePair<Matrix4x4, OmsiObjectModel>(frame, kind.Model);
                RememberAttachParent(placements, item.Id, item.AssetPath, frame, kind.Model);
                var segment = SegmentOf(placements, kind, false);
                instanceOf[item] = new Placement { Kind = kind, Segment = segment, Index = Add(segment, frame), Tile = tile, Frame = frame };
                placements.Placed.Add(item);
            }

            // The first object of a row can carry objects too; until its kind is read the tile waits for it, as the
            // objects hanging on it are left out meanwhile.
            if (firsts != null)
                foreach (var first in firsts)
                {
                    var rowKind = KindOf(first.Value.Key, placements.MissingKinds, inWindow);
                    if (rowKind == null || rowKind.Mesh == null)
                        continue;
                    var placed = first.Value.Value;
                    var position = new Vector3((float)(placed.WorldX - originX), (float)placed.Height, (float)(placed.WorldY - originY));
                    var frame = Matrix4x4.TRS(position, RowOrientation(placed), Vector3.one);
                    framesById[first.Key] = new KeyValuePair<Matrix4x4, OmsiObjectModel>(frame, rowKind.Model);
                    RememberAttachParent(placements, first.Key, first.Value.Key, frame, rowKind.Model);
                }

            // Attached objects hang at a point of their parent, which comes earlier in the tile; in file order an
            // attached parent is placed before its children.
            foreach (var attached in tile.AttachedObjects)
            {
                var kind = KindOf(attached.AssetPath, placements.MissingKinds, inWindow);
                if (!framesById.TryGetValue(attached.ParentId, out var parent) || attached.AttachPointIndex < 0 ||
                    attached.AttachPointIndex >= parent.Value.AttachPoints.Count || kind == null || kind.Mesh == null)
                    continue;
                var frame = parent.Key * AttachMatrix(parent.Value.AttachPoints[attached.AttachPointIndex]) *
                            Matrix4x4.Rotate(Orientation(attached.HeadingDegrees, attached.PitchDegrees, attached.BankDegrees));
                framesById[attached.Id] = new KeyValuePair<Matrix4x4, OmsiObjectModel>(frame, kind.Model);
                RememberAttachParent(placements, attached.Id, attached.AssetPath, frame, kind.Model);
                Add(SegmentOf(placements, kind, false), frame);
            }
        }

        /// <summary>The instances of rows along splines, by tile; built again after rows were laid out or kinds arrived.</summary>
        private void BuildRows()
        {
            foreach (var placements in tilePlacements.Values)
            {
                placements.Rows.Clear();
                placements.HasRowBounds = false;
            }
            foreach (var pair in rowsByTile)
            {
                if (!tilePlacements.TryGetValue(pair.Key, out var placements))
                    continue;
                segmentOf.Clear();
                var inWindow = visibilityWindow.ContainsTile(pair.Key.X, pair.Key.Y);
                foreach (var row in pair.Value)
                {
                    var kind = KindOf(row.Key, placements.MissingKinds, inWindow);
                    if (kind == null || kind.Mesh == null)
                        continue;
                    var placed = row.Value;
                    var position = new Vector3((float)(placed.WorldX - originX), (float)placed.Height, (float)(placed.WorldY - originY));
                    Add(SegmentOf(placements, kind, true), Matrix4x4.TRS(position, RowOrientation(placed), Vector3.one));
                }
            }
        }

        private void RememberAttachParent(TilePlacements placements, int id, string assetPath, Matrix4x4 frame, OmsiObjectModel model)
        {
            if (model.AttachPoints.Count == 0)
                return;
            placements.AttachParents.Add(new AttachParent { Tile = placements.Tile, Id = id, AssetPath = assetPath, Frame = frame, Model = model });
        }

        /// <summary>The segment of a kind in the tile being built; <see cref="segmentOf"/> holds those of this tile.</summary>
        private Segment SegmentOf(TilePlacements placements, KindData kind, bool row)
        {
            if (segmentOf.TryGetValue(kind, out var segment))
                return segment;
            segment = new Segment { Kind = kind, Owner = placements, Row = row };
            (row ? placements.Rows : placements.Objects).Add(segment);
            segmentOf[kind] = segment;
            return segment;
        }

        /// <summary>Adds an instance standing in this frame and returns its index in the segment.</summary>
        private static int Add(Segment segment, Matrix4x4 frame)
        {
            if (segment.Count == segment.Instances.Length)
            {
                var size = Math.Max(4, segment.Count * 2);
                Array.Resize(ref segment.Instances, size);
                if (segment.Kind.CrossMaterial != null)
                    Array.Resize(ref segment.CrossInstances, size);
            }
            SetFromFrame(segment, segment.Count, frame);
            Grow(segment, PlacementBounds(segment.Kind, frame));
            return segment.Count++;
        }

        private static Bounds PlacementBounds(KindData kind, Matrix4x4 frame)
        {
            if (!kind.Extent.HasValue)
                kind.Extent = LocalBounds(kind);
            var extent = kind.Extent.Value;
            var size = extent.extents.magnitude * 2f;
            return new Bounds(frame.MultiplyPoint3x4(extent.center), new Vector3(size, size, size));
        }

        /// <summary>Widens the tile's box by one placement's bounds.</summary>
        private static void Grow(Segment segment, Bounds box)
        {
            var owner = segment.Owner;
            if (segment.Row)
            {
                if (owner.HasRowBounds)
                    owner.RowBounds.Encapsulate(box);
                else
                    owner.RowBounds = box;
                owner.HasRowBounds = true;
            }
            else
            {
                if (owner.HasObjectBounds)
                    owner.ObjectBounds.Encapsulate(box);
                else
                    owner.ObjectBounds = box;
                owner.HasObjectBounds = true;
            }
        }

        private static void SetFromFrame(Segment segment, int index, Matrix4x4 frame)
        {
            segment.Instances[index] = InstanceMatrix(segment.Kind.Model, frame);
            if (segment.Kind.CrossMaterial != null)
                segment.CrossInstances[index] = CrossMatrix(segment.Kind.Model, frame);
        }

        /// <summary>Gives every kind its segments in map order: the tiles' objects first, then their rows.</summary>
        private void Assemble()
        {
            foreach (var kind in kinds.Values)
            {
                kind.Segments.Clear();
                kind.Dirty = true;
            }
            foreach (var tile in summary.Tiles)
                if (tilePlacements.TryGetValue(tile, out var placements))
                    foreach (var segment in placements.Objects)
                        segment.Kind.Segments.Add(segment);
            foreach (var tile in summary.Tiles)
                if (tilePlacements.TryGetValue(tile, out var placements))
                    foreach (var segment in placements.Rows)
                        segment.Kind.Segments.Add(segment);
        }

        /// <summary>Marks the kinds of tiles that became visible or hidden for this frame's camera and tile window.</summary>
        private void UpdateVisibility()
        {
            using (PerformanceProfiler.Active.Scope(ProfilerScopeId.ObjectsVisibility))
            {
                GeometryUtility.CalculateFrustumPlanes(targetCamera, frustum);
                foreach (var placements in tilePlacements.Values)
                {
                    var visible = visibilityWindow.ContainsTile(placements.Tile.X, placements.Tile.Y) &&
                                  ((placements.HasObjectBounds && GeometryUtility.TestPlanesAABB(frustum, placements.ObjectBounds)) ||
                                   (placements.HasRowBounds && GeometryUtility.TestPlanesAABB(frustum, placements.RowBounds)));
                    if (visible == placements.Visible)
                        continue;
                    placements.Visible = visible;
                    if (visible && placements.MissingKinds.Count > 0)
                    {
                        placements.Stale = true;
                        placementsDirty = true;
                    }
                    foreach (var segment in placements.Objects)
                        segment.Kind.Dirty = true;
                    foreach (var segment in placements.Rows)
                        segment.Kind.Dirty = true;
                }

                // Hidden tiles can stay hidden while individual previews enter or leave the camera's view.
                foreach (var segment in previewSegments)
                {
                    if (segment.Owner.Visible)
                        continue;
                    foreach (var preview in segment.Previews.Values)
                    {
                        var visible = GeometryUtility.TestPlanesAABB(frustum, preview.Bounds);
                        if (visible == preview.Visible)
                            continue;
                        preview.Visible = visible;
                        segment.Kind.Dirty = true;
                    }
                }
            }
        }

        /// <summary>Gathers visible tile instances and individual previews from hidden tiles, in placement order.</summary>
        private static void Gather(KindData kind)
        {
            using (PerformanceProfiler.Active.Scope(ProfilerScopeId.ObjectsGather))
            {
                kind.Dirty = false;
                var count = 0;
                foreach (var segment in kind.Segments)
                    count += segment.Owner.Visible ? segment.Count : (segment.Previews?.Count ?? 0);
                if (kind.Instances.Length < count)
                    kind.Instances = new Matrix4x4[count];
                if (kind.CrossMaterial != null && kind.CrossInstances.Length < count)
                    kind.CrossInstances = new Matrix4x4[count];
                var at = 0;
                foreach (var segment in kind.Segments)
                {
                    if (!segment.Owner.Visible)
                    {
                        if (segment.Previews != null)
                            foreach (var preview in segment.Previews)
                            {
                                if (!preview.Value.Visible)
                                    continue;
                                kind.Instances[at] = segment.Instances[preview.Key];
                                if (kind.CrossMaterial != null)
                                    kind.CrossInstances[at] = segment.CrossInstances[preview.Key];
                                at++;
                            }
                        continue;
                    }
                    Array.Copy(segment.Instances, 0, kind.Instances, at, segment.Count);
                    if (kind.CrossMaterial != null)
                        Array.Copy(segment.CrossInstances, 0, kind.CrossInstances, at, segment.Count);
                    at += segment.Count;
                }
                kind.InstanceCount = at;
            }
        }
    }
}
