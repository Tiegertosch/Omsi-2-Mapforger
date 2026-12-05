using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using OmsiMapEditor.Core;
using OmsiMapEditor.Core.Localization;
using OmsiMapEditor.OMSI;
using UnityEngine;
using UnityEngine.UIElements;

namespace OmsiMapEditor.UI
{
    /// <summary>
    /// The AI paths view (ADR 046): "Paths" beside "Routes" shows the paths AI traffic and people use, read on a worker
    /// thread for the whole map as openOMSI builds its lanes. The project browser lists them by kind to show or hide, with
    /// the ends no other path joins; the inspector names the paths of the selected object or spline and their rules.
    /// </summary>
    public sealed partial class EditorShellBootstrap
    {
        private static readonly string[] PathKindNames = { "paths.kind.roads", "paths.kind.footpaths", "paths.kind.rails" };

        private Button pathsToggleButton;
        private List<OmsiMapPath> mapPaths;
        private Task<PathsBuildResult> pathsTask;
        private PathsBuildResult preparedPaths;
        private readonly List<OmsiMapPath> noElementPaths = new List<OmsiMapPath>();
        private readonly List<KeyValuePair<OmsiMapPath, bool>> shownOpenEnds = new List<KeyValuePair<OmsiMapPath, bool>>();
        private int shownOpenEndsMask = -1;

        private sealed class PathsBuildResult
        {
            public List<OmsiMapPath> Paths;
            public MapCanvasElement.PreparedPaths Geometry;
            public readonly int[] KindCounts = new int[3];
            public readonly int[] OpenPathCounts = new int[3];
            public int OpenPathCount;
            public readonly List<KeyValuePair<OmsiMapPath, bool>> OpenEnds = new List<KeyValuePair<OmsiMapPath, bool>>();
            public readonly Dictionary<(int TileX, int TileY, int ElementId, bool OnSpline), List<OmsiMapPath>> ByElement =
                new Dictionary<(int TileX, int TileY, int ElementId, bool OnSpline), List<OmsiMapPath>>();
            public readonly List<KeyValuePair<OmsiTileSummary, OmsiSplineRecord>> TerrainSplines = new List<KeyValuePair<OmsiTileSummary, OmsiSplineRecord>>();
        }

        private sealed class PathTerrainCandidate
        {
            public string AssetPath;
            public KeyValuePair<OmsiTileSummary, OmsiSplineRecord> Original;
        }

