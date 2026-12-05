using System;
using System.Collections.Generic;
using OmsiMapEditor.OMSI;
using UnityEngine;
using UnityEngine.UIElements;

namespace OmsiMapEditor.UI
{
    /// <summary>
    /// The AI paths of the map from above and in the 3D view (ADR 046): roads blue, footpaths green and rails yellow, in the design's colours,
    /// with arrows the way they run when close in. A path with the right of way ([rule] priority above the default) is
    /// drawn wider, one that gives way dashed; ends no other path joins get a red ring.
    /// </summary>
    internal sealed partial class MapCanvasElement
    {
        /// <summary>Paths show closer in than this many metres per pixel; further out they would only blur together.</summary>
        public const float PathMetersPerPixel = 1.5f;

        /// <summary>Arrows along the paths show closer in than this.</summary>
        private const float PathArrowMetersPerPixel = 0.35f;

        /// <summary>Vertical offset in metres above the lane or ground so 3D overlays stay clear of the surface.</summary>
        internal const float PathDisplayLift = 0.3f;

        internal struct PathLine
        {
            public int Index;
            public Vector2[] Points;
            public Rect Bounds;
            public int Kind;
            public int Direction;
            public bool OpenStart;
            public bool OpenEnd;
            public double Priority;
            public PathElevation Elevation;
        }

        // Shared by the copies of a line in spatial buckets; terrain heights remain main-thread-only.
        internal sealed class PathElevation
        {
            public float[] Heights;
            public bool HasFixedHeights;
            public int HeightsVersion;
            public float LowestHeight;
            public float HighestHeight;
            public int[][] Simplified;
        }

        internal sealed class PreparedPaths
        {
            public readonly List<PathLine> Lines = new List<PathLine>();
            public readonly Dictionary<(int X, int Y), List<PathLine>> ByTile = new Dictionary<(int X, int Y), List<PathLine>>();
            public double TileSize;
        }

        private List<PathLine> pathLines = new List<PathLine>();
        private Dictionary<(int X, int Y), List<PathLine>> pathLinesByTile = new Dictionary<(int X, int Y), List<PathLine>>();
        private double pathBucketSize = 300.0;
        private readonly List<PathLine> visiblePathLines = new List<PathLine>();
        private readonly HashSet<int> visiblePathIndices = new HashSet<int>();
        private readonly List<KeyValuePair<PathLine, List<List<Vector2>>>> shownPaths = new List<KeyValuePair<PathLine, List<List<Vector2>>>>();
        private readonly Stack<List<List<Vector2>>> pathRunsPool = new Stack<List<List<Vector2>>>();
        private readonly Stack<List<Vector2>> pathPointsPool = new Stack<List<Vector2>>();
        private static readonly Comparison<PathLine> PathOrder = (left, right) => left.Index.CompareTo(right.Index);

        // The signs of the arms of the junction the traffic rules tool works on (ADR 047, 098): where they stand, their signs
        // (an OmsiRightOfWaySign) and the one under the pointer, -1 for none.
        private readonly List<Vector2> priorityHandles = new List<Vector2>();
        private readonly List<float> priorityHeights = new List<float>();
        private readonly List<int> priorityLevels = new List<int>();
        private int priorityHovered = -1;

        // The lane ends of the lanes tool (ADR 048): where they are, what they are (0 a lane in, 1 a lane out, 2 the lane in
        // chosen, 3 a lane out it leads to) and the one under the pointer, -1 for none. Heights are NaN where the ground is meant.
        private readonly List<Vector2> laneEnds = new List<Vector2>();
        private readonly List<float> laneEndHeights = new List<float>();
        private readonly List<int> laneEndStates = new List<int>();
        private int laneEndHovered = -1;
        private bool armHighlighted;
        private Vector2 armHighlightFrom;
        private Vector2 armHighlightTo;
        private float armHighlightHeight;
        private readonly bool[] pathKinds = { true, true, true };
        private bool showPaths;

        /// <summary>Shows the AI paths in the view from above.</summary>
        public bool ShowPaths
        {
            get => showPaths;
            set
            {
                showPaths = value;
                MarkDirtyRepaint();
            }
        }

        /// <summary>Which kinds of path show: roads, footpaths, rails.</summary>
        public void SetPathKinds(bool roads, bool footpaths, bool rails)
        {
            pathKinds[0] = roads;
            pathKinds[1] = footpaths;
            pathKinds[2] = rails;
            MarkDirtyRepaint();
        }

        // The paths the traffic rules editor changes, drawn over the others.
        private readonly List<Vector2[]> highlightedPaths = new List<Vector2[]>();

        /// <summary>Paths to draw over the others in the accent colour, such as those whose rules are being set; null for none.</summary>
        public void SetHighlightedPaths(IEnumerable<OmsiMapPath> paths)
        {
            highlightedPaths.Clear();
            if (paths != null && summary != null)
                foreach (var path in paths)
                {
                    if (path.Points == null || path.Points.Length < 2)
                        continue;
                    var points = new Vector2[path.Points.Length];
                    for (var index = 0; index < points.Length; index++)
                        points[index] = WorldToMap(path.Points[index]);
                    highlightedPaths.Add(points);
                }
            MarkDirtyRepaint();
        }