        // OMSI setters are assembly-internal. Clone scalars once and detach every list read by the worker.
        private static readonly MethodInfo PathsCloneRecordMethod = typeof(object).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo PathsTilesField = typeof(OmsiMapSummary).GetField("<Tiles>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo PathsObjectsField = typeof(OmsiTileSummary).GetField("<Objects>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo PathsSplinesField = typeof(OmsiTileSummary).GetField("<Splines>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo PathsObjectRulesField = typeof(OmsiObjectRecord).GetField("<Rules>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo PathsSplineRulesField = typeof(OmsiSplineRecord).GetField("<Rules>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private int pathsGeneration;
        private bool pathsShown;
        private readonly bool[] shownPathKinds = { true, true, true };

        // The open end the view went to last, by its place in the list of open ends; -1 before the first.
        private int openEndCursor = -1;

        /// <summary>Puts "Paths" after "Routes" among the view controls, built like it.</summary>
        private void CreatePathsButton()
        {
            var parent = routesToggleButton?.parent;
            if (parent == null)
                return;
            pathsToggleButton = LocBindings.WithTooltip(new Button(() => ShowPaths(!pathsShown)), "paths.view.tooltip", ("meters", MapCanvasElement.PathMetersPerPixel));
            foreach (var name in routesToggleButton.GetClasses())
                pathsToggleButton.AddToClassList(name);
            pathsToggleButton.RemoveFromClassList("view-control-active");
            DecorateButton(pathsToggleButton, "spline", "paths.view");
            parent.Insert(parent.IndexOf(routesToggleButton) + 1, pathsToggleButton);
        }

        /// <summary>Shows or hides the AI paths, reading them first when the map's are not known yet.</summary>
        private void ShowPaths(bool visible)
        {
            if (mapCanvas == null)
                return;
            pathsShown = visible && currentSummary != null;
            if (pathsShown)
                projectTab = ProjectTab.Paths;
            mapCanvas.ShowPaths = pathsShown;
            pathsToggleButton?.EnableInClassList("view-control-active", pathsShown);
            if (pathsShown && mapPaths == null && pathsTask == null)
                StartPathsBuild(currentSummary);
            if (pathsShown)
                SetStatus(DescribePaths());
            RenderBarPopup();
            RenderInspector();
        }

        private string DescribePaths()
        {
            if (mapPaths == null)
                return Loc.T("paths.reading");
            return Loc.T("paths.described", ("count", mapPaths.Count), ("open", preparedPaths.OpenPathCount),
                ("zoom", mapCanvas != null && mapCanvas.MetersPerPixel > MapCanvasElement.PathMetersPerPixel ? "yes" : "no"));
        }

        /// <summary>Forgets the paths of the map before, as after loading another map or a chrono date, and reads them again while shown.</summary>
        private void ResetPaths(OmsiMapSummary summary)
        {
            mapPaths = null;
            preparedPaths = null;
            shownOpenEnds.Clear();
            shownOpenEndsMask = -1;
            pathsTask = null;
            pathsGeneration++;
            openPathsGroupWhenRead = false;
            openEndCursor = -1;
            mapCanvas?.SetPaths(null);
            if (pathsShown)
                StartPathsBuild(summary);
        }

        /// <summary>
        /// Reads the paths of the whole map on a worker thread; the paths before stay on screen until then. After an edit
        /// they come in quietly (<paramref name="announce"/> false), so the tool's own message stays in the status line.
        /// </summary>
        private void StartPathsBuild(OmsiMapSummary summary, bool announce = true)
        {
            if (mapCanvas == null || summary == null)
                return;
            var root = OmsiObjectOutlineCatalog.InstallationRootOfMap(summary.RootPath);
            var generation = ++pathsGeneration;
            var started = PerformanceProfiler.Active.IsEnabled ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
            var profiles = RoadProfiles();
            var candidates = new List<PathTerrainCandidate>();
            var snapshot = CapturePathSummary(summary, candidates);
            var mapOriginX = mapCanvas.OriginX;
            var mapOriginY = mapCanvas.OriginY;
            var task = Task.Run(() => BuildPaths(snapshot, root, profiles, mapOriginX, mapOriginY, candidates));
            pathsTask = task;
            IVisualElementScheduledItem poll = null;
            poll = mapCanvas.schedule.Execute(() =>
            {
                if (!task.IsCompleted)
                    return;
                poll.Pause();
                // Another map or an edit started another build meanwhile.
                if (generation != pathsGeneration || !ReferenceEquals(summary, currentSummary))
                    return;
                pathsTask = null;
                if (task.IsFaulted)
                {
                    openPathsGroupWhenRead = false;
                    Debug.LogException(task.Exception);
                    SetStatusT("paths.status.read_failed", ("reason", task.Exception?.GetBaseException().Message ?? string.Empty));
                    return;
                }
                preparedPaths = task.Result;
                mapPaths = preparedPaths.Paths;
                shownOpenEndsMask = -1;
                shownOpenEnds.Clear();
                if (started != 0)
                    PerformanceProfiler.Active.RecordEvent(
                        "PathsRebuild",
                        (System.Diagnostics.Stopwatch.GetTimestamp() - started) * 1000.0 / System.Diagnostics.Stopwatch.Frequency,
                        (mapPaths?.Count ?? 0) + " paths");
                openEndCursor = -1;
                mapCanvas.SetPreparedPaths(preparedPaths.Geometry);
                if (pathsShown)
                {
                    if (announce)
                        SetStatus(DescribePaths());
                    RenderBarPopup();
                    RenderInspector();
                    if (openPathsGroupWhenRead)
                    {
                        openPathsGroupWhenRead = false;
                        if (inspectorShown)
                            ScrollInspectorToGroup("paths");
                    }
                }
            }).Every(150);
        }

        private static T ClonePathRecord<T>(T record) where T : class
        {
            return (T)PathsCloneRecordMethod.Invoke(record, null);
        }

        private static List<OmsiPathRule> SnapshotPathRules(List<OmsiPathRule> rules)
        {
            var copy = new List<OmsiPathRule>(rules.Count);
            foreach (var rule in rules)
                copy.Add(ClonePathRecord(rule));
            return copy;
        }

        private OmsiMapSummary CapturePathSummary(OmsiMapSummary summary, List<PathTerrainCandidate> candidates)
        {
            var snapshot = ClonePathRecord(summary);
            var tiles = new List<OmsiTileSummary>(summary.Tiles.Count);
            PathsTilesField.SetValue(snapshot, tiles);
            foreach (var tile in summary.Tiles)
            {
                var copy = ClonePathRecord(tile);
                tiles.Add(copy);
                var objects = new List<OmsiObjectRecord>(tile.Objects.Count);
                PathsObjectsField.SetValue(copy, objects);
                foreach (var record in tile.Objects)
                {
                    var item = ClonePathRecord(record);
                    PathsObjectRulesField.SetValue(item, SnapshotPathRules(record.Rules));
                    objects.Add(item);
                }
                var splines = new List<OmsiSplineRecord>(tile.Splines.Count);
                PathsSplinesField.SetValue(copy, splines);
                foreach (var spline in tile.Splines)
                {
                    var item = ClonePathRecord(spline);
                    PathsSplineRulesField.SetValue(item, SnapshotPathRules(spline.Rules));
                    splines.Add(item);
                    if (spline.AlignsTerrain && session != null && session.CanEdit && session.IsBuiltHere(spline))
                        candidates.Add(new PathTerrainCandidate
                        {
                            AssetPath = spline.AssetPath,
                            Original = new KeyValuePair<OmsiTileSummary, OmsiSplineRecord>(tile, spline)
                        });
                }
            }
            return snapshot;
        }

        private static PathsBuildResult BuildPaths(OmsiMapSummary summary, string installationRoot, OmsiSplineProfileCatalog profiles,
            double mapOriginX, double mapOriginY, List<PathTerrainCandidate> candidates)
        {
            var profileOf = new Dictionary<string, OmsiSplineProfile>(StringComparer.Ordinal);
            OmsiSplineProfile Profile(string assetPath)
            {
                if (!profileOf.TryGetValue(assetPath, out var profile))
                    profileOf[assetPath] = profile = profiles.Get(assetPath);
                return profile;
            }
            var objects = new Dictionary<string, OmsiSceneryObject>(StringComparer.Ordinal);
            var objectsByAsset = new Dictionary<string, OmsiSceneryObject>(StringComparer.OrdinalIgnoreCase);
            OmsiSceneryObject Read(string assetPath)
            {
                if (objects.TryGetValue(assetPath, out var cached))
                    return cached;
                if (objectsByAsset.TryGetValue(assetPath, out cached))
                {
                    objects.Add(assetPath, cached);
                    return cached;
                }
                OmsiSceneryObject sceneryObject = null;
                try
                {
                    var path = OmsiRelativePath.Resolve(installationRoot, assetPath);
                    if (File.Exists(path))
                        sceneryObject = OmsiSceneryObject.Parse(File.ReadAllBytes(path));
                }
                catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException || exception is FormatException ||
                                                  exception is ArgumentException)
                {
                    // An unreadable object has no paths.
                }
                objects.Add(assetPath, sceneryObject);
                objectsByAsset.Add(assetPath, sceneryObject);
                return sceneryObject;
            }

            var paths = new List<OmsiMapPath>();
            foreach (var tile in summary.Tiles)
                paths.AddRange(OmsiMapPaths.OfTile(summary, tile, Read, Profile));
            OmsiMapPaths.FindOpenEnds(paths);
            var result = new PathsBuildResult
            {
                Paths = paths,
                Geometry = MapCanvasElement.PreparePaths(paths, mapOriginX, mapOriginY, summary.TileSizeMeters)
            };
            foreach (var path in paths)
            {
                var key = (path.TileX, path.TileY, path.ElementId, path.OnSpline);
                if (!result.ByElement.TryGetValue(key, out var elementPaths))
                    result.ByElement[key] = elementPaths = new List<OmsiMapPath>();
                elementPaths.Add(path);
                if (path.OpenStart || path.OpenEnd)
                    result.OpenPathCount++;
                if (path.Kind < 0 || path.Kind > 2)
                    continue;
                result.KindCounts[path.Kind]++;
                if (path.OpenStart || path.OpenEnd)
                    result.OpenPathCounts[path.Kind]++;
                if (path.OpenStart)
                    result.OpenEnds.Add(new KeyValuePair<OmsiMapPath, bool>(path, true));
                if (path.OpenEnd)
                    result.OpenEnds.Add(new KeyValuePair<OmsiMapPath, bool>(path, false));
            }
            foreach (var candidate in candidates)
                if (OmsiPathSnapping.PathToolKind(Profile(candidate.AssetPath)).HasValue)
                    result.TerrainSplines.Add(candidate.Original);
            return result;
        }

        /// <summary>Stops fitting the terrain to path splines built before paths were left out of it, which left holes along them; one undo step.</summary>
        private void ReleasePathTerrain(List<KeyValuePair<OmsiTileSummary, OmsiSplineRecord>> splines)
        {
            if (!CanEdit || splines.Count == 0)
                return;
            var current = new List<KeyValuePair<OmsiTileSummary, OmsiSplineRecord>>(splines.Count);
            foreach (var pair in splines)
            {
                var spline = pair.Key.Splines.Find(candidate => candidate.Id == pair.Value.Id);
                if (spline != null && spline.AlignsTerrain && session.IsBuiltHere(spline))
                    current.Add(new KeyValuePair<OmsiTileSummary, OmsiSplineRecord>(pair.Key, spline));
            }
            if (current.Count == 0)
                return;
            OmsiSplineChange change;
            try
            {
                change = session.SetTerrainAlignment(currentSummary, current, false);
            }
            catch (Exception exception)
            {
                Debug.LogException(exception);
                SetStatusT("paths.release.failed", ("reason", exception.Message));
                return;
            }
            if (change == null)
                return;
            PushHistory(new ObjectEditStep { SplineChange = change });
            RefreshSplineViews(change);
            RenderBarPopup();
            SetStatusT("paths.release.done", ("count", change.SplineIds.Count));
        }

        private VisualElement PathsSection()
        {
            var section = new VisualElement();
            section.AddToClassList("browser-lines");
            if (mapPaths == null)
            {
                section.Add(new Label(Loc.T("paths.reading")));
                return section;
            }
            var pathsHeading = new Label(Loc.T("paths.foldout", ("count", mapPaths.Count)));
            pathsHeading.AddToClassList("inspector-group-title");
            pathsHeading.AddToClassList("browser-section-title");
            section.Add(pathsHeading);
            for (var kind = 0; kind < 3; kind++)
            {
                var captured = kind;
                var count = preparedPaths.KindCounts[kind];
                var open = preparedPaths.OpenPathCounts[kind];
                var entry = new Button(() =>
                {
                    shownPathKinds[captured] = !shownPathKinds[captured];
                    mapCanvas?.SetPathKinds(shownPathKinds[0], shownPathKinds[1], shownPathKinds[2]);
                    openEndCursor = -1;
                    RenderBarPopup();
                })
                {
                    text = Loc.T("paths.entry", ("kind", Loc.T(PathKindNames[kind])), ("count", count), ("open", open)), // i18n:keys
                    tooltip = Loc.T("paths.entry.tooltip", ("kind", Loc.T(PathKindNames[kind]))) // i18n:keys
                };
                entry.AddToClassList("browser-tile-entry");
                entry.EnableInClassList("browser-tile-entry-selected", shownPathKinds[kind]);
                section.Add(entry);
            }
            var aligned = preparedPaths.TerrainSplines;
            if (session != null && session.CanEdit && aligned.Count > 0)
            {
                var release = new Button(() => ReleasePathTerrain(aligned))
                {
                    text = Loc.T("paths.release", ("count", aligned.Count)),
                    tooltip = Loc.T("paths.release.tooltip")
                };
                release.AddToClassList("browser-tile-entry");
                section.Add(release);
            }
            var ends = OpenEnds();
            var next = new Button(NextOpenEnd)
            {
                text = ends.Count > 0 ? Loc.T("paths.next", ("n", openEndCursor + 1), ("total", ends.Count)) : Loc.T("paths.next.none"),
                tooltip = Loc.T("paths.next.tooltip", ("meters", OmsiMapPaths.LinkMeters))
            };
            next.AddToClassList("browser-tile-entry");
            next.SetEnabled(ends.Count > 0);
            section.Add(next);
            return section;
        }

        /// <summary>The open ends of the shown kinds of path: each path and whether its first point is open, else its last.</summary>
        private List<KeyValuePair<OmsiMapPath, bool>> OpenEnds()
        {
            var mask = (shownPathKinds[0] ? 1 : 0) | (shownPathKinds[1] ? 2 : 0) | (shownPathKinds[2] ? 4 : 0);
            if (shownOpenEndsMask == mask)
                return shownOpenEnds;
            shownOpenEnds.Clear();
            shownOpenEndsMask = mask;
            if (preparedPaths != null)
                foreach (var end in preparedPaths.OpenEnds)
                    if (shownPathKinds[end.Key.Kind])
                        shownOpenEnds.Add(end);
            return shownOpenEnds;
        }

        /// <summary>Centres the view on the next open end and selects the spline or object it belongs to.</summary>
        private void NextOpenEnd()
        {
            var ends = OpenEnds();
            if (ends.Count == 0 || mapCanvas == null)
                return;
            openEndCursor = (openEndCursor + 1) % ends.Count;
            var path = ends[openEndCursor].Key;
            var point = ends[openEndCursor].Value ? path.Points[0] : path.Points[path.Points.Length - 1];
            var tile = currentSummary.Tiles.Find(candidate => candidate.X == path.TileX && candidate.Y == path.TileY);
            if (tile != null && path.OnSpline && tile.Splines.Find(spline => spline.Id == path.ElementId) is OmsiSplineRecord spline)
                SelectSpline(tile, spline);
            else if (tile != null && tile.Objects.Find(item => item.Id == path.ElementId) is OmsiObjectRecord item)
                SelectObject(tile, item, false);
            mapCanvas.CenterOnWorld(point);
            RenderBarPopup();
            SetStatus(Loc.T("paths.status.open_end", ("n", openEndCursor + 1), ("total", ends.Count), ("which", ends[openEndCursor].Value ? "start" : "end"),
                ("path", path.PathIndex), ("kind", path.OnSpline ? "spline" : "object"), ("id", path.ElementId), ("tileX", path.TileX), ("tileY", path.TileY),
                ("noun", PathKindNoun(path.Kind))));
        }

        private List<OmsiMapPath> PathsOfElement(OmsiTileSummary tile, int elementId, bool onSpline)
        {
            return preparedPaths != null && preparedPaths.ByElement.TryGetValue((tile.X, tile.Y, elementId, onSpline), out var paths)
                ? paths
                : noElementPaths;
        }

        /// <summary>The inspector's list of the paths of the selected object or spline, with their rules.</summary>
        private void AddPathDetails(VisualElement container, OmsiTileSummary tile, int elementId, bool onSpline)
        {
            var paths = PathsOfElement(tile, elementId, onSpline);
            if (CanEditRules && paths.Exists(path => path.Kind == 0))
                AddInspectorGroup(container, "rules", Loc.T("paths.rules.heading"), true, body => AddPathRuleEditor(body, tile, elementId, onSpline, paths));
            AddInspectorGroup(container, "paths", Loc.T("paths.heading", ("count", paths.Count)), false, body => AddPathList(body, paths));
        }

        private void AddPathList(VisualElement container, List<OmsiMapPath> paths)
        {
            if (paths.Count == 0)
                AddInspectorRecord(container, Loc.T("paths.none"), "inspector-record-empty");
            foreach (var path in paths)
            {
                var length = 0.0;
                for (var index = 1; index < path.Points.Length; index++)
                    length += Math.Sqrt(Math.Pow(path.Points[index].X - path.Points[index - 1].X, 2.0) + Math.Pow(path.Points[index].Y - path.Points[index - 1].Y, 2.0));
                var text = Loc.T("paths.path", ("n", path.PathIndex), ("noun", PathKindNoun(path.Kind)),
                    ("direction", path.Direction == 2 ? "both" : path.Direction == 1 ? "against" : "along"), ("length", length),
                    ("blinker", path.Blinker == 2 ? "left" : path.Blinker == 3 ? "right" : "none"),
                    ("open", path.OpenStart && path.OpenEnd ? "both" : path.OpenStart ? "start" : path.OpenEnd ? "end" : "none"));
                foreach (var rule in path.Rules)
                    text += "\n" + (rule.Kills ? Loc.T("paths.rule.kill", ("rule", DescribeRule(rule))) : DescribeRule(rule));
                AddInspectorRecord(container, text, "inspector-record");
            }
        }

        // The road lanes the rule editor changes, for the element it was last shown for.
        private string ruleEditorElement;
        private readonly HashSet<int> ruleEditorPaths = new HashSet<int>();

        /// <summary>Traffic densities the editor offers, by name; null for the map's normal traffic, without a rule.</summary>
        private static readonly KeyValuePair<string, double?>[] TrafficLevels =
        {
            new KeyValuePair<string, double?>("paths.level.default", null), new KeyValuePair<string, double?>("paths.level.none", 0.0), new KeyValuePair<string, double?>("paths.level.low", 0.1),
            new KeyValuePair<string, double?>("paths.level.half", 0.5), new KeyValuePair<string, double?>("paths.level.high", 3.0)
        };

        /// <summary>
        /// The rules of the element's road lanes (stage 4 of the AI paths): which lanes, a speed limit, how much random
        /// traffic, and whether AI cars, buses and trucks may use them, as openOMSI reads [rule] no_cars, bus and trucks, and whether overtaking is forbidden ([rule] overtaking_prohib).
        /// Shown with the values of the first lane chosen; Apply writes them to every lane chosen, as one undo step.
        /// </summary>
        private void AddPathRuleEditor(VisualElement container, OmsiTileSummary tile, int elementId, bool onSpline, List<OmsiMapPath> paths)
        {
            var lanes = new SortedSet<int>(paths.Where(path => path.Kind == 0).Select(path => path.PathIndex));
            var key = tile.X + "|" + tile.Y + "|" + elementId + "|" + onSpline;
            if (ruleEditorElement != key || !ruleEditorPaths.IsSubsetOf(lanes) || ruleEditorPaths.Count == 0)
            {
                ruleEditorElement = key;
                ruleEditorPaths.Clear();
                ruleEditorPaths.UnionWith(lanes);
            }
            // On splines the rules go to the selected one and those chosen with Ctrl+click of the same road type.
            var skipped = 0;
            var targets = onSpline ? RuleSplines(out skipped) : null;
            if (targets != null && targets.Count > 1)
            {
                var heading = new Label();
                LocBindings.Text(heading, "paths.rules.heading_splines", ("count", targets.Count));
                heading.AddToClassList("muted");
                container.Add(heading);
            }
            if (onSpline)
            {
                var whole = new Button(() =>
                {
                    SetMoreSplines(OmsiWholeRoad.Pieces(new OmsiSplineAttachmentLayout(currentSummary), selectedSplineTile, selectedSpline));
                    RenderInspector();
                    SetStatusT("paths.status.whole", ("count", moreSplines.Count + 1));
                });
                LocBindings.Text(whole, "paths.whole");
                LocBindings.Tooltip(whole, "paths.whole.tooltip");
                whole.AddToClassList("map-control-button");
                whole.AddToClassList("inspector-rule-whole");
                container.Add(whole);
                if (skipped > 0)
                {
                    var note = new Label(Loc.T("paths.skipped", ("count", skipped)));
                    note.AddToClassList("panel-info");
                    container.Add(note);
                }
            }

            // Which road lanes: all, or single ones by their number in the list below.
            var chips = new VisualElement();
            chips.AddToClassList("panel-tabs");
            chips.AddToClassList("inspector-rule-lanes");
            var all = new Button(() =>
            {
                ruleEditorPaths.Clear();
                ruleEditorPaths.UnionWith(lanes);
                RenderInspector();
            });
            LocBindings.Text(all, "paths.all");
            LocBindings.Tooltip(all, "paths.all.tooltip");
            all.AddToClassList("panel-tab");
            all.EnableInClassList("panel-tab-active", ruleEditorPaths.SetEquals(lanes));
            chips.Add(all);
            foreach (var lane in lanes)
            {
                var each = lane;
                var chip = new Button(() =>
                {
                    if (ruleEditorPaths.SetEquals(lanes))
                        ruleEditorPaths.Clear();
                    if (!ruleEditorPaths.Remove(each))
                        ruleEditorPaths.Add(each);
                    if (ruleEditorPaths.Count == 0)
                        ruleEditorPaths.UnionWith(lanes);
                    RenderInspector();
                }) { text = lane.ToString(CultureInfo.InvariantCulture), tooltip = Loc.T("paths.chip.tooltip", ("n", lane)) };
                chip.AddToClassList("panel-tab");
                chip.EnableInClassList("panel-tab-active", !ruleEditorPaths.SetEquals(lanes) && ruleEditorPaths.Contains(lane));
                chips.Add(chip);
            }
            container.Add(chips);

            // The values of the first lane chosen.
            var first = paths.First(path => path.Kind == 0 && path.PathIndex == ruleEditorPaths.Min());
            double? Rule(string name) => first.Rules.LastOrDefault(rule => !rule.Kills && string.Equals(rule.Name, name, StringComparison.OrdinalIgnoreCase) &&
                                                                            (name != "trafficdensity" || Math.Abs(rule.Extra) < 0.5))?.Value;
            var limit = Rule("speedlimit");
            var density = Rule("trafficdensity");
            var level = Array.FindIndex(TrafficLevels, pair => pair.Value.HasValue == density.HasValue && (!density.HasValue || Math.Abs(pair.Value.Value - density.Value) < 1e-6));

            var limitRow = RuleRow(container, "paths.speed");
            var limitField = OptionControls.Value(limitRow, "gauge", limit.HasValue ? limit.Value.ToString("0.#", CultureInfo.InvariantCulture) : string.Empty,
                string.Empty, "paths.speed", "paths.speed.tooltip");

            var trafficRow = RuleRow(container, "paths.traffic");
            var levels = OptionControls.Group(trafficRow);
            levels.AddToClassList("option-icons-wrap");
            var chosenLevel = level;
            var levelButtons = new List<Button>();
            for (var index = 0; index < TrafficLevels.Length; index++)
            {
                var each = index;
                var button = new Button();
                LocBindings.Text(button, TrafficLevels[index].Key); // i18n:keys
                if (TrafficLevels[index].Value.HasValue)
                    LocBindings.Tooltip(button, "paths.level.factor", ("factor", TrafficLevels[index].Value.Value));
                else
                    LocBindings.Tooltip(button, "paths.level.normal");
                OptionControls.AsTextChoice(button);
                button.clicked += () =>
                {
                    chosenLevel = each;
                    for (var other = 0; other < levelButtons.Count; other++)
                        levelButtons[other].EnableInClassList("panel-tab-active", other == chosenLevel);
                };
                button.EnableInClassList("panel-tab-active", index == level);
                levelButtons.Add(button);
                levels.Add(button);
            }

            var cars = RuleToggle(container, "car", "paths.cars", "paths.cars.tooltip", !Rule("no_cars").HasValue);
            var buses = RuleToggle(container, "bus-front", "paths.buses", "paths.buses.tooltip", Rule("bus").HasValue);
            var trucks = RuleToggle(container, "truck", "paths.trucks", "paths.trucks.tooltip", Rule("trucks").HasValue);
            var noOvertaking = RuleToggle(container, "ban", "paths.overtaking", "paths.overtaking.tooltip", Rule("overtaking_prohib").HasValue);

            var apply = new Button(() =>
            {
                double? newLimit = null;
                var text = limitField.value.Trim().Replace(',', '.');
                if (text.Length > 0)
                {
                    if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) || parsed <= 0.0)
                    {
                        SetStatusT("paths.status.speed_invalid");
                        return;
                    }
                    newLimit = parsed;
                }
                ApplyPathRules(tile, elementId, onSpline, new List<int>(ruleEditorPaths), newLimit,
                    chosenLevel >= 0 ? TrafficLevels[chosenLevel].Value : density, cars.value, buses.value, trucks.value, noOvertaking.value);
            });
            LocBindings.Text(apply, "paths.apply", ("target", ruleEditorPaths.Count == 1 ? "one" : "many"), ("n", ruleEditorPaths.Min()), ("count", ruleEditorPaths.Count),
                ("splines", targets != null && targets.Count > 1 ? targets.Count : 0));
            LocBindings.Tooltip(apply, "paths.apply.tooltip");
            apply.AddToClassList("map-control-button");
            apply.AddToClassList("dialog-primary");
            apply.AddToClassList("inspector-rule-apply");
            container.Add(apply);

            // The lanes chosen, on every spline they apply to, marked on the map.
            var marked = new List<OmsiMapPath>();
            void Mark(List<OmsiMapPath> elementPaths)
            {
                foreach (var path in elementPaths)
                    if (path.Kind == 0 && ruleEditorPaths.Contains(path.PathIndex))
                        marked.Add(path);
            }
            if (onSpline)
            {
                foreach (var target in targets)
                    Mark(PathsOfElement(target.Key, target.Value.Id, true));
            }
            else
                Mark(paths);
            mapCanvas?.SetHighlightedPaths(marked);
        }

        /// <summary>
        /// The splines the traffic rules go to: the selected one and those chosen with Ctrl+click of its road type, whose
        /// lanes are numbered alike; <paramref name="skipped"/> counts the others.
        /// </summary>
        private List<KeyValuePair<OmsiTileSummary, OmsiSplineRecord>> RuleSplines(out int skipped)
        {
            skipped = 0;
            var splines = new List<KeyValuePair<OmsiTileSummary, OmsiSplineRecord>>();
            if (selectedSpline == null || selectedSplineTile == null)
                return splines;
            splines.Add(new KeyValuePair<OmsiTileSummary, OmsiSplineRecord>(selectedSplineTile, selectedSpline));
            foreach (var pair in moreSplines)
                if (SameAsset(pair.Value.AssetPath, selectedSpline.AssetPath))
                    splines.Add(pair);
                else
                    skipped++;
            return splines;
        }

        private static VisualElement RuleRow(VisualElement container, string labelKey)
        {
            return OptionControls.Row(container, labelKey, true, true);
        }

        private static Toggle RuleToggle(VisualElement container, string icon, string labelKey, string tooltipKey, bool value)
        {
            var row = RuleRow(container, labelKey);
            LocBindings.Tooltip(row, tooltipKey); // i18n:keys
            return OptionControls.Switch(row, icon, labelKey, tooltipKey, value);
        }