        private void DrawHighlightedPaths(Painter2D painter)
        {
            if (!showPaths || highlightedPaths.Count == 0 || metersPerPixel > PathMetersPerPixel)
                return;
            painter.strokeColor = splineColor;
            painter.lineWidth = Mathf.Clamp(1.2f / metersPerPixel, 3f, 7f);
            painter.lineCap = LineCap.Round;
            painter.lineJoin = LineJoin.Round;
            foreach (var points in highlightedPaths)
                StrokePolyline(painter, points);
        }

        /// <summary>Takes the AI paths of the loaded map; null removes them. Used by synchronous callers and tests.</summary>
        public void SetPaths(IList<OmsiMapPath> paths)
        {
            SetPreparedPaths(paths != null && summary != null ? PreparePaths(paths, originX, originY, tileSize) : null);
        }

        internal void SetPreparedPaths(PreparedPaths paths)
        {
            ReleaseShownPaths();
            visiblePathLines.Clear();
            visiblePathIndices.Clear();
            pathLines = paths?.Lines ?? new List<PathLine>();
            pathLinesByTile = paths?.ByTile ?? new Dictionary<(int X, int Y), List<PathLine>>();
            pathBucketSize = paths?.TileSize ?? 300.0;
            MarkDirtyRepaint();
        }

        /// <summary>Converts worker-owned paths using captured map coordinates; accesses only managed data and value types.</summary>
        internal static PreparedPaths PreparePaths(IList<OmsiMapPath> paths, double mapOriginX, double mapOriginY, double tileSizeMeters)
        {
            var prepared = new PreparedPaths { TileSize = tileSizeMeters };
            foreach (var path in paths)
            {
                if (path.Points == null || path.Points.Length < 2 || path.Kind < 0 || path.Kind > 2)
                    continue;
                var points = new Vector2[path.Points.Length];
                for (var index = 0; index < points.Length; index++)
                    points[index] = new Vector2((float)(path.Points[index].X - mapOriginX), (float)(path.Points[index].Y - mapOriginY));
                var elevation = new PathElevation();
                if (path.SampleHeights != null && path.SampleHeights.Length == points.Length)
                {
                    elevation.Heights = new float[points.Length];
                    elevation.HasFixedHeights = true;
                    elevation.LowestHeight = float.MaxValue;
                    elevation.HighestHeight = float.MinValue;
                    for (var index = 0; index < points.Length; index++)
                    {
                        var height = (float)path.SampleHeights[index];
                        elevation.Heights[index] = height;
                        elevation.LowestHeight = Math.Min(elevation.LowestHeight, height);
                        elevation.HighestHeight = Math.Max(elevation.HighestHeight, height);
                    }
                    elevation.Simplified = new int[PathTolerances.Length][];
                    for (var level = 0; level < PathTolerances.Length; level++)
                        elevation.Simplified[level] = Simplify(points, elevation.Heights, PathTolerances[level]);
                }
                var line = new PathLine
                {
                    Index = prepared.Lines.Count,
                    Points = points,
                    Bounds = Bounds(points),
                    Kind = path.Kind,
                    Direction = path.Direction,
                    OpenStart = path.OpenStart,
                    OpenEnd = path.OpenEnd,
                    Priority = path.Rule("priority") ?? 128.0,
                    Elevation = elevation
                };
                prepared.Lines.Add(line);
                // Index the geometry's full bounds, including paths reaching beyond their owning tile.
                var minX = (int)Math.Floor(line.Bounds.xMin / tileSizeMeters);
                var maxX = (int)Math.Floor(line.Bounds.xMax / tileSizeMeters);
                var minY = (int)Math.Floor(line.Bounds.yMin / tileSizeMeters);
                var maxY = (int)Math.Floor(line.Bounds.yMax / tileSizeMeters);
                for (var y = minY; y <= maxY; y++)
                    for (var x = minX; x <= maxX; x++)
                    {
                        var key = (x, y);
                        if (!prepared.ByTile.TryGetValue(key, out var bucket))
                            prepared.ByTile[key] = bucket = new List<PathLine>();
                        bucket.Add(line);
                    }
            }
            return prepared;
        }

        /// <summary>The signs of a junction's arms for the traffic rules tool, as world points with what each shows; null clears them.</summary>
        /// <param name="levels">The <see cref="OmsiRightOfWaySign"/> of each arm as a number.</param>
        /// <param name="heights">Where the signs stand in the 3D view, by sign; null for the ground.</param>
        public void SetPriorityHandles(IList<OmsiMapPoint> points, IList<int> levels, int hovered, IList<double> heights = null)
        {
            priorityHandles.Clear();
            priorityHeights.Clear();
            priorityLevels.Clear();
            if (points != null)
                for (var index = 0; index < points.Count; index++)
                {
                    priorityHandles.Add(WorldToMap(points[index]));
                    priorityHeights.Add(heights != null && index < heights.Count ? (float)heights[index] : float.NaN);
                    priorityLevels.Add(levels[index]);
                }
            priorityHovered = hovered;
            MarkDirtyRepaint();
        }