        /// <summary>For command-line checks: writes traffic rules of the selected object's or spline's road lanes from six arguments.</summary>
        private void RunPathRulesArgument(string[] args, int at)
        {
            if (selectedTile == null || mapPaths == null || selectedObject == null && selectedSpline == null)
            {
                SetStatusT("paths.status.select_first");
                return;
            }
            var onSpline = selectedObject == null;
            var id = selectedObject?.Id ?? selectedSpline.Id;
            var lanes = PathsOfElement(selectedTile, id, onSpline).Where(path => path.Kind == 0).Select(path => path.PathIndex).Distinct().ToList();
            if (args[at] != "all")
                lanes = args[at].Split(',').Select(text => int.Parse(text, CultureInfo.InvariantCulture)).Where(lanes.Contains).ToList();
            double? Number(string text) => text == "-" ? (double?)null : double.Parse(text, CultureInfo.InvariantCulture);
            // The editor shows the lanes chosen, as clicking them would.
            ruleEditorElement = selectedTile.X + "|" + selectedTile.Y + "|" + id + "|" + onSpline;
            ruleEditorPaths.Clear();
            ruleEditorPaths.UnionWith(lanes);
            // An optional seventh value, 1 or 0, forbids overtaking on the lanes.
            var noOvertaking = at + 6 < args.Length && args[at + 6] == "1";
            ApplyPathRules(selectedTile, id, onSpline, lanes, Number(args[at + 1]), Number(args[at + 2]), args[at + 3] == "1", args[at + 4] == "1", args[at + 5] == "1", noOvertaking);
        }