        /// <summary>
        /// Where a handle shows: from above, or with a camera in the 3D view at its height (the ground for NaN), lifted a
        /// little; false when it lies behind the camera.
        /// </summary>
        private bool HandleScreen(Vector2 map, float height, MapOrbitCamera? camera, out Vector2 screen)
        {
            if (!camera.HasValue)
            {
                screen = MapToScreen(map);
                return true;
            }
            return camera.Value.TryProject(new Vector3(map.x, (float.IsNaN(height) ? GroundAt(map) : height) + PathDisplayLift, map.y), out screen);
        }

        /// <summary>The sign of each arm as the traffic rules tool draws it, one picture with the tiles and the sign dragged to the map; larger under the pointer.</summary>
        private void DrawPriorityHandles(Painter2D painter, MapOrbitCamera? camera = null)
        {
            for (var index = 0; index < priorityHandles.Count; index++)
            {
                if (!HandleScreen(priorityHandles[index], priorityHeights[index], camera, out var at))
                    continue;
                var hovered = index == priorityHovered;
                var radius = hovered ? 17f : 14f;
                TrafficSignPainter.Draw(painter, TrafficSignPainter.Of((OmsiRightOfWaySign)priorityLevels[index]), 0, at, radius, true);
                if (hovered)
                    TrafficSignPainter.Ring(painter, at, radius * 1.3f, splineColor, 2.5f);
            }
        }

        /// <summary>The lane ends of a junction for the lanes tool, as world points with what they are; null clears them.</summary>
        /// <param name="states">0 a lane in, 1 a lane out, 2 the lane in chosen, 3 a lane out it leads to, by end.</param>
        /// <param name="heights">Where the ends lie in the 3D view, by end; null for the ground.</param>
        public void SetLaneEnds(IList<OmsiMapPoint> points, IList<int> states, int hovered, IList<double> heights = null)
        {
            laneEnds.Clear();
            laneEndHeights.Clear();
            laneEndStates.Clear();
            if (points != null)
                for (var index = 0; index < points.Count; index++)
                {
                    laneEnds.Add(WorldToMap(points[index]));
                    laneEndHeights.Add(heights != null && index < heights.Count ? (float)heights[index] : float.NaN);
                    laneEndStates.Add(states[index]);
                }
            laneEndHovered = hovered;
            if (points == null)
                armHighlighted = false;
            MarkDirtyRepaint();
        }

        /// <summary>
        /// Marks one arm of a junction in the lanes tool, from its centre out to its end, as a button that acts on the arm
        /// is pointed at; null clears it.
        /// </summary>
        public void SetArmHighlight(OmsiMapPoint? from, OmsiMapPoint to, double height)
        {
            armHighlighted = from.HasValue;
            if (from.HasValue)
            {
                armHighlightFrom = WorldToMap(from.Value);
                armHighlightTo = WorldToMap(to);
                armHighlightHeight = (float)height;
            }
            MarkDirtyRepaint();
        }

        /// <summary>Lanes in as filled dots, lanes out as rings; the chosen lane in orange, the lanes out it leads to green.</summary>
        private void DrawLaneEnds(Painter2D painter, MapOrbitCamera? camera = null)
        {
            if (armHighlighted && HandleScreen(armHighlightFrom, armHighlightHeight, camera, out var armFrom) &&
                HandleScreen(armHighlightTo, armHighlightHeight, camera, out var armTo))
            {
                var glow = (Color)splineColor;
                glow.a = 0.45f;
                painter.strokeColor = glow;
                painter.lineWidth = 22f;
                painter.lineCap = LineCap.Round;
                painter.BeginPath();
                painter.MoveTo(armFrom);
                painter.LineTo(armTo);
                painter.Stroke();
                painter.strokeColor = splineColor;
                painter.lineWidth = 3f;
                painter.BeginPath();
                painter.MoveTo(armFrom);
                painter.LineTo(armTo);
                painter.Stroke();
                painter.lineCap = LineCap.Butt;
            }
            for (var index = 0; index < laneEnds.Count; index++)
            {
                if (!HandleScreen(laneEnds[index], laneEndHeights[index], camera, out var at))
                    continue;
                var state = laneEndStates[index];
                var radius = index == laneEndHovered ? 9f : 7f;
                var colour = state == 2 ? splineColor : state == 3 ? placementColor : (Color)objectColor;
                painter.lineWidth = state == 1 || state == 3 ? 3f : 2f;
                painter.strokeColor = state == 1 || state == 3 ? colour : state == 2 ? routeColor : handleFillColor;
                painter.fillColor = state == 1 ? handleFillColor : colour;
                painter.BeginPath();
                painter.Arc(at, radius, Angle.Degrees(0f), Angle.Degrees(360f), ArcDirection.Clockwise);
                painter.Fill();
                painter.Stroke();
            }
        }

        /// <summary>Centres the view from above on a point in world metres, close enough to see the paths there unless <paramref name="closeUp"/> is false (the zoom stays).</summary>
        public void CenterOnWorld(OmsiMapPoint point, bool closeUp = true)
        {
            center = WorldToMap(point);
            if (closeUp && metersPerPixel > 0.25f)
                metersPerPixel = 0.25f;
            hasView = true;
            isFitted = false;
            MarkDirtyRepaint();
        }

        /// <summary>True while the pointer holds something on the map: an object, a handle, a rotation ring being dragged, or one pressed to be.</summary>
        public bool IsDragging => dragMode != DragMode.None;

        /// <summary>The view's place and zoom as one value, to tell whether it was moved by someone else in between.</summary>
        public Vector3 ViewState => new Vector3(center.x, center.y, metersPerPixel);

        /// <summary>Where a point in world metres stands on the screen in the view from above, in panel coordinates; false in 3D or before the first view.</summary>
        public bool TryScreenPosition(OmsiMapPoint world, out Vector2 screen)
        {
            screen = default;
            if (summary == null || !hasView || ThreeDimensional)
                return false;
            screen = this.LocalToWorld(MapToScreen(WorldToMap(world)));
            return true;
        }

        /// <summary>
        /// Moves the view up or down, keeping the zoom, so a point stands in the free part of the map above the tool windows (their places, in
        /// panel coordinates) when it stands under one or too close to it; the point is put in the middle of the free part then. Nothing moves
        /// when it is clear already, in 3D, or before the first view. True when the view moved.
        /// </summary>
        public bool PanIntoFreeArea(OmsiMapPoint world, IReadOnlyList<Rect> windows, float margin)
        {
            if (!TryScreenPosition(world, out var screen))
                return false;
            // On a low area (a high interface scale) the free part above the windows is shorter than three margins; the margin then shrinks
            // with it, so the point still moves up instead of staying under the window (M6 step 4).
            var freeHeight = FreeAreaPan.FreeBottom(windows) - worldBound.yMin;
            if (!float.IsNaN(freeHeight) && freeHeight < margin * 3.5f)
                margin = Mathf.Max(0f, freeHeight * 0.28f);
            var shift = FreeAreaPan.ShiftFor(screen.x, screen.y, windows, worldBound.yMin, margin);
            if (shift == 0f)
                return false;
            center.y += shift * metersPerPixel;
            isFitted = false;
            MarkDirtyRepaint();
            return true;
        }

        /// <summary>
        /// Moves the view, keeping the zoom, so a point that stands under a floating window (its place and the visible area of the map, in
        /// panel coordinates) or within the margin of it stands in the largest free part beside it (<see cref="SignalWindowRules.ShiftAroundWindow"/>).
        /// Nothing moves when it is clear already, in 3D, or before the first view. True when the view moved.
        /// </summary>
        public bool PanAroundWindow(OmsiMapPoint world, Rect window, Rect visibleMap, float margin)
        {
            if (!TryScreenPosition(world, out var screen))
                return false;
            var shift = SignalWindowRules.ShiftAroundWindow(screen, window, visibleMap, margin);
            if (shift == Vector2.zero)
                return false;
            // The screen's y grows downwards, the map's upwards.
            center.x -= shift.x * metersPerPixel;
            center.y += shift.y * metersPerPixel;
            isFitted = false;
            MarkDirtyRepaint();
            return true;
        }

        /// <summary>
        /// Centres a point from above in the free part of the map: horizontally in the map, vertically between its top and the highest tool
        /// window, keeping the zoom. Like <see cref="CenterOnWorld"/> (the whole map) while no window has its place yet; nothing in 3D.
        /// </summary>
        public void CenterOnWorldInFreeArea(OmsiMapPoint world, IReadOnlyList<Rect> windows)
        {
            var bottom = FreeAreaPan.FreeBottom(windows);
            if (float.IsNaN(bottom) || bottom - worldBound.yMin < 1f)
            {
                CenterOnWorld(world, false);
                return;
            }
            if (!TryScreenPosition(world, out var screen))
                return;
            var shiftX = worldBound.center.x - screen.x;
            var shiftY = (worldBound.yMin + bottom) * 0.5f - screen.y;
            center.x -= shiftX * metersPerPixel;
            center.y += shiftY * metersPerPixel;
            isFitted = false;
            MarkDirtyRepaint();
        }

        private Color PathColor(int kind)
        {
            return kind == 0 ? (Color)objectColor : kind == 1 ? treeStrokeColor : pathRailColor;
        }