        /// <summary>Writes the traffic rules of road lanes of an object or spline as one undo step.</summary>
        private void ApplyPathRules(OmsiTileSummary tile, int elementId, bool onSpline, List<int> lanes, double? limit, double? density, bool cars, bool buses, bool trucks, bool noOvertaking)
        {
            if (!CanEditRules)
            {
                SetStatus(ReadOnlyMessage("readonly.action.traffic_rules"));
                return;
            }
            var rules = new List<OmsiPathRule>();
            foreach (var lane in lanes)
            {
                if (limit.HasValue)
                    rules.Add(new OmsiPathRule(lane, "speedlimit", limit.Value));
                if (density.HasValue)
                    rules.Add(new OmsiPathRule(lane, "trafficdensity", density.Value));
                if (!cars)
                    rules.Add(new OmsiPathRule(lane, "no_cars", 0));
                if (buses)
                    rules.Add(new OmsiPathRule(lane, "bus", 0));
                if (trucks)
                    rules.Add(new OmsiPathRule(lane, "trucks", 0));
                if (noOvertaking)
                    rules.Add(new OmsiPathRule(lane, "overtaking_prohib", 0));
            }
            var names = OmsiMapSession.TrafficRuleNames.ToList();
            var what = Loc.T("paths.what.element", ("lanes", lanes.Count), ("first", lanes[0]), ("kind", onSpline ? "spline" : "object"), ("id", elementId));
            IReadOnlyList<OmsiTileSummary> changedTiles;
            try
            {
                if (onSpline)
                {
                    var targets = RuleSplines(out _);
                    if (targets.Count == 0)
                        return;
                    var edits = new List<OmsiSplinePathRules>();
                    foreach (var target in targets)
                    {
                        var edit = new OmsiSplinePathRules { Tile = target.Key, Spline = target.Value, Paths = lanes, Names = names };
                        edit.Rules.AddRange(rules);
                        edits.Add(edit);
                    }
                    if (targets.Count > 1)
                        what = Loc.T("paths.what.splines", ("lanes", lanes.Count), ("first", lanes[0]), ("count", targets.Count));
                    var change = session.SetSplinePathRules(currentSummary, edits);
                    if (change == null)
                    {
                        SetStatus(Loc.T("paths.status.same", ("what", what)));
                        return;
                    }
                    changedTiles = change.Tiles;
                    // The splines are read again; the selection finds them by their IDs.
                    RefreshSplineViews(change);
                    PushHistory(new ObjectEditStep { SplineChange = change, Description = Loc.T("paths.step", ("what", what)) });
                }
                else
                {
                    var record = tile.Objects.Find(candidate => candidate.Id == elementId);
                    if (record == null)
                        return;
                    var change = session.SetObjectPathRules(tile, record, lanes, names, rules);
                    if (change == null)
                    {
                        SetStatus(Loc.T("paths.status.same", ("what", what)));
                        return;
                    }
                    changedTiles = new[] { tile };
                    PushHistory(new ObjectEditStep { TileX = tile.X, TileY = tile.Y, ObjectId = record.Id, Change = change, Description = Loc.T("paths.step", ("what", what)) });
                }
            }
            catch (Exception exception) when (exception is InvalidOperationException || exception is System.IO.IOException || exception is ArgumentException)
            {
                Debug.LogException(exception);
                SetStatusT("paths.status.write_failed", ("reason", exception.Message));
                return;
            }
            RefreshAfterChange(null, changedTiles, splinesAlreadyRefreshed: onSpline);
            SetStatus(Loc.T("paths.status.written", ("what", what), ("limit", limit.HasValue ? limit.Value.ToString("0.#", CultureInfo.InvariantCulture) : "none"),
                ("density", density.HasValue ? density.Value.ToString("0.###", CultureInfo.InvariantCulture) : "none"), ("cars", cars ? "yes" : "no"),
                ("buses", buses ? "yes" : "no"), ("trucks", trucks ? "yes" : "no"), ("overtaking", noOvertaking ? "yes" : "no")));
        }