        private void DrawPaths(Painter2D painter, Rect visible)
        {
            if (!showPaths || pathLines.Count == 0 || metersPerPixel > PathMetersPerPixel)
                return;
            StrokePaths(painter, visible, null, metersPerPixel, Mathf.Clamp(0.6f / metersPerPixel, 1.2f, 3f),
                metersPerPixel <= PathArrowMetersPerPixel);
        }

        /// <summary>
        /// The paths in the 3D view on the ground around the camera's centre, drawn as from above; they show as far out as
        /// they would from above at the same height.
        /// </summary>
        private void DrawPaths3D(Painter2D painter, MapOrbitCamera camera)
        {
            if (!showPaths || pathLines.Count == 0 || OrbitDistance > PathMetersPerPixel * layout.height)
                return;
            var reach = OrbitDistance * 2f;
            var area = new Rect(OrbitTarget.x - reach, OrbitTarget.y - reach, reach * 2f, reach * 2f);
            if (!TryClipRectToVisibility(area, CurrentVisibilityWindow(), out var near))
                return;
            StrokePaths(painter, near, camera, 1f / camera.PixelsPerMeter(OrbitDistance), 2f,
                OrbitDistance <= PathArrowMetersPerPixel * layout.height);
        }

        /// <summary>0 for a plain path, 1 for one with the right of way (drawn wider), 2 for one that gives way (dashed).</summary>
        private static int PathLook(PathLine line)
        {
            return line.Priority < 127.5 ? 2 : line.Priority > 128.5 ? 1 : 0;
        }

        // What the last drawing of the paths took, for the report of slow redraws.
        private double pathProjectMilliseconds;
        private int pathShownCount;

        private void ReleaseShownPaths()
        {
            foreach (var pair in shownPaths)
            {
                foreach (var run in pair.Value)
                {
                    run.Clear();
                    pathPointsPool.Push(run);
                }
                pair.Value.Clear();
                pathRunsPool.Push(pair.Value);
            }
            shownPaths.Clear();
        }

        private void CollectVisiblePaths(Rect area)
        {
            visiblePathLines.Clear();
            visiblePathIndices.Clear();
            var minX = (int)Math.Floor(area.xMin / pathBucketSize);
            var maxX = (int)Math.Floor(area.xMax / pathBucketSize);
            var minY = (int)Math.Floor(area.yMin / pathBucketSize);
            var maxY = (int)Math.Floor(area.yMax / pathBucketSize);
            for (var y = minY; y <= maxY; y++)
                for (var x = minX; x <= maxX; x++)
                {
                    if (!pathLinesByTile.TryGetValue((x, y), out var bucket))
                        continue;
                    foreach (var line in bucket)
                        if (pathKinds[line.Kind] && line.Bounds.Overlaps(area) && visiblePathIndices.Add(line.Index))
                            visiblePathLines.Add(line);
                }
            // Bucket overlap must not change the existing deterministic order of the strokes.
            visiblePathLines.Sort(PathOrder);
        }

        /// <summary>
        /// Draws the paths near enough, cut to the view: by kind with rails first and roads last, so the roads lie on top
        /// where they share a place, each kind in one stroke per look and one for its arrows, since a stroke per path and
        /// per arrow made the view slow with many paths; open ends on top.
        /// </summary>
        /// <param name="metresPerPixel">Metres a pixel shows, in the 3D view at the camera's centre.</param>
        private void StrokePaths(Painter2D painter, Rect near, MapOrbitCamera? camera, float metresPerPixel, float width, bool arrows)
        {
            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            const float margin = 20f;
            var screen = new Rect(-margin, -margin, layout.width + margin * 2f, layout.height + margin * 2f);
            var groundVersion = GroundVersion != null ? GroundVersion() : 0;
            ReleaseShownPaths();
            CollectVisiblePaths(near);
            var shown = shownPaths;
            foreach (var line in visiblePathLines)
            {
                var runs = ScreenRuns(line, camera, screen, groundVersion, metresPerPixel);
                if (runs.Count > 0)
                    shown.Add(new KeyValuePair<PathLine, List<List<Vector2>>>(line, runs));
                else
                    pathRunsPool.Push(runs);
            }
            pathShownCount = shown.Count;
            pathProjectMilliseconds = (System.Diagnostics.Stopwatch.GetTimestamp() - started) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            painter.lineJoin = LineJoin.Round;
            for (var kind = 2; kind >= 0; kind--)
            {
                painter.strokeColor = PathColor(kind);
                for (var look = 0; look < 3; look++)
                {
                    painter.lineWidth = look == 1 ? width * 2f : width;
                    painter.lineCap = look == 2 ? LineCap.Butt : LineCap.Round;
                    painter.BeginPath();
                    var segments = 0;
                    foreach (var pair in shown)
                    {
                        if (pair.Key.Kind != kind || PathLook(pair.Key) != look)
                            continue;
                        foreach (var run in pair.Value)
                        {
                            if (look == 2)
                                segments += AddDashedPath(painter, run, 6f, 4f);
                            else
                            {
                                painter.MoveTo(run[0]);
                                for (var index = 1; index < run.Count; index++)
                                    painter.LineTo(run[index]);
                                segments += run.Count - 1;
                            }
                            segments = FlushStroke(painter, segments);
                        }
                    }
                    if (segments > 0)
                        painter.Stroke();
                }
                if (!arrows)
                    continue;
                painter.lineWidth = Mathf.Max(1.5f, width);
                painter.lineCap = LineCap.Round;
                painter.BeginPath();
                var arrowSegments = 0;
                foreach (var pair in shown)
                    if (pair.Key.Kind == kind)
                        foreach (var run in pair.Value)
                        {
                            arrowSegments += AddPathArrows(painter, run, pair.Key.Direction, 4f + width);
                            arrowSegments = FlushStroke(painter, arrowSegments);
                        }
                if (arrowSegments > 0)
                    painter.Stroke();
            }

            painter.strokeColor = errorColor;
            painter.lineWidth = 2f;
            foreach (var pair in shown)
            {
                var line = pair.Key;
                if (!line.OpenStart && !line.OpenEnd)
                    continue;
                var heights = camera.HasValue ? PathHeights(line, groundVersion) : null;
                if (line.OpenStart && TryProjectOpenEnd(line, false, heights, camera, out var startAt) && screen.Contains(startAt))
                {
                    painter.BeginPath();
                    painter.Arc(startAt, 5f, Angle.Degrees(0f), Angle.Degrees(360f), ArcDirection.Clockwise);
                    painter.Stroke();
                }
                if (line.OpenEnd && TryProjectOpenEnd(line, true, heights, camera, out var endAt) && screen.Contains(endAt))
                {
                    painter.BeginPath();
                    painter.Arc(endAt, 5f, Angle.Degrees(0f), Angle.Degrees(360f), ArcDirection.Clockwise);
                    painter.Stroke();
                }
            }
        }

        private bool TryProjectOpenEnd(PathLine line, bool atEnd, float[] heights, MapOrbitCamera? camera, out Vector2 screen)
        {
            var pointIndex = atEnd ? line.Points.Length - 1 : 0;
            return HandleScreen(line.Points[pointIndex], heights != null ? heights[pointIndex] : float.NaN, camera, out screen);
        }

        /// <summary>
        /// A line in screen pixels cut to the view: the stretches inside it and before the camera, each of two points or
        /// more, leaving out points closer than 2 pixels to the one before. Cutting keeps a stretch running far off the
        /// view, such as one passing close by the camera, from being dashed and tessellated over thousands of pixels.
        /// In the 3D view the line lies on the ground, with the heights it keeps, and only the points of its simplified
        /// form for <paramref name="metresPerPixel"/> are projected.
        /// </summary>
        private List<List<Vector2>> ScreenRuns(PathLine line, MapOrbitCamera? camera, Rect screen, int groundVersion, float metresPerPixel)
        {
            var runs = pathRunsPool.Count > 0 ? pathRunsPool.Pop() : new List<List<Vector2>>();
            var points = line.Points;
            var threeDimensional = camera.HasValue;
            var view = camera.GetValueOrDefault();
            float[] heights = null;
            int[] kept = null;
            if (threeDimensional)
            {
                heights = PathHeights(line, groundVersion);
                if (BesideView(line, view, screen))
                    return runs;
                kept = KeptPoints(line, metresPerPixel);
            }
            var count = kept != null ? kept.Length : points.Length;

            bool Project(int place, out Vector2 at)
            {
                var index = kept != null ? kept[place] : place;
                if (!threeDimensional)
                {
                    at = MapToScreen(points[index]);
                    return true;
                }
                return view.TryProject(new Vector3(points[index].x, heights[index] + PathDisplayLift, points[index].y), out at);
            }

            List<Vector2> run = null;
            Vector2? skipped = null;
            var hasLast = Project(0, out var last);
            for (var place = 1; place < count; place++)
            {
                var has = Project(place, out var next);
                if (hasLast && has && ClipSegment(screen, last, next, out var from, out var to, out var cutStart, out var cutEnd))
                {
                    if (run == null || cutStart)
                    {
                        EndRun(run, ref skipped);
                        run = pathPointsPool.Count > 0 ? pathPointsPool.Pop() : new List<Vector2>();
                        run.Add(from);
                        runs.Add(run);
                    }
                    if (!cutEnd && place < count - 1 && (to - run[run.Count - 1]).sqrMagnitude < 4f)
                        skipped = to;
                    else
                    {
                        run.Add(to);
                        skipped = null;
                    }
                    if (cutEnd)
                        run = null;
                }
                else
                {
                    EndRun(run, ref skipped);
                    run = null;
                }
                last = next;
                hasLast = has;
            }
            EndRun(run, ref skipped);
            for (var index = runs.Count - 1; index >= 0; index--)
                if (runs[index].Count < 2)
                {
                    runs[index].Clear();
                    pathPointsPool.Push(runs[index]);
                    runs.RemoveAt(index);
                }
            return runs;
        }