        // Rule edits only change the supplied tiles; spline edits already went through RefreshSplineViews.
        private void RefreshAfterChange(IEnumerable<MapSelectionItem> select, IReadOnlyList<OmsiTileSummary> changedTiles, bool splinesAlreadyRefreshed = false)
        {
            if (!splinesAlreadyRefreshed)
            {
                InvalidateRoadPorts(rebuildAsync: roadPorts != null || roadPortsTask != null || activeTool == EditorTool.Road);
                mapCanvas?.RefreshObjects(changedTiles);
                objectRenderer?.RefreshPlacements();
                groundRenderer?.RefreshTerrainHoles(currentSummary, changedTiles);
                ScheduleRoutesRebuild();
                foreach (var tile in changedTiles)
                    UpdateBrowserEntry(tile);
                UpdateCounts();
                UpdateObjectBadge();
                ScheduleObjectListRebuild();
                InvalidateSignalRoutes();
                UpdateMapStateLabel();
            }
            RefreshAfterChange(select, splinesAlreadyRefreshed: true);
        }

        /// <summary>One path of a kind, as the status and the inspector name it.</summary>
        private static string PathKindNoun(int kind)
        {
            return Loc.T(kind == 1 ? "paths.noun.foot" : kind == 2 ? "paths.noun.track" : "paths.noun.road"); // i18n:keys
        }

        private static string DescribeRule(OmsiPathRule rule)
        {
            var value = rule.Value.ToString("0.###", CultureInfo.InvariantCulture);
            switch (rule.Name.ToLowerInvariant())
            {
                case "priority":
                    return Loc.T("paths.rule.priority", ("value", value), ("tier", rule.Value > 128.5 ? "high" : rule.Value < 127.5 ? "low" : "none"));
                case "speedlimit":
                    return Loc.T("paths.rule.speed", ("value", value));
                case "trafficdensity":
                    return Loc.T("paths.rule.density", ("value", value), ("group", rule.Extra.ToString("0", CultureInfo.InvariantCulture)));
                default:
                    return rule.Name + " " + value;
            }
        }
    }
}