        /// <summary>
        /// The heights along a path's points for the 3D view: fixed spline elevations when present, otherwise ground heights
        /// kept until the terrain changes, since reading them anew for every redraw took most of the time of drawing paths in 3D.
        /// </summary>
        private float[] PathHeights(PathLine line, int groundVersion)
        {
            if (line.Elevation.HasFixedHeights)
                return line.Elevation.Heights;
            if (line.Elevation.Heights != null && line.Elevation.HeightsVersion == groundVersion)
                return line.Elevation.Heights;
            var heights = new float[line.Points.Length];
            var lowest = float.MaxValue;
            var highest = float.MinValue;
            for (var index = 0; index < heights.Length; index++)
            {
                heights[index] = GroundAt(line.Points[index]);
                lowest = Mathf.Min(lowest, heights[index]);
                highest = Mathf.Max(highest, heights[index]);
            }
            line.Elevation.Heights = heights;
            line.Elevation.LowestHeight = lowest;
            line.Elevation.HighestHeight = highest;
            line.Elevation.HeightsVersion = groundVersion;
            line.Elevation.Simplified = null;
            return heights;
        }

        /// <summary>
        /// How far, in metres, the simplified forms of a path may stray from it. Paths have a point every 4 metres even
        /// where straight, far more than the 3D view can show from further out, and projecting them all made it slow.
        /// </summary>
        private static readonly float[] PathTolerances = { 0.15f, 0.6f, 2.5f };

        /// <summary>
        /// The points of the coarsest simplified form of a path that strays less than a pixel at this many metres per
        /// pixel, made when first needed; null for all its points. Needs the path's heights.
        /// </summary>
        private static int[] KeptPoints(PathLine line, float metresPerPixel)
        {
            for (var level = PathTolerances.Length - 1; level >= 0; level--)
            {
                if (PathTolerances[level] > metresPerPixel)
                    continue;
                if (line.Elevation.Simplified == null)
                    line.Elevation.Simplified = new int[PathTolerances.Length][];
                return line.Elevation.Simplified[level] ?? (line.Elevation.Simplified[level] = Simplify(line.Points, line.Elevation.Heights, PathTolerances[level]));
            }
            return null;
        }

        /// <summary>The indices of the points of a line on the ground that Douglas-Peucker keeps so it strays no more than the tolerance.</summary>
        private static int[] Simplify(Vector2[] points, float[] heights, float tolerance)
        {
            var keep = new bool[points.Length];
            keep[0] = true;
            keep[points.Length - 1] = true;
            var spans = new Stack<Vector2Int>();
            spans.Push(new Vector2Int(0, points.Length - 1));
            var squared = tolerance * tolerance;
            while (spans.Count > 0)
            {
                var span = spans.Pop();
                var start = new Vector3(points[span.x].x, heights[span.x], points[span.x].y);
                var end = new Vector3(points[span.y].x, heights[span.y], points[span.y].y);
                var farthest = -1;
                var farthestDistance = squared;
                for (var index = span.x + 1; index < span.y; index++)
                {
                    var distance = SquaredDistanceToSegment(new Vector3(points[index].x, heights[index], points[index].y), start, end);
                    if (distance > farthestDistance)
                    {
                        farthest = index;
                        farthestDistance = distance;
                    }
                }
                if (farthest < 0)
                    continue;
                keep[farthest] = true;
                spans.Push(new Vector2Int(span.x, farthest));
                spans.Push(new Vector2Int(farthest, span.y));
            }
            var kept = new List<int>();
            for (var index = 0; index < keep.Length; index++)
                if (keep[index])
                    kept.Add(index);
            return kept.ToArray();
        }

        private static float SquaredDistanceToSegment(Vector3 point, Vector3 start, Vector3 end)
        {
            var along = end - start;
            var length = along.sqrMagnitude;
            var share = length > 0f ? Mathf.Clamp01(Vector3.Dot(point - start, along) / length) : 0f;
            return (start + along * share - point).sqrMagnitude;
        }

        /// <summary>
        /// True when the box around a path lies wholly beside the view on one side, so none of it can show; false when
        /// unsure, such as with a corner behind the camera.
        /// </summary>
        private static bool BesideView(PathLine line, MapOrbitCamera camera, Rect screen)
        {
            var left = true;
            var right = true;
            var above = true;
            var below = true;
            for (var corner = 0; corner < 8; corner++)
            {
                var world = new Vector3((corner & 1) == 0 ? line.Bounds.xMin : line.Bounds.xMax,
                    ((corner & 4) == 0 ? line.Elevation.LowestHeight : line.Elevation.HighestHeight) + PathDisplayLift, (corner & 2) == 0 ? line.Bounds.yMin : line.Bounds.yMax);
                if (!camera.TryProject(world, out var at))
                    return false;
                left &= at.x < screen.xMin;
                right &= at.x > screen.xMax;
                above &= at.y < screen.yMin;
                below &= at.y > screen.yMax;
            }
            return left || right || above || below;
        }

        internal float[] ResolvedPathHeights(int pathIndex, int groundVersion, out float lowest, out float highest)
        {
            var line = pathLines[pathIndex];
            var heights = PathHeights(line, groundVersion);
            lowest = line.Elevation.LowestHeight;
            highest = line.Elevation.HighestHeight;
            return heights;
        }

        internal bool TryProjectPathOpenEnd(int pathIndex, bool atEnd, MapOrbitCamera camera, int groundVersion, out Vector2 screen)
        {
            var line = pathLines[pathIndex];
            var heights = PathHeights(line, groundVersion);
            return TryProjectOpenEnd(line, atEnd, heights, camera, out screen);
        }

        internal bool IsPathBesideView(int pathIndex, MapOrbitCamera camera, Rect screen, int groundVersion)
        {
            var line = pathLines[pathIndex];
            PathHeights(line, groundVersion);
            return BesideView(line, camera, screen);
        }

        /// <summary>Segments in one stroke at most: a stroke is one mesh, which holds no more than 65,535 vertices, and round joins take many.</summary>
        private const int StrokeSegments = 1500;

        /// <summary>Strokes the path drawn so far and begins another once it has <see cref="StrokeSegments"/> segments; the segments left in it.</summary>
        private static int FlushStroke(Painter2D painter, int segments)
        {
            if (segments < StrokeSegments)
                return segments;
            painter.Stroke();
            painter.BeginPath();
            return 0;
        }

        private static void EndRun(List<Vector2> run, ref Vector2? skipped)
        {
            if (run != null && skipped.HasValue)
                run.Add(skipped.Value);
            skipped = null;
        }

        /// <summary>The part of a segment inside a rectangle (Liang-Barsky), and whether its start or end was cut; false when none is.</summary>
        private static bool ClipSegment(Rect rect, Vector2 a, Vector2 b, out Vector2 from, out Vector2 to, out bool cutStart, out bool cutEnd)
        {
            var enter = 0f;
            var leave = 1f;
            var delta = b - a;
            var inside = ClipEdge(-delta.x, a.x - rect.xMin, ref enter, ref leave) && ClipEdge(delta.x, rect.xMax - a.x, ref enter, ref leave) &&
                         ClipEdge(-delta.y, a.y - rect.yMin, ref enter, ref leave) && ClipEdge(delta.y, rect.yMax - a.y, ref enter, ref leave);
            from = a + delta * enter;
            to = a + delta * leave;
            cutStart = enter > 0f;
            cutEnd = leave < 1f;
            return inside;
        }

        private static bool ClipEdge(float direction, float distance, ref float enter, ref float leave)
        {
            if (Mathf.Abs(direction) < 1e-6f)
                return distance >= 0f;
            var at = distance / direction;
            if (direction < 0f)
            {
                if (at > leave)
                    return false;
                enter = Mathf.Max(enter, at);
            }
            else
            {
                if (at < enter)
                    return false;
                leave = Mathf.Min(leave, at);
            }
            return true;
        }

        /// <summary>
        /// Adds chevrons along a path the way it runs, about every 120 pixels, both ways for a path used both ways, to the
        /// path being drawn; the segments added, none when the path is too short for one.
        /// </summary>
        private static int AddPathArrows(Painter2D painter, List<Vector2> screen, int direction, float size)
        {
            var length = 0f;
            for (var index = 1; index < screen.Count; index++)
                length += Vector2.Distance(screen[index - 1], screen[index]);
            if (length < 30f)
                return 0;
            var segments = 0;
            var count = Mathf.Max(1, Mathf.RoundToInt(length / 120f));
            for (var arrow = 0; arrow < count; arrow++)
            {
                var at = length * (arrow + 0.5f) / count;
                var travelled = 0f;
                for (var index = 1; index < screen.Count; index++)
                {
                    var step = Vector2.Distance(screen[index - 1], screen[index]);
                    if (travelled + step < at || step < 0.01f)
                    {
                        travelled += step;
                        continue;
                    }
                    var along = (screen[index] - screen[index - 1]) / step;
                    var point = screen[index - 1] + along * (at - travelled);
                    var ways = direction == 2 ? 2 : 1;
                    for (var wayIndex = 0; wayIndex < ways; wayIndex++)
                    {
                        var way = direction == 1 || wayIndex == 1 ? -1f : 1f;
                        var forward = along * way;
                        var side = new Vector2(-forward.y, forward.x);
                        var tip = point + forward * (size * (direction == 2 ? 1.6f : 0.5f));
                        painter.MoveTo(tip - forward * size + side * size * 0.7f);
                        painter.LineTo(tip);
                        painter.LineTo(tip - forward * size - side * size * 0.7f);
                        segments += 2;
                    }
                    break;
                }
            }
            return segments;
        }
    }
}
