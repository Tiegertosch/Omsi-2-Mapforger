using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using OmsiMapEditor.Core.Localization;
using OmsiMapEditor.OMSI;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.UIElements;

namespace OmsiMapEditor.UI
{
    /// <summary>
    /// Pictures from the air and terrain heights from the world, as openMapper loads them (ADR 041): the map placed on the
    /// Earth, imagery fetched for its tiles in the background and laid over the ground, heights laid on the terrain as one
    /// step. Pictures and settings stay in the project under Mapforge and are never exported.
    /// </summary>
    public sealed partial class EditorShellBootstrap
    {
        /// <summary>
        /// The edge of the pictures the ground shows of every tile: 0.3 m a pixel on a 300 m tile. Larger pictures keep a
        /// copy of this size, and their full picture is shown only for the tiles near the view when zoomed in.
        /// </summary>
        private const int ImageryPictureSize = 1024;

        /// <summary>Tiles that get their full picture at a time, the nearest to the middle of the view.</summary>
        private const int SharpTileLimit = 9;

        /// <summary>
        /// Tiles that keep their full picture at most (about 8 MB each, compressed). One that leaves the view keeps it while there
        /// is room, so moving back and forth over a tile border does not load it again.
        /// </summary>
        private const int SharpKeepLimit = 16;

        private readonly OmsiTileFetcher tileFetcher = new OmsiTileFetcher(OmsiTileFetcher.DefaultCacheRoot);

        // The compressed full pictures of tiles, on this computer and below a limit, not in the project (ADR 062).
        private readonly OmsiSharpStore sharpStore = new OmsiSharpStore(OmsiSharpStore.DefaultRoot, OmsiSharpStore.DefaultCapBytes);
        private readonly ConcurrentQueue<Action> aerialMainThread = new ConcurrentQueue<Action>();
        private readonly Queue<OmsiTileSummary> storedImagery = new Queue<OmsiTileSummary>();
        private readonly HashSet<long> sharpLoading = new HashSet<long>();
        private readonly Dictionary<long, bool> sharpTileAvailable = new Dictionary<long, bool>();
        private long sharpTileWriteCount = -1;
        private bool storedImageryReading;
        private readonly Dictionary<long, string> imagerySources = new Dictionary<long, string>();
        private SatelliteWindow satelliteWindow;
        private Label imageryAttribution;
        private OmsiGeoSettings geoSettings;
        private CancellationTokenSource aerialCancel;
        private Task aerialTask;
        private int aerialGeneration;
        private bool? satelliteTileChosen;
        private OmsiImageryPreferences imageryPreferences = new OmsiImageryPreferences();
        private List<OmsiTerrainEdge> steppedEdges = new List<OmsiTerrainEdge>();
        private float sharpCheckedAt;
        private string aerialMapKey;
        private OmsiImagerySource loadedElevationSource;

        // Tiles added while "New tiles get pictures by themselves" is ticked, by position, waiting for the load running now.
        private readonly List<KeyValuePair<int, int>> autoTiles = new List<KeyValuePair<int, int>>();

        private void InitializeSatellite(VisualElement root, VisualElement toolsMenu)
        {
            ReadImageryPreferences();
            tileFetcher.Keys = name => imageryPreferences.Key(name);
            // A folder over its limit (the limit was lowered, or it was filled by another run) is brought down in the background.
            Task.Run(() =>
            {
                try
                {
                    if (sharpStore.TotalBytes() > sharpStore.CapBytes)
                        sharpStore.Prune();
                }
                catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
                {
                    Debug.LogWarning("The compressed pictures could not be trimmed: " + exception.Message);
                }
            });
            satelliteWindow = new SatelliteWindow();
            satelliteWindow.style.display = DisplayStyle.None;
            workspaceElement?.Add(satelliteWindow);
            // Not modal: the window floats beside the map while the map is edited.
            RegisterOverlay(satelliteWindow, false, () =>
            {
                EndPlacementPick();
                UpdatePlacementMarks();
            });
            satelliteWindow.Closed += () =>
            {
                HidePopup(satelliteWindow);
                EndPlacementPick();
                UpdatePlacementMarks();
            };
            InitializePlacement();
            satelliteWindow.SearchRequested += SearchPlace;
            satelliteWindow.PlaceChosen += place =>
            {
                var at = OmsiGeoreference.MercatorOf(place.Latitude, place.Longitude);
                satelliteWindow.WorldMap.Marker = at;
                satelliteWindow.WorldMap.LookAt(at, 16.0);
            };
            satelliteWindow.PlaceRequested += PlaceMapAt;
            satelliteWindow.RotationChanged += degrees =>
            {
                if (geoSettings?.Anchor == null)
                    return;
                geoSettings.Anchor.RotationDegrees = degrees;
                SaveGeo();
                ShowGeo();
            };
            satelliteWindow.SourceChanged += name =>
            {
                if (geoSettings == null)
                    return;
                geoSettings.Source = name;
                SaveGeo();
            };
            satelliteWindow.ElevationSourceChanged += name =>
            {
                if (geoSettings == null)
                    return;
                loadedElevationSource = null;
                geoSettings.ElevationSource = name;
                SaveGeo();
                UpdateTerrainAttribution();
            };
            satelliteWindow.LoadRequested += (selectedOnly, pictures, heights) => StartAerialLoad(selectedOnly, pictures, heights);
            satelliteWindow.CancelRequested += () =>
            {
                autoTiles.Clear();
                aerialCancel?.Cancel();
            };
            satelliteWindow.TicksChanged += (withTerrain, autoNewTiles) =>
            {
                if (geoSettings == null)
                    return;
                geoSettings.WithTerrain = withTerrain;
                geoSettings.AutoNewTiles = autoNewTiles;
                SaveGeo();
            };
            satelliteWindow.HeightOptionsChanged += () =>
            {
                if (geoSettings == null)
                    return;
                geoSettings.Heights.Relative = satelliteWindow.Relative;
                geoSettings.Heights.LevelWater = satelliteWindow.LevelWater;
                geoSettings.Heights.Offset = satelliteWindow.Offset ?? geoSettings.Heights.Offset;
                geoSettings.Heights.Smoothing = Math.Max(0.0, satelliteWindow.Smoothing ?? geoSettings.Heights.Smoothing);
                SaveGeo();
                ShowGeo();
            };
            satelliteWindow.MeasureAgainRequested += () =>
            {
                if (geoSettings == null)
                    return;
                geoSettings.Heights.Base = null;
                SaveGeo();
                ShowGeo();
            };
            satelliteWindow.PictureSizeChanged += size =>
            {
                if (geoSettings == null)
                    return;
                geoSettings.PictureSize = size;
                SaveGeo();
            };
            satelliteWindow.ClearSharpRequested += () =>
            {
                try
                {
                    sharpStore.Clear();
                }
                catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
                {
                    Debug.LogWarning("The compressed pictures could not all be deleted: " + exception.Message);
                }
                satelliteWindow.ShowSharpUsage(sharpStore.TotalBytes(), sharpStore.CapBytes);
                SetStatusT("aerial.copies_deleted");
            };
            satelliteWindow.EdgesFitRequested += FitSteppedEdges;
            satelliteWindow.EdgesLeft += () =>
            {
                steppedEdges.Clear();
                satelliteWindow.ShowSteppedEdges(0);
            };
            satelliteWindow.KeyChanged += (name, key) =>
            {
                if ((imageryPreferences.Key(name) ?? string.Empty) == (key ?? string.Empty).Trim())
                    return;
                if (string.IsNullOrWhiteSpace(key))
                    imageryPreferences.Keys.Remove(name);
                else
                    imageryPreferences.Keys[name] = key.Trim();
                SaveImageryPreferences();
                SetStatusT(string.IsNullOrWhiteSpace(key) ? "aerial.key.removed" : "aerial.key.kept", ("name", name)); // i18n:keys
            };
            satelliteWindow.OwnSourceAdded += (name, url, attribution, zoom, kind) =>
            {
                OmsiImagerySource source;
                try
                {
                    source = OmsiImagerySource.Own(name, url, attribution, zoom, kind);
                }
                catch (ArgumentException exception)
                {
                    satelliteWindow.ShowOwnSourceProblem(exception.Message);
                    return;
                }
                if (imageryPreferences.All().Exists(item => item.Name == source.Name) || imageryPreferences.AllElevation().Exists(item => item.Name == source.Name) || source.Name == OmsiImagerySource.OsmMap.Name)
                {
                    satelliteWindow.ShowOwnSourceProblem(Loc.T("aerial.own.exists"));
                    return;
                }
                var hasTile = url.Contains("{z}") && url.Contains("{x}") && url.Contains("{y}");
                var hasBbox = url.Contains("{bbox}");
                if (kind == OmsiImageryKind.Wms && !hasBbox)
                {
                    satelliteWindow.ShowOwnSourceProblem(Loc.T("aerial.own.wms_needs", ("bbox", "{bbox}")));
                    return;
                }
                if (kind == OmsiImageryKind.FloatTiffDem && !hasBbox && !hasTile)
                {
                    satelliteWindow.ShowOwnSourceProblem(Loc.T("aerial.own.demtiff_needs", ("bbox", "{bbox}"), ("z", "{z}"), ("x", "{x}"), ("y", "{y}")));
                    return;
                }
                if (kind != OmsiImageryKind.Wms && kind != OmsiImageryKind.FloatTiffDem && !hasTile)
                {
                    satelliteWindow.ShowOwnSourceProblem(Loc.T("aerial.own.tile_needs", ("z", "{z}"), ("x", "{x}"), ("y", "{y}")));
                    return;
                }
                (source.IsElevation ? imageryPreferences.ElevationSources : imageryPreferences.Sources).Add(source);
                SaveImageryPreferences();
                satelliteWindow.ShowOwnSourceProblem(null);
                ShowImagerySources();
            };
            satelliteWindow.OwnSourceRemoved += name =>
            {
                imageryPreferences.Sources.RemoveAll(source => source.Name == name);
                imageryPreferences.ElevationSources.RemoveAll(source => source.Name == name);
                imageryPreferences.Keys.Remove(name);
                SaveImageryPreferences();
                ShowImagerySources();
            };
            satelliteWindow.PictureLoadRequested += (west, south, east, north) => LoadOwnPicture(west, south, east, north);
            satelliteWindow.PictureSelected += id =>
            {
                selectedPictureId = id;
                ShowOwnPictures();
            };
            satelliteWindow.PictureFitChanged += ChangePictureFit;
            satelliteWindow.PictureRemoved += RemoveOwnPicture;
            satelliteWindow.OverlayChanged += (show, opacity) =>
            {
                if (groundRenderer != null)
                {
                    groundRenderer.ImageryVisible = show;
                    groundRenderer.ImageryOpacity = opacity;
                }
                UpdateImageryAttribution();
                if (geoSettings == null)
                    return;
                geoSettings.ShowImagery = show;
                geoSettings.ImageryOpacity = opacity;
                SaveGeo();
            };

            imageryAttribution = new Label { pickingMode = PickingMode.Ignore };
            imageryAttribution.AddToClassList("imagery-attribution");
            imageryAttribution.style.display = DisplayStyle.None;
            workspaceElement?.Add(imageryAttribution);
            ApplyBottomBarHeight(bottomBarHeight);

            var menuItem = root.Q<Button>("satellite-menu-item");
            if (menuItem != null)
                menuItem.clicked += () =>
                {
                    HidePopup(toolsMenu);
                    OpenSatelliteWindow();
                };
        }

        /// <summary>Shows the window with the project's place and settings; a map without a project cannot keep pictures.</summary>
        private void OpenSatelliteWindow()
        {
            if (satelliteWindow == null || currentSummary == null)
            {
                SetStatusT("aerial.open_map");
                return;
            }
            if (session?.Workspace == null)
            {
                SetStatusT("aerial.save_first");
                return;
            }
            geoSettings = geoSettings ?? session.ReadGeoSettings();
            satelliteWindow.style.display = DisplayStyle.Flex;
            // The first time for a map: the Place tab while it has no place, the Pictures tab once it has one. Later the tab stays as it was left.
            if (!satelliteTabChosen)
            {
                satelliteTabChosen = true;
                satelliteWindow.ShowTab(currentSummary.UsesWorldCoordinates || geoSettings.Anchor != null ? 1 : 0);
            }
            ShowImagerySources();
            satelliteWindow.ShowSharpUsage(sharpStore.TotalBytes(), sharpStore.CapBytes);
            satelliteWindow.WorldMap.SetSource(tileFetcher, OmsiImagerySource.Imagery[0]);
            satelliteWindow.ShowAttribution(Loc.T("aerial.search_credit", ("attribution", OmsiImagerySource.Imagery[0].Attribution)));
            ShowGeo();
            var geo = Georeference();
            var middle = MiddleTile();
            if (geo != null && middle != null)
            {
                var size = currentSummary.TileSizeMeters;
                satelliteWindow.WorldMap.LookAt(geo.Mercator((middle.X + 0.5) * size, (middle.Y + 0.5) * size), 14.0);
            }
            if (aerialTask == null)
                satelliteWindow.ShowProgress(groundRenderer != null && groundRenderer.ImageryTileCount > 0
                    ? Loc.T("aerial.tiles_with_pictures", ("count", groundRenderer.ImageryTileCount))
                    : string.Empty, false);
        }

        /// <summary>Shows the settings and where the map lies, with its tiles outlined on the map of the world.</summary>
        private void ShowGeo()
        {
            if (satelliteWindow == null || geoSettings == null || currentSummary == null)
                return;
            var world = currentSummary.UsesWorldCoordinates;
            satelliteWindow.Show(geoSettings, world, geoSettings.Source);
            satelliteWindow.ShowAnchor(world ? null : geoSettings.Anchor, world);
            UpdateTerrainAttribution();
            satelliteTileChosen = null;
            var map = satelliteWindow.WorldMap;
            map.Outlines.Clear();
            map.AnchorOutline = -1;
            var geo = Georeference();
            if (geo != null)
            {
                var size = currentSummary.TileSizeMeters;
                // The tile the reference point lies in is outlined orange; before the map is placed, the middle one.
                var anchor = world ? null : geoSettings.Anchor;
                var middle = MiddleTile();
                foreach (var tile in currentSummary.Tiles)
                {
                    if (!tile.IsAvailable)
                        continue;
                    if (anchor != null ? tile.X == anchor.TileX && tile.Y == anchor.TileY : tile == middle)
                        map.AnchorOutline = map.Outlines.Count;
                    map.Outlines.Add(new[]
                    {
                        geo.Mercator(tile.X * size, tile.Y * size), geo.Mercator((tile.X + 1) * size, tile.Y * size),
                        geo.Mercator((tile.X + 1) * size, (tile.Y + 1) * size), geo.Mercator(tile.X * size, (tile.Y + 1) * size)
                    });
                }
            }
            map.RefreshOutlines();
            RefreshImageryPlacements();
            UpdatePlacementMarks();
        }

        private OmsiGeoreference Georeference()
        {
            return currentSummary == null ? null : OmsiGeoreference.Of(currentSummary, geoSettings?.Anchor);
        }

        /// <summary>The tile nearest the middle of the map's tiles: the anchor, and the tile relative heights are measured at.</summary>
        private OmsiTileSummary MiddleTile()
        {
            if (currentSummary == null)
                return null;
            double sumX = 0, sumY = 0;
            var count = 0;
            foreach (var tile in currentSummary.Tiles)
                if (tile.IsAvailable)
                {
                    sumX += tile.X;
                    sumY += tile.Y;
                    count++;
                }
            if (count == 0)
                return null;
            OmsiTileSummary best = null;
            var bestDistance = double.MaxValue;
            foreach (var tile in currentSummary.Tiles)
            {
                if (!tile.IsAvailable)
                    continue;
                var distance = Math.Pow(tile.X - sumX / count, 2) + Math.Pow(tile.Y - sumY / count, 2);
                if (distance < bestDistance)
                {
                    best = tile;
                    bestDistance = distance;
                }
            }
            return best;
        }

        /// <summary>Lays the middle of the anchor tile on a Web Mercator position, keeping the turn of the map's north.</summary>
        private void PlaceMapAt(OmsiMapPoint mercator)
        {
            if (geoSettings == null || currentSummary == null || currentSummary.UsesWorldCoordinates)
                return;
            var middle = MiddleTile();
            if (middle == null)
                return;
            var position = OmsiGeoreference.LatLonOfMercator(mercator.X, mercator.Y);
            // A map placed before keeps its reference point, turn and scale; only the place on the Earth changes.
            var anchor = geoSettings.Anchor;
            if (anchor == null)
                geoSettings.Anchor = new OmsiGeoAnchor { TileX = middle.X, TileY = middle.Y, Latitude = position.Latitude, Longitude = position.Longitude };
            else
            {
                anchor.Latitude = position.Latitude;
                anchor.Longitude = position.Longitude;
            }
            PlacementChanged(Loc.T("aerial.map_lies", ("latitude", position.Latitude.ToString("0.000000", CultureInfo.InvariantCulture)),
                ("longitude", position.Longitude.ToString("0.000000", CultureInfo.InvariantCulture))));
        }

        private void SaveGeo()
        {
            if (geoSettings == null || session?.Workspace == null)
                return;
            try
            {
                session.SaveGeoSettings(geoSettings);
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
            {
                Debug.LogException(exception);
                SetStatusT("aerial.place_not_saved", ("reason", exception.Message));
            }
        }

        private void SearchPlace(string text)
        {
            satelliteWindow?.ShowPlaces(new List<OmsiPlace>(), null);
            var generation = aerialGeneration;
            Task.Run(() => tileFetcher.Search(text, CancellationToken.None)).ContinueWith(task => aerialMainThread.Enqueue(() =>
            {
                if (generation != aerialGeneration || satelliteWindow == null)
                    return;
                if (task.IsFaulted)
                {
                    satelliteWindow.ShowPlaces(null, Loc.T("aerial.search_failed", ("reason", task.Exception?.GetBaseException().Message ?? string.Empty)));
                    return;
                }
                if (task.Result.Count == 0)
                {
                    satelliteWindow.ShowPlaces(null, Loc.T("aerial.nothing_found"));
                    return;
                }
                satelliteWindow.ShowPlaces(task.Result, null);
                var first = OmsiGeoreference.MercatorOf(task.Result[0].Latitude, task.Result[0].Longitude);
                satelliteWindow.WorldMap.Marker = first;
                satelliteWindow.WorldMap.LookAt(first, 15.0);
            }));
        }

        /// <summary>
        /// Fetches pictures and heights in the background: for the selected tile or for all, the middle first. Pictures
        /// arrive one tile at a time; heights are laid on the map together at the end as one step.
        /// </summary>
        private void StartAerialLoad(bool selectedOnly, bool pictures, bool heights, List<OmsiTileSummary> only = null)
        {
            if (aerialTask != null || currentSummary == null || session?.Workspace == null || geoSettings == null)
                return;
            var geo = Georeference();
            if (geo == null)
            {
                satelliteWindow?.ShowProgress(Loc.T("aerial.place_first"), false, true);
                return;
            }
            if (heights && !CanEdit)
            {
                satelliteWindow?.ShowProgress(ReadOnlyMessage("readonly.action.load_heights"), false, true);
                return;
            }
            var middle = MiddleTile();
            var tiles = new List<OmsiTileSummary>();
            if (only != null)
                tiles.AddRange(only);
            else if (selectedOnly)
            {
                if (selectedTile == null || !selectedTile.IsAvailable)
                {
                    satelliteWindow?.ShowProgress(Loc.T("aerial.select_tile"), false, true);
                    return;
                }
                tiles.Add(selectedTile);
            }
            else
            {
                foreach (var tile in currentSummary.Tiles)
                    if (tile.IsAvailable)
                        tiles.Add(tile);
                tiles.Sort((a, b) => (Math.Abs(a.X - middle.X) + Math.Abs(a.Y - middle.Y)).CompareTo(Math.Abs(b.X - middle.X) + Math.Abs(b.Y - middle.Y)));
            }

            var cancel = new CancellationTokenSource();
            var job = new OmsiAerialJob
            {
                Geo = geo, TileSize = currentSummary.TileSizeMeters, Fetcher = tileFetcher, Decode = bytes => DecodeOnMainThread(bytes, cancel.Token),
                MaxImageSize = 4096, PictureSize = geoSettings.PictureSize, Font = OsmFont(),
                Heights = heights
                    ? new OmsiGeoHeightOptions
                    {
                        Relative = geoSettings.Heights.Relative, Offset = geoSettings.Heights.Offset, Smoothing = geoSettings.Heights.Smoothing,
                        Base = geoSettings.Heights.Base, LevelWater = geoSettings.Heights.LevelWater
                    }
                    : null
            };
            job.Tiles.AddRange(tiles);
            if (heights)
            {
                var elevation = imageryPreferences.AllElevation();
                var chosenElevation = elevation.Find(source => source.Name == geoSettings.ElevationSource);
                if (chosenElevation != null)
                    job.ElevationSources.Add(chosenElevation);
                else
                    foreach (var source in elevation)
                        if (imageryPreferences.Usable(source))
                            job.ElevationSources.Add(source);
            }
            if (pictures)
            {
                var chosen = FindImagerySource(geoSettings.Source);
                if (chosen != null)
                    job.ImagerySources.Add(chosen);
                else
                    foreach (var source in imageryPreferences.All())
                        if (imageryPreferences.Usable(source))
                            job.ImagerySources.Add(source);
            }

            var generation = ++aerialGeneration;
            aerialCancel = cancel;
            var laid = new List<KeyValuePair<OmsiTileSummary, float[]>>();
            var failed = new List<string>();
            var pictured = 0;
            var stamp = geo.Stamp;
            job.Status = text => aerialMainThread.Enqueue(() =>
            {
                if (generation != aerialGeneration)
                    return;
                satelliteWindow?.ShowProgress(text, true);
                if (job.ChosenSource != null && text.StartsWith(job.ChosenSource.Name, StringComparison.Ordinal))
                    satelliteWindow?.ShowDetail(text);
                SetStatus(Loc.T("aerial.status", ("text", text)));
            });
            job.ImageReady = (tile, picture, meta) =>
            {
                // Made smaller and written as JPEG here, off the main thread.
                var prepared = PreparePicture(picture, sharpStore.HasRoom);
                aerialMainThread.Enqueue(() =>
                {
                    if (generation != aerialGeneration)
                        return;
                    if (ShowPicture(tile, prepared, meta))
                        pictured++;
                });
            };
            job.HeightsReady = (tile, values) =>
            {
                lock (laid)
                    laid.Add(new KeyValuePair<OmsiTileSummary, float[]>(tile, values));
            };
            job.TileFailed = (tile, message) =>
            {
                lock (failed)
                    failed.Add(Loc.T("aerial.tile_failed", ("x", tile.X), ("y", tile.Y), ("message", message)));
            };
            satelliteWindow?.ShowProgress(Loc.T("aerial.starting"), true);
            aerialTask = Task.Run(() => job.Run(cancel.Token), cancel.Token);
            aerialTask.ContinueWith(task => aerialMainThread.Enqueue(() =>
            {
                if (generation != aerialGeneration)
                    return;
                aerialTask = null;
                aerialCancel = null;
                FinishAerialLoad(task, job, laid, failed, pictured, tiles.Count, stamp);
                StartAutoLoad();
            }));
        }

        /// <summary>
        /// A tile was added: with "New tiles get pictures by themselves" it gets its picture, and its heights when they are
        /// ticked, as soon as no other load runs.
        /// </summary>
        private void TileAddedForImagery(int x, int y)
        {
            if (geoSettings == null || !geoSettings.AutoNewTiles || Georeference() == null)
                return;
            autoTiles.Add(new KeyValuePair<int, int>(x, y));
            StartAutoLoad();
        }

        private void StartAutoLoad()
        {
            if (aerialTask != null || autoTiles.Count == 0 || currentSummary == null || geoSettings == null)
                return;
            var tiles = new List<OmsiTileSummary>();
            foreach (var position in autoTiles)
            {
                var tile = currentSummary.Tiles.Find(candidate => candidate.X == position.Key && candidate.Y == position.Value);
                if (tile != null && tile.IsAvailable)
                    tiles.Add(tile);
            }
            autoTiles.Clear();
            if (tiles.Count > 0)
                StartAerialLoad(false, true, geoSettings.WithTerrain && CanEdit, tiles);
        }

        private void FinishAerialLoad(Task task, OmsiAerialJob job, List<KeyValuePair<OmsiTileSummary, float[]>> laid, List<string> failed, int pictured, int total, string stamp)
        {
            var cancelled = task.IsCanceled || task.Exception?.GetBaseException() is OperationCanceledException;
            if (task.IsFaulted && !cancelled)
            {
                var message = task.Exception?.GetBaseException().Message;
                Debug.LogWarning("Satellite: " + message);
                satelliteWindow?.ShowProgress(message, false, true);
                SetStatus(Loc.T("aerial.status", ("text", message)));
                return;
            }
            var report = new List<string>();
            if (pictured > 0)
                report.Add(Loc.T("aerial.report.pictures", ("pictured", pictured), ("total", total), ("hasSource", job.ChosenSource != null ? "yes" : "no"), ("source", job.ChosenSource?.Name ?? string.Empty)));
            List<KeyValuePair<OmsiTileSummary, float[]>> heights;
            lock (laid)
                heights = new List<KeyValuePair<OmsiTileSummary, float[]>>(laid);
            if (heights.Count > 0 && CanEdit)
            {
                try
                {
                    var stepped = new List<OmsiTerrainEdge>();
                    var change = session.ImportTerrainHeights(currentSummary, heights, stepped);
                    if (change != null)
                    {
                        PushHistory(new ObjectEditStep { TerrainChange = change, Description = Loc.T("aerial.step.heights") });
                        RefreshGround(change.Tiles);
                        report.Add(Loc.T("aerial.report.heights", ("count", change.Tiles.Count)));
                    }
                    // What the inspector proposes for the water of each tile whose heights were laid: its levelled water's surface, or nothing.
                    if (geoSettings != null)
                    {
                        foreach (var pair in heights)
                            geoSettings.SetSuggestedWater(pair.Key.X, pair.Key.Y, job.SuggestedWaterLevel(pair.Key));
                        SaveGeo();
                        // The inspector was drawn with the new heights but before this; it proposes the water from it.
                        RenderInspector();
                    }
                    loadedElevationSource = job.ChosenElevationSource;
                    UpdateTerrainAttribution();
                    steppedEdges = stepped;
                    var steppedTiles = new HashSet<long>();
                    foreach (var edge in stepped)
                        steppedTiles.Add(((long)edge.TileX << 32) | (uint)edge.TileY);
                    satelliteWindow?.ShowSteppedEdges(steppedTiles.Count);
                    if (job.Base.HasValue && geoSettings != null && geoSettings.Heights.Relative)
                    {
                        geoSettings.Heights.Base = job.Base;
                        SaveGeo();
                        ShowGeo();
                    }
                }
                catch (Exception exception) when (exception is InvalidOperationException || exception is IOException || exception is InvalidDataException)
                {
                    Debug.LogException(exception);
                    report.Add(Loc.T("aerial.report.heights_failed", ("reason", exception.Message)));
                }
            }
            if (job.WaterSurfaces.Count > 0)
            {
                var lowest = double.MaxValue;
                var highest = double.MinValue;
                foreach (var surface in job.WaterSurfaces)
                {
                    lowest = Math.Min(lowest, surface);
                    highest = Math.Max(highest, surface);
                }
                // Rounded to a decimetre; two numbers only when the bodies of water differ by more than that.
                var same = Math.Round(lowest, 1) == Math.Round(highest, 1);
                report.Add(Loc.T("aerial.report.water", ("count", job.WaterSurfaces.Count), ("same", same ? "yes" : "no"),
                    ("low", Math.Round(lowest, 1)), ("high", Math.Round(highest, 1))));
            }
            else if (job.WaterNote != null)
            {
                Debug.LogWarning("Satellite: the water was not levelled: " + job.WaterNote);
                report.Add(Loc.T("aerial.report.water_failed", ("reason", job.WaterNote)));
            }
            if (job.PassedOver.Count > 0)
                report.Add(Loc.T("aerial.report.passed", ("list", string.Join(" ", job.PassedOver))));
            if (failed.Count > 0)
            {
                Debug.LogWarning("Satellite problems:\n" + string.Join("\n", failed));
                report.Add(Loc.T("aerial.report.problems", ("count", failed.Count), ("first", failed[0])));
            }
            var text = Loc.T("aerial.done", ("state", cancelled ? "cancelled" : "done"), ("report", report.Count > 0 ? string.Join("; ", report) : Loc.T("aerial.report.nothing")));
            satelliteWindow?.ShowProgress(text, false, failed.Count > 0);
            SetStatus(Loc.T("aerial.status", ("text", text)));
        }

        /// <summary>A tile's picture made ready off the main thread: its copy for the view, and both as JPEG where Unity allows it.</summary>
        private sealed class PreparedPicture
        {
            public byte[] ViewRows;
            public int ViewWidth;
            public int ViewHeight;
            public byte[] ViewDxt;
            public int ViewMips;
            public byte[] FullJpeg;
            public byte[] ViewJpeg;
            public bool Larger;

            // The full picture compressed for the card with its mip levels, made here off the main thread (ADR 062); null when the
            // picture is not larger than its copy for the view.
            public byte[] SharpData;
            public int SharpWidth;
            public int SharpHeight;
            public int SharpMips;

            // The full picture's rows, kept only when it has to be written as JPEG on the main thread.
            public byte[] FullRows;
            public int FullWidth;
            public int FullHeight;
        }

        /// <summary>
        /// Rows from the south, as the texture and the ground's UVs have them; the picture's rows run from the north edge.
        /// </summary>
        private static byte[] BottomUp(OmsiRgbImage picture)
        {
            var rows = new byte[picture.Rgb.Length];
            var stride = picture.Width * 3;
            for (var row = 0; row < picture.Height; row++)
                Array.Copy(picture.Rgb, row * stride, rows, (picture.Height - 1 - row) * stride, stride);
            return rows;
        }

        private static PreparedPicture PreparePicture(OmsiRgbImage picture, Func<long, bool> hasRoom)
        {
            if (picture == null)
                return null;
            var view = picture.Reduced(ImageryPictureSize);
            var prepared = new PreparedPicture { ViewRows = BottomUp(view), ViewWidth = view.Width, ViewHeight = view.Height, Larger = view != picture };
            if (prepared.ViewWidth % 4 == 0 && prepared.ViewHeight % 4 == 0)
                prepared.ViewDxt = OmsiDxt.EncodeWithMips(prepared.ViewRows, prepared.ViewWidth, prepared.ViewHeight, out prepared.ViewMips);
            var fullRows = prepared.Larger ? BottomUp(picture) : prepared.ViewRows;
            // While the folder for them has room: what Unity would otherwise compress on the main thread when the tile first comes close.
            if (prepared.Larger && hasRoom(OmsiDxt.TotalSize(picture.Width, picture.Height, OmsiDxt.MipCount(picture.Width, picture.Height))))
            {
                prepared.SharpData = OmsiDxt.EncodeWithMips(fullRows, picture.Width, picture.Height, out prepared.SharpMips);
                prepared.SharpWidth = picture.Width;
                prepared.SharpHeight = picture.Height;
            }
            try
            {
                prepared.FullJpeg = ImageConversion.EncodeArrayToJPG(fullRows, GraphicsFormat.R8G8B8_SRGB, (uint)picture.Width, (uint)picture.Height, 0, 90);
                if (prepared.Larger)
                    prepared.ViewJpeg = ImageConversion.EncodeArrayToJPG(prepared.ViewRows, GraphicsFormat.R8G8B8_SRGB, (uint)view.Width, (uint)view.Height, 0, 90);
            }
            catch (UnityException)
            {
                // Written on the main thread instead.
                prepared.FullJpeg = prepared.ViewJpeg = null;
                prepared.FullRows = fullRows;
                prepared.FullWidth = picture.Width;
                prepared.FullHeight = picture.Height;
            }
            return prepared;
        }

        private static byte[] EncodeJpeg(byte[] rows, int width, int height)
        {
            var texture = new Texture2D(width, height, TextureFormat.RGB24, false);
            try
            {
                texture.SetPixelData(rows, 0);
                texture.Apply(false, false);
                return texture.EncodeToJPG(90);
            }
            finally
            {
                Destroy(texture);
            }
        }

        /// <summary>A new picture of a tile: kept in the project (with a smaller copy when it is large), then laid over the ground.</summary>
        private bool ShowPicture(OmsiTileSummary tile, PreparedPicture prepared, OmsiImageryMeta meta)
        {
            if (groundRenderer == null || prepared == null)
                return false;
            try
            {
                if (prepared.FullJpeg == null)
                {
                    prepared.FullJpeg = EncodeJpeg(prepared.FullRows, prepared.FullWidth, prepared.FullHeight);
                    if (prepared.Larger)
                        prepared.ViewJpeg = EncodeJpeg(prepared.ViewRows, prepared.ViewWidth, prepared.ViewHeight);
                }
                session.SaveImagery(tile, prepared.FullJpeg, meta, prepared.Larger ? prepared.ViewJpeg : null);
                // Beside the picture, so its full size is ready for the graphics card as soon as the tile comes near the view.
                var stamp = prepared.SharpData == null ? null : session.ImageryFileStamp(tile);
                if (stamp != null)
                {
                    var sharpPath = SharpFile(tile);
                    var sharpWidth = prepared.SharpWidth;
                    var sharpHeight = prepared.SharpHeight;
                    var sharpMips = prepared.SharpMips;
                    var sharpData = prepared.SharpData;
                    Task.Run(() =>
                    {
                        try
                        {
                            sharpStore.Write(sharpPath, OmsiSharpCache.Write(sharpWidth, sharpHeight, sharpMips, OmsiDxt.Dxt1Format, stamp, sharpData));
                        }
                        catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
                        {
                            aerialMainThread.Enqueue(() => Debug.LogWarning("The compressed picture of tile " + tile.X + ", " + tile.Y + " could not be kept: " + exception.Message));
                        }
                    });
                }
                prepared.SharpData = null;
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException || exception is InvalidOperationException)
            {
                Debug.LogException(exception);
                SetStatusT("aerial.picture_not_kept", ("x", tile.X), ("y", tile.Y), ("reason", exception.Message));
            }
            Texture2D texture;
            if (prepared.ViewDxt != null)
            {
                texture = Dxt1TextureFromBytes("Imagery " + tile.X + ", " + tile.Y, prepared.ViewDxt, prepared.ViewWidth, prepared.ViewHeight, prepared.ViewMips);
            }
            else
            {
                texture = new Texture2D(prepared.ViewWidth, prepared.ViewHeight, TextureFormat.RGB24, true)
                {
                    wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Trilinear, anisoLevel = 4, name = "Imagery " + tile.X + ", " + tile.Y
                };
                texture.SetPixelData(prepared.ViewRows, 0);
                texture.Apply(true, false);
            }
            LayPicture(tile, texture, meta);
            return true;
        }

        /// <summary>
        /// The tile's picture on the ground, from the air or the user's own: shown or not, and how opaque against the
        /// others. Kept in the project with the other settings.
        /// </summary>
        private void AddImageryTileEditor(VisualElement container, OmsiTileSummary tile)
        {
            if (tile == null || session?.Workspace == null || geoSettings == null ||
                !session.Workspace.IsModified(OmsiMapSession.ImageryPath(tile)) && !HasOwnPicture(tile))
                return;
            var heading = new Label();
            LocBindings.TextUpper(heading, "aerial.tile.heading");
            heading.AddToClassList("inspector-section-heading");
            container.Add(heading);
            var factor = (float)geoSettings.OpacityOf(tile.X, tile.Y);
            var row = new VisualElement();
            row.AddToClassList("satellite-row");
            var show = new Toggle { value = factor > 0f };
            LocBindings.Text(show, "aerial.tile.show");
            LocBindings.Tooltip(show, "aerial.tile.show.tooltip");
            OptionControls.AsCheck(show);
            row.Add(show);
            var slider = new Slider(0f, 1f) { value = factor > 0f ? factor : 1f };
            LocBindings.Tooltip(slider, "aerial.tile.opacity.tooltip");
            slider.AddToClassList("new-map-slider");
            slider.AddToClassList("satellite-grow");
            row.Add(slider);
            var percent = new Label(Mathf.RoundToInt(slider.value * 100f) + " %");
            percent.AddToClassList("new-map-factor");
            row.Add(percent);
            container.Add(row);
            void Apply()
            {
                var value = show.value ? slider.value : 0f;
                percent.text = Mathf.RoundToInt(slider.value * 100f) + " %";
                slider.SetEnabled(show.value);
                geoSettings.SetOpacityOf(tile.X, tile.Y, value);
                groundRenderer?.SetImageryTileOpacity(tile.X, tile.Y, value);
                SaveGeo();
            }
            slider.SetEnabled(show.value);
            show.RegisterValueChangedCallback(_ => Apply());
            slider.RegisterValueChangedCallback(_ => Apply());
        }

        /// <summary>The terrain of the tiles beside the loaded heights bent to meet them, as one step.</summary>
        private void FitSteppedEdges()
        {
            if (steppedEdges.Count == 0 || currentSummary == null)
                return;
            if (!CanEdit)
            {
                SetStatus(ReadOnlyMessage("readonly.action.fit_edges"));
                return;
            }
            OmsiTerrainChange change;
            try
            {
                change = session.FitTerrainEdges(currentSummary, steppedEdges);
            }
            catch (Exception exception) when (exception is InvalidOperationException || exception is IOException || exception is InvalidDataException)
            {
                Debug.LogException(exception);
                SetStatusT("aerial.edges.not_fitted", ("reason", exception.Message));
                return;
            }
            steppedEdges = new List<OmsiTerrainEdge>();
            satelliteWindow?.ShowSteppedEdges(0);
            if (change == null)
            {
                SetStatusT("aerial.edges.met");
                return;
            }
            PushHistory(new ObjectEditStep { TerrainChange = change, Description = Loc.T("aerial.step.edges") });
            RefreshGround(change.Tiles);
            SetStatusT("aerial.edges.fitted", ("count", change.Tiles.Count));
        }

        private void ReadImageryPreferences()
        {
            try
            {
                var path = OmsiImageryPreferences.DefaultPath;
                imageryPreferences = File.Exists(path) ? OmsiImageryPreferences.Parse(File.ReadAllText(path)) : new OmsiImageryPreferences();
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
            {
                Debug.LogWarning("The imagery keys and servers could not be read: " + exception.Message);
                imageryPreferences = new OmsiImageryPreferences();
            }
        }

        private void SaveImageryPreferences()
        {
            try
            {
                var path = OmsiImageryPreferences.DefaultPath;
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path, imageryPreferences.ToString());
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
            {
                Debug.LogException(exception);
                SetStatusT("aerial.prefs_not_saved", ("reason", exception.Message));
            }
        }

        /// <summary>The sources in the window's list, with the keys and the own servers.</summary>
        private void ShowImagerySources()
        {
            if (satelliteWindow == null)
                return;
            var all = imageryPreferences.All();
            satelliteWindow.SetSources(all);
            var elevation = imageryPreferences.AllElevation();
            satelliteWindow.SetElevationSources(elevation);
            all.AddRange(elevation);
            satelliteWindow.ShowKeys(all, name => imageryPreferences.Key(name));
            UpdateTerrainAttribution();
        }

        private void UpdateTerrainAttribution()
        {
            var chosen = imageryPreferences.AllElevation().Find(source => source.Name == geoSettings?.ElevationSource);
            satelliteWindow?.ShowTerrainAttribution(chosen?.Attribution ?? loadedElevationSource?.Attribution);
        }

        /// <summary>
        /// Zoomed in closer than a tile's copy shows, the tiles near the middle of the view get their full picture, one each
        /// call, at most a few; tiles that left the view go back to their copy. Called a few times a second.
        /// </summary>
        private void TickSharpImagery()
        {
            if (groundRenderer == null || mapCanvas == null || currentSummary == null || session?.Workspace == null || !mapCanvas.HasView)
                return;
            if (Time.realtimeSinceStartup - sharpCheckedAt < 0.4f)
                return;
            sharpCheckedAt = Time.realtimeSinceStartup;
            var tileSize = currentSummary.TileSizeMeters;
            double centreX, centreY, metresPerPixel, reach;
            if (mapCanvas.ThreeDimensional)
            {
                centreX = mapCanvas.OrbitTarget.x + mapCanvas.OriginX;
                centreY = mapCanvas.OrbitTarget.y + mapCanvas.OriginY;
                // About what a screen pixel covers at the target, for the camera's field of view.
                metresPerPixel = mapCanvas.OrbitDistance * 0.0013;
                reach = mapCanvas.OrbitDistance * 1.2;
            }
            else
            {
                centreX = mapCanvas.Center.x + mapCanvas.OriginX;
                centreY = mapCanvas.Center.y + mapCanvas.OriginY;
                metresPerPixel = mapCanvas.MetersPerPixel;
                var bounds = mapCanvas.worldBound;
                reach = 0.5 * Math.Sqrt(bounds.width * bounds.width + bounds.height * bounds.height) * metresPerPixel;
            }
            var wanted = new List<KeyValuePair<double, OmsiTileSummary>>();
            if (groundRenderer.ImageryVisible && metresPerPixel < tileSize / ImageryPictureSize * 0.9)
            {
                var writeCount = session.Workspace.WriteCount;
                if (writeCount != sharpTileWriteCount)
                {
                    sharpTileAvailable.Clear();
                    sharpTileWriteCount = writeCount;
                }
                var maxDistance = reach + tileSize * 0.75;
                foreach (var tile in currentSummary.Tiles)
                {
                    if (!tile.IsAvailable)
                        continue;
                    var dx = (tile.X + 0.5) * tileSize - centreX;
                    var dy = (tile.Y + 0.5) * tileSize - centreY;
                    var distance = Math.Sqrt(dx * dx + dy * dy);
                    if (distance >= maxDistance)
                        continue;
                    if (HasOwnPicture(tile))
                    {
                        if (!OwnPictureIsSharper(tile))
                            continue;
                    }
                    else
                    {
                        var key = MapTileKey(tile);
                        if (!sharpTileAvailable.TryGetValue(key, out var hasSharp))
                        {
                            hasSharp = session.Workspace.IsModified(OmsiMapSession.ImageryViewPath(tile));
                            sharpTileAvailable[key] = hasSharp;
                        }
                        if (!hasSharp)
                            continue;
                    }
                    wanted.Add(new KeyValuePair<double, OmsiTileSummary>(distance, tile));
                }
            }
            wanted.Sort((a, b) => a.Key.CompareTo(b.Key));
            if (wanted.Count > SharpTileLimit)
                wanted.RemoveRange(SharpTileLimit, wanted.Count - SharpTileLimit);
            // A full picture whose tile left the view stays while there is room, the farthest going first; zoomed out, all go.
            var leftView = new List<KeyValuePair<double, KeyValuePair<int, int>>>();
            foreach (var sharp in groundRenderer.SharpTiles())
            {
                if (wanted.Exists(pair => pair.Value.X == sharp.Key && pair.Value.Y == sharp.Value))
                    continue;
                if (wanted.Count == 0)
                {
                    groundRenderer.SetSharpImagery(sharp.Key, sharp.Value, null);
                    continue;
                }
                var dx = (sharp.Key + 0.5) * tileSize - centreX;
                var dy = (sharp.Value + 0.5) * tileSize - centreY;
                leftView.Add(new KeyValuePair<double, KeyValuePair<int, int>>(Math.Sqrt(dx * dx + dy * dy), sharp));
            }
            leftView.Sort((a, b) => a.Key.CompareTo(b.Key));
            for (var index = Math.Max(0, SharpKeepLimit - wanted.Count); index < leftView.Count; index++)
                groundRenderer.SetSharpImagery(leftView[index].Value.Key, leftView[index].Value.Value, null);
            if (sharpLoading.Count > 0)
                return;
            var next = wanted.Find(pair => !groundRenderer.HasSharpImagery(pair.Value.X, pair.Value.Y) &&
                                           !ownSharpCutting.Contains(((long)pair.Value.X << 32) | (uint)pair.Value.Y) &&
                                           !sharpLoading.Contains(((long)pair.Value.X << 32) | (uint)pair.Value.Y)).Value;
            if (next == null)
                return;
            if (HasOwnPicture(next))
            {
                CutSharpOwnPiece(next);
                return;
            }
            StartSharpImageryLoad(next);
        }

        private void StartSharpImageryLoad(OmsiTileSummary tile, bool skipCache = false)
        {
            var key = ((long)tile.X << 32) | (uint)tile.Y;
            if (!sharpLoading.Add(key))
                return;
            var generation = aerialGeneration;
            var currentSession = session;
            var sharpPath = SharpFile(tile);
            Task.Run(() =>
            {
                var queued = false;
                try
                {
                    var stamp = currentSession.ImageryFileStamp(tile);
                    byte[] cachedBytes = null;
                    int cachedWidth = 0, cachedHeight = 0, cachedMips = 0, cachedFormat = 0, cachedOffset = 0, cachedLength = 0;
                    var hasCached = false;
                    if (!skipCache && stamp != null)
                    {
                        try
                        {
                            var bytes = sharpStore.Read(sharpPath);
                            if (OmsiSharpCache.TryRead(bytes, stamp, out cachedWidth, out cachedHeight, out cachedMips, out cachedFormat, out cachedOffset, out cachedLength))
                            {
                                cachedBytes = bytes;
                                hasCached = true;
                            }
                        }
                        catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
                        {
                            aerialMainThread.Enqueue(() => Debug.LogWarning("The compressed picture of tile " + tile.X + ", " + tile.Y + " could not be read: " + exception.Message));
                        }
                    }
                    if (hasCached)
                    {
                        queued = true;
                        aerialMainThread.Enqueue(() =>
                        {
                            sharpLoading.Remove(key);
                            if (generation != aerialGeneration || groundRenderer == null)
                                return;
                            var watch = System.Diagnostics.Stopwatch.StartNew();
                            var cached = SharpTextureFromBytes(tile, cachedBytes, cachedWidth, cachedHeight, cachedMips, cachedFormat, cachedOffset, cachedLength);
                            if (cached != null)
                            {
                                groundRenderer.SetSharpImagery(tile.X, tile.Y, cached);
                                LogSlowSharp(tile, watch.Elapsed.TotalMilliseconds, "from the kept copy");
                            }
                            else
                            {
                                StartSharpImageryLoad(tile, skipCache: true);
                            }
                        });
                        return;
                    }

                    var encoded = currentSession.ReadImagery(tile, out _);
                    var decoded = TryDecodeAerialRgb(encoded, out var width, out var height, out var rgb);
                    byte[] compressedDxt = null;
                    var compressedMips = 0;
                    if (decoded && width % 4 == 0 && height % 4 == 0)
                    {
                        // Compress DXT1 + mipmaps on the worker thread so sharp tiles never stall LateUpdate (ADR 062).
                        compressedDxt = OmsiDxt.EncodeWithMips(rgb, width, height, out compressedMips);
                        rgb = null;
                        if (stamp != null)
                        {
                            try
                            {
                                sharpStore.Write(sharpPath, OmsiSharpCache.Write(width, height, compressedMips, OmsiDxt.Dxt1Format, stamp, compressedDxt));
                            }
                            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
                            {
                                aerialMainThread.Enqueue(() => Debug.LogWarning("The compressed picture of tile " + tile.X + ", " + tile.Y + " could not be kept: " + exception.Message));
                            }
                        }
                    }
                    queued = true;
                    aerialMainThread.Enqueue(() =>
                    {
                        sharpLoading.Remove(key);
                        if (generation != aerialGeneration || groundRenderer == null || encoded == null)
                            return;
                        var watch = System.Diagnostics.Stopwatch.StartNew();
                        if (compressedDxt != null)
                        {
                            var dxtTexture = Dxt1TextureFromBytes("Sharp imagery " + tile.X + ", " + tile.Y, compressedDxt, width, height, compressedMips);
                            groundRenderer.SetSharpImagery(tile.X, tile.Y, dxtTexture);
                            LogSlowSharp(tile, watch.Elapsed.TotalMilliseconds, "worker dxt1 upload");
                            return;
                        }
                        Texture2D texture;
                        if (decoded)
                        {
                            texture = new Texture2D(width, height, TextureFormat.RGB24, true)
                            {
                                wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Trilinear, anisoLevel = 4, name = "Sharp imagery " + tile.X + ", " + tile.Y
                            };
                            texture.SetPixelData(rgb, 0);
                            texture.Apply(true, false);
                        }
                        else
                        {
                            texture = new Texture2D(2, 2, TextureFormat.RGB24, true)
                            {
                                wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Trilinear, anisoLevel = 4, name = "Sharp imagery " + tile.X + ", " + tile.Y
                            };
                            if (!texture.LoadImage(encoded, false))
                            {
                                Destroy(texture);
                                return;
                            }
                        }
                        var decodedMs = watch.Elapsed.TotalMilliseconds;
                        texture.Compress(false);
                        var compressedMs = watch.Elapsed.TotalMilliseconds;
                        byte[] raw = null;
                        int rawWidth = 0, rawHeight = 0, rawMips = 0, rawFormat = 0;
                        if (stamp != null)
                        {
                            raw = texture.GetRawTextureData();
                            rawWidth = texture.width;
                            rawHeight = texture.height;
                            rawMips = texture.mipmapCount;
                            rawFormat = (int)texture.format;
                        }
                        texture.Apply(false, true);
                        groundRenderer.SetSharpImagery(tile.X, tile.Y, texture);
                        LogSlowSharp(tile, watch.Elapsed.TotalMilliseconds, "upload " + decodedMs.ToString("0") + ", compress " +
                                                                            (compressedMs - decodedMs).ToString("0") + ", apply " +
                                                                            (watch.Elapsed.TotalMilliseconds - compressedMs).ToString("0") + " ms");
                        if (raw != null)
                        {
                            Task.Run(() =>
                            {
                                try
                                {
                                    sharpStore.Write(sharpPath, OmsiSharpCache.Write(rawWidth, rawHeight, rawMips, rawFormat, stamp, raw));
                                }
                                catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
                                {
                                    aerialMainThread.Enqueue(() => Debug.LogWarning("The compressed picture of tile " + tile.X + ", " + tile.Y + " could not be kept: " + exception.Message));
                                }
                            });
                        }
                    });
                }
                catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
                {
                    if (!queued)
                        aerialMainThread.Enqueue(() =>
                        {
                            sharpLoading.Remove(key);
                            Debug.LogWarning("The full picture of tile " + tile.X + ", " + tile.Y + " could not be read: " + exception.Message);
                        });
                }
                finally
                {
                    if (!queued)
                        aerialMainThread.Enqueue(() => sharpLoading.Remove(key));
                }
            });
        }

        private static bool TryDecodeAerialRgb(byte[] encoded, out int width, out int height, out byte[] rgb)
        {
            width = 0;
            height = 0;
            rgb = null;
            if (encoded == null || encoded.Length < 8)
                return false;
            try
            {
                var image = StbImageSharp.ImageResult.FromMemory(encoded, StbImageSharp.ColorComponents.RedGreenBlue);
                if (image == null || image.Width <= 0 || image.Height <= 0 || image.Data == null || image.Data.Length != image.Width * image.Height * 3)
                    return false;
                // Flip top-to-bottom rows into Unity's bottom-up texture row order to match Texture2D.LoadImage.
                var rowBytes = image.Width * 3;
                var flipped = new byte[image.Data.Length];
                for (var row = 0; row < image.Height; row++)
                    Buffer.BlockCopy(image.Data, row * rowBytes, flipped, (image.Height - 1 - row) * rowBytes, rowBytes);
                width = image.Width;
                height = image.Height;
                rgb = flipped;
                return true;
            }
            catch (Exception exception) when (exception is InvalidOperationException || exception is IOException || exception is ArgumentException)
            {
                return false;
            }
        }

        /// <summary>Where a tile's compressed full picture is kept: the cache folder, under a name of this project.</summary>
        private string SharpFile(OmsiTileSummary tile)
        {
            return sharpStore.FileFor(OmsiSharpStore.ProjectKey(session.Workspace.WorkspacePath), tile.FileName);
        }

        private static Texture2D SharpTextureFromBytes(OmsiTileSummary tile, byte[] bytes, int width, int height, int mips, int format, int offset, int length)
        {
            var texture = new Texture2D(width, height, (TextureFormat)format, mips > 1)
            {
                wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Trilinear, anisoLevel = 4, name = "Sharp imagery " + tile.X + ", " + tile.Y
            };
            var handle = System.Runtime.InteropServices.GCHandle.Alloc(bytes, System.Runtime.InteropServices.GCHandleType.Pinned);
            try
            {
                if (texture.mipmapCount != mips)
                    throw new UnityException("The kept copy has " + mips + " levels, the texture " + texture.mipmapCount + ".");
                texture.LoadRawTextureData(handle.AddrOfPinnedObject() + offset, length);
            }
            catch (UnityException exception)
            {
                // Not usable here (another format, a cut file): the picture is made from its JPEG again.
                Debug.LogWarning("The compressed picture of tile " + tile.X + ", " + tile.Y + " was not used: " + exception.Message);
                Destroy(texture);
                return null;
            }
            finally
            {
                handle.Free();
            }
            texture.Apply(false, true);
            return texture;
        }

        /// <summary>Like the vector layer, says when a step held up a frame: reading, decoding, compressing and uploading run on the main thread.</summary>
        private static void LogSlowSharp(OmsiTileSummary tile, double milliseconds, string detail)
        {
            if (milliseconds > 50.0)
                Debug.Log("Sharp imagery " + tile.X + ", " + tile.Y + " took " + milliseconds.ToString("0") + " ms: " + detail + ".");
        }

        private static Texture2D Dxt1TextureFromBytes(string name, byte[] bytes, int width, int height, int mips)
        {
            var texture = new Texture2D(width, height, TextureFormat.DXT1, mips > 1)
            {
                wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Trilinear, anisoLevel = 4, name = name
            };
            texture.LoadRawTextureData(bytes);
            texture.Apply(false, true);
            return texture;
        }

        private void LayPicture(OmsiTileSummary tile, Texture2D texture, OmsiImageryMeta meta)
        {
            // An own picture on the tile stays on top; the picture from the air waits in the project.
            if (HasOwnPicture(tile))
            {
                Destroy(texture);
                return;
            }
            if (texture.format != TextureFormat.DXT1)
            {
                texture.Compress(false);
                texture.Apply(false, true);
            }
            groundRenderer.SetImagery(tile.X, tile.Y, texture);
            imagerySources[MapTileKey(tile)] = meta?.Source;
            if (meta?.Stamp != null)
                imageryStamps[MapTileKey(tile)] = meta.Stamp;
            else
                imageryStamps.Remove(MapTileKey(tile));
            // A picture cut for another place of the map is laid where its ground belongs now.
            RefreshImageryPlacement(tile.X, tile.Y);
            UpdateImageryAttribution();
        }

        private OmsiImagerySource FindImagerySource(string name)
        {
            foreach (var source in imageryPreferences.All())
                if (source.Name == name)
                    return source;
            return name == OmsiImagerySource.OsmMap.Name ? OmsiImagerySource.OsmMap : null;
        }

        private OmsiTrueTypeFont osmFont;
        private bool osmFontRead;

        /// <summary>Inter's letters for the names on the drawn OpenStreetMap map, kept beside the interface's font.</summary>
        private OmsiTrueTypeFont OsmFont()
        {
            if (osmFontRead)
                return osmFont;
            osmFontRead = true;
            var asset = Resources.Load<TextAsset>("Fonts/Inter-Regular-Outlines");
            try
            {
                osmFont = asset != null ? new OmsiTrueTypeFont(asset.bytes) : null;
            }
            catch (InvalidDataException exception)
            {
                Debug.LogWarning("The font for map names cannot be read: " + exception.Message);
            }
            if (osmFont == null)
                Debug.LogWarning("The OpenStreetMap map is drawn without names: Fonts/Inter-Regular-Outlines is missing.");
            return osmFont;
        }

        private static long MapTileKey(OmsiTileSummary tile)
        {
            return ((long)tile.X << 32) | (uint)tile.Y;
        }

        /// <summary>The sources of the pictures on the ground, as their terms ask, while the pictures show.</summary>
        private void UpdateImageryAttribution()
        {
            if (imageryAttribution == null)
                return;
            var names = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var name in imagerySources.Values)
                if (!string.IsNullOrEmpty(name))
                    names.Add(name);
            var lines = new List<string>();
            foreach (var name in names)
            {
                lines.Add(FindImagerySource(name)?.Attribution ?? name);
            }
            var visible = lines.Count > 0 && groundRenderer != null && groundRenderer.ImageryVisible && groundRenderer.ImageryTileCount > 0;
            imageryAttribution.text = string.Join("  ·  ", lines);
            imageryAttribution.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;
        }

        /// <summary>
        /// Turns a picture's file into pixels for the background job: PNG on its own thread, JPEG on the main thread, which
        /// is the only one Unity decodes on. Null where it cannot be read.
        /// </summary>
        private OmsiRgbImage DecodeOnMainThread(byte[] bytes, CancellationToken cancel)
        {
            if (bytes.Length > 8 && bytes[0] == 0x89 && bytes[1] == (byte)'P' && bytes[2] == (byte)'N' && bytes[3] == (byte)'G')
            {
                try
                {
                    return OmsiPng.DecodeRgb(bytes);
                }
                catch (InvalidDataException)
                {
                    return null;
                }
            }
            try
            {
                var image = StbImageSharp.ImageResult.FromMemory(bytes, StbImageSharp.ColorComponents.RedGreenBlue);
                if (image != null && image.Width > 0 && image.Height > 0 && image.Data != null && image.Data.Length == image.Width * image.Height * 3)
                    return new OmsiRgbImage(image.Width, image.Height, image.Data);
            }
            catch (Exception exception) when (exception is InvalidOperationException || exception is IOException || exception is ArgumentException)
            {
            }
            OmsiRgbImage result = null;
            var done = new ManualResetEventSlim();
            aerialMainThread.Enqueue(() =>
            {
                try
                {
                    result = DecodePicture(bytes);
                }
                finally
                {
                    done.Set();
                }
            });
            // Cancelling ends the wait; the shell stops pumping only on quit, which cancels too.
            done.Wait(cancel);
            return result;
        }

        private static OmsiRgbImage DecodePicture(byte[] bytes)
        {
            var texture = new Texture2D(2, 2, TextureFormat.RGB24, false);
            try
            {
                if (!texture.LoadImage(bytes, false))
                    return null;
                var pixels = texture.GetPixels32();
                var width = texture.width;
                var height = texture.height;
                var rgb = new byte[width * height * 3];
                for (var y = 0; y < height; y++)
                {
                    var from = (height - 1 - y) * width;
                    for (var x = 0; x < width; x++)
                    {
                        var pixel = pixels[from + x];
                        var index = (y * width + x) * 3;
                        rgb[index] = pixel.r;
                        rgb[index + 1] = pixel.g;
                        rgb[index + 2] = pixel.b;
                    }
                }
                return new OmsiRgbImage(width, height, rgb);
            }
            finally
            {
                Destroy(texture);
            }
        }

        /// <summary>
        /// A map was opened: the pictures of the one before go, a load still running stops, and the project's own pictures
        /// are laid on the ground a few each frame. The same map read again, as after adding a tile, keeps its pictures
        /// and its load; only pictures of tiles no longer there go.
        /// </summary>
        private void LoadStoredImagery(string mapKey)
        {
            if (mapKey == aerialMapKey && currentSummary != null)
            {
                var present = new HashSet<long>();
                foreach (var tile in currentSummary.Tiles)
                    if (tile.IsAvailable)
                        present.Add(MapTileKey(tile));
                foreach (var key in new List<long>(imagerySources.Keys))
                    if (!present.Contains(key))
                    {
                        groundRenderer?.SetImagery((int)(key >> 32), (int)(key & 0xffffffffL), null);
                        imagerySources.Remove(key);
                        imageryStamps.Remove(key);
                    }
                UpdateImageryAttribution();
                if (satelliteWindow != null && IsShown(satelliteWindow))
                    OpenSatelliteWindow();
                return;
            }
            aerialMapKey = mapKey;
            loadedElevationSource = null;
            satelliteTabChosen = false;
            autoTiles.Clear();
            steppedEdges = new List<OmsiTerrainEdge>();
            satelliteWindow?.ShowSteppedEdges(0);
            aerialGeneration++;
            aerialCancel?.Cancel();
            aerialCancel = null;
            aerialTask = null;
            storedImagery.Clear();
            sharpLoading.Clear();
            sharpTileAvailable.Clear();
            sharpTileWriteCount = -1;
            storedImageryReading = false;
            imagerySources.Clear();
            imageryStamps.Clear();
            for (var index = 0; index < fitPoints.Length; index++)
                fitPoints[index] = null;
            groundRenderer?.ClearImagery();
            geoSettings = session?.Workspace != null ? session.ReadGeoSettings() : null;
            // Compressed pictures that an earlier version kept in the project go; they are kept in the cache folder now.
            var cleanupSession = session;
            if (cleanupSession?.Workspace != null)
                Task.Run(() =>
                {
                    try
                    {
                        cleanupSession.RemoveLegacySharpCopies();
                    }
                    catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
                    {
                        aerialMainThread.Enqueue(() => Debug.LogWarning("Old compressed pictures could not be taken out of the project: " + exception.Message));
                    }
                });
            if (groundRenderer != null)
            {
                groundRenderer.ImageryVisible = geoSettings?.ShowImagery ?? true;
                groundRenderer.ImageryOpacity = (float)(geoSettings?.ImageryOpacity ?? 1.0);
                groundRenderer.ClearImageryTileOpacity();
                if (geoSettings != null)
                    foreach (var pair in geoSettings.TileOpacity)
                        groundRenderer.SetImageryTileOpacity((int)(pair.Key >> 32), (int)(pair.Key & 0xffffffffL), (float)pair.Value);
            }
            UpdateImageryAttribution();
            if (satelliteWindow != null && IsShown(satelliteWindow))
            {
                if (geoSettings == null)
                    HidePopup(satelliteWindow);
                else
                    OpenSatelliteWindow();
            }
            ownPictures = new List<OmsiOwnPicture>();
            ownPictureTiles.Clear();
            if (session?.Workspace == null || currentSummary == null)
                return;
            foreach (var tile in currentSummary.Tiles)
                if (tile.IsAvailable && session.Workspace.IsModified(OmsiMapSession.ImageryPath(tile)))
                    storedImagery.Enqueue(tile);
            LoadOwnPictures();
            int west = int.MaxValue, south = int.MaxValue, east = int.MinValue, north = int.MinValue;
            foreach (var tile in currentSummary.Tiles)
                if (tile.IsAvailable)
                {
                    west = Math.Min(west, tile.X);
                    south = Math.Min(south, tile.Y);
                    east = Math.Max(east, tile.X);
                    north = Math.Max(north, tile.Y);
                }
            if (west <= east)
                satelliteWindow?.SetPictureTiles(west, south, east, north);
        }

        /// <summary>Runs what the background work handed to the main thread, and lays stored pictures, within a few milliseconds.</summary>
        private void PumpAerial()
        {
            var started = Time.realtimeSinceStartup;
            while (Time.realtimeSinceStartup - started < 0.012f && aerialMainThread.TryDequeue(out var action))
                action();
            TickOwnPictures();
            TickSharpImagery();
            if (!storedImageryReading && storedImagery.Count > 0 && session != null)
            {
                var tile = storedImagery.Dequeue();
                var generation = aerialGeneration;
                var currentSession = session;
                storedImageryReading = true;
                Task.Run(() =>
                {
                    var queued = false;
                    try
                    {
                        var bytes = currentSession.ReadImageryForView(tile, out var meta, out _);
                        var decoded = TryDecodeAerialRgb(bytes, out var width, out var height, out var rgb);
                        byte[] viewDxt = null;
                        var viewMips = 0;
                        if (decoded && width % 4 == 0 && height % 4 == 0)
                        {
                            viewDxt = OmsiDxt.EncodeWithMips(rgb, width, height, out viewMips);
                            rgb = null;
                        }
                        queued = true;
                        aerialMainThread.Enqueue(() =>
                        {
                            storedImageryReading = false;
                            if (generation != aerialGeneration || groundRenderer == null || bytes == null)
                                return;
                            Texture2D texture;
                            if (viewDxt != null)
                            {
                                texture = Dxt1TextureFromBytes("Imagery " + tile.X + ", " + tile.Y, viewDxt, width, height, viewMips);
                            }
                            else if (decoded)
                            {
                                texture = new Texture2D(width, height, TextureFormat.RGB24, true)
                                {
                                    wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Trilinear, anisoLevel = 4, name = "Imagery " + tile.X + ", " + tile.Y
                                };
                                texture.SetPixelData(rgb, 0);
                                texture.Apply(true, false);
                            }
                            else
                            {
                                texture = new Texture2D(2, 2, TextureFormat.RGB24, true)
                                {
                                    wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Trilinear, anisoLevel = 4, name = "Imagery " + tile.X + ", " + tile.Y
                                };
                                if (!texture.LoadImage(bytes, false))
                                {
                                    Destroy(texture);
                                    Debug.LogWarning("The picture of tile " + tile.X + ", " + tile.Y + " could not be read.");
                                    return;
                                }
                            }
                            if (meta != null && geoSettings != null && meta.Stamp != Georeference()?.Stamp)
                                Debug.Log("The picture of tile " + tile.X + ", " + tile.Y + " was made for another place of the map.");
                            LayPicture(tile, texture, meta);
                        });
                    }
                    finally
                    {
                        if (!queued)
                            aerialMainThread.Enqueue(() => storedImageryReading = false);
                    }
                });
            }
            if (satelliteWindow != null && IsShown(satelliteWindow))
            {
                var chosen = selectedTile != null && selectedTile.IsAvailable;
                if (satelliteTileChosen != chosen)
                {
                    satelliteTileChosen = chosen;
                    satelliteWindow.ShowTileChosen(chosen);
                }
            }
        }

        /// <summary>The status for the player log, as the batch checks read it.</summary>
        private void LogSatellite()
        {
            var text = statusLabel?.text ?? string.Empty;
            Debug.Log(text.StartsWith("Satellite:", StringComparison.Ordinal) ? text : "Satellite: " + text);
        }

        private void OnDestroy()
        {
            aerialCancel?.Cancel();
            satelliteWindow?.WorldMap.Shutdown();
            ReleaseProfiler();
            ReleaseLocalization();
        }

        /// <summary>
        /// -satellite opens the window; -satelliteSearch &lt;text&gt; finds a place; -satellitePlace &lt;latitude&gt; &lt;longitude&gt;
        /// [rotation] lays the map's middle there (-satelliteRef, -satelliteAt, -satelliteScale, -satelliteMove and -satelliteFit
        /// place it exactly, see <see cref="ApplyPlacementArguments"/>); -satelliteSource &lt;name&gt; chooses a source; -satelliteTile &lt;x&gt; &lt;y&gt; selects
        /// a tile; -satelliteLoad all|tile|heights [-satelliteHeights] loads and waits for the end; -satelliteFitEdges fits the
        /// edges beside loaded heights; -satelliteSize 0|1024|2048|4096 sets the picture size; -satelliteOpacity &lt;0..1&gt;.
        /// Statuses go to the log as "Satellite:".
        /// </summary>
        private IEnumerator RunSatelliteArguments(string[] args)
        {
            string Argument(string name, int offset)
            {
                var index = Array.IndexOf(args, name);
                return index >= 0 && index + offset < args.Length ? args[index + offset] : null;
            }
            // -waterCorners <x> <y> <south-west> <south-east> <north-west> <north-east> gives a tile's water four heights;
            // -tileOpacity <x> <y> <0..1> sets how opaque one tile's picture lies.
            if (int.TryParse(Argument("-waterCorners", 1), out var waterX) && int.TryParse(Argument("-waterCorners", 2), out var waterY))
            {
                var corners = new float[4];
                var read = true;
                for (var corner = 0; corner < 4; corner++)
                    read &= float.TryParse(Argument("-waterCorners", 3 + corner), NumberStyles.Float, CultureInfo.InvariantCulture, out corners[corner]);
                var waterTile = currentSummary?.Tiles.Find(tile => tile.X == waterX && tile.Y == waterY);
                if (read && waterTile != null)
                {
                    var waterWait = Time.realtimeSinceStartup;
                    while (groundRenderer != null && groundRenderer.IsLoading && Time.realtimeSinceStartup - waterWait < 300f)
                        yield return null;
                    SetTileWaterCorners(waterTile, corners);
                    Debug.Log("Water: " + statusLabel?.text);
                }
            }
            if (int.TryParse(Argument("-tileOpacity", 1), out var opacityX) && int.TryParse(Argument("-tileOpacity", 2), out var opacityY) &&
                float.TryParse(Argument("-tileOpacity", 3), NumberStyles.Float, CultureInfo.InvariantCulture, out var tileOpacity) && geoSettings != null)
            {
                geoSettings.SetOpacityOf(opacityX, opacityY, tileOpacity);
                groundRenderer?.SetImageryTileOpacity(opacityX, opacityY, tileOpacity);
                SaveGeo();
            }
            if (Array.IndexOf(args, "-satellite") < 0)
                yield break;
            var groundWait = Time.realtimeSinceStartup;
            while (groundRenderer != null && groundRenderer.IsLoading && Time.realtimeSinceStartup - groundWait < 300f)
                yield return null;
            while (storedImagery.Count > 0)
                yield return null;
            var autoWait = Time.realtimeSinceStartup;
            while ((aerialTask != null || autoTiles.Count > 0) && Time.realtimeSinceStartup - autoWait < 600f)
                yield return null;
            OpenSatelliteWindow();
            if (!IsShown(satelliteWindow))
            {
                LogSatellite();
                yield break;
            }
            var search = Argument("-satelliteSearch", 1);
            if (search != null)
            {
                SearchPlace(search);
                var searchWait = Time.realtimeSinceStartup;
                while (satelliteWindow.WorldMap.Marker == null && Time.realtimeSinceStartup - searchWait < 30f)
                    yield return null;
            }
            if (double.TryParse(Argument("-satellitePlace", 1), NumberStyles.Float, CultureInfo.InvariantCulture, out var latitude) &&
                double.TryParse(Argument("-satellitePlace", 2), NumberStyles.Float, CultureInfo.InvariantCulture, out var longitude))
            {
                PlaceMapAt(OmsiGeoreference.MercatorOf(latitude, longitude));
                if (double.TryParse(Argument("-satellitePlace", 3), NumberStyles.Float, CultureInfo.InvariantCulture, out var rotation) && geoSettings?.Anchor != null)
                {
                    geoSettings.Anchor.RotationDegrees = rotation;
                    SaveGeo();
                    ShowGeo();
                }
                OpenSatelliteWindow();
                LogSatellite();
            }
            ApplyPlacementArguments(args);
            if (int.TryParse(Argument("-satelliteSize", 1), out var pictureSize) && geoSettings != null)
            {
                geoSettings.PictureSize = pictureSize;
                SaveGeo();
            }
            var elevation = Argument("-satelliteElevation", 1);
            if (elevation != null && geoSettings != null)
            {
                loadedElevationSource = null;
                geoSettings.ElevationSource = string.Equals(elevation, "best", StringComparison.OrdinalIgnoreCase) ? null : elevation;
                SaveGeo();
                ShowGeo();
            }
            var source = Argument("-satelliteSource", 1);
            if (source != null && geoSettings != null)
            {
                geoSettings.Source = source == "sharpest" ? null : source;
                SaveGeo();
                ShowGeo();
            }
            if (float.TryParse(Argument("-satelliteOpacity", 1), NumberStyles.Float, CultureInfo.InvariantCulture, out var opacity) && groundRenderer != null)
            {
                groundRenderer.ImageryOpacity = opacity;
                if (geoSettings != null)
                {
                    geoSettings.ImageryOpacity = opacity;
                    SaveGeo();
                    ShowGeo();
                }
            }
            if (int.TryParse(Argument("-satelliteTile", 1), out var chosenX) && int.TryParse(Argument("-satelliteTile", 2), out var chosenY))
                selectedTile = currentSummary.Tiles.Find(tile => tile.X == chosenX && tile.Y == chosenY) ?? selectedTile;
            // -pictureLoad <file> [west south east north] lays an own picture; -pictureFit <turn> <east> <north> <size> lines it up.
            var pictureFile = Argument("-pictureLoad", 1);
            if (pictureFile != null)
            {
                if (int.TryParse(Argument("-pictureLoad", 2), out var pictureWest) && int.TryParse(Argument("-pictureLoad", 3), out var pictureSouth) &&
                    int.TryParse(Argument("-pictureLoad", 4), out var pictureEast) && int.TryParse(Argument("-pictureLoad", 5), out var pictureNorth))
                    LoadOwnPicture(pictureWest, pictureSouth, pictureEast, pictureNorth, pictureFile);
                else
                    LoadOwnPicture(0, 0, 0, 0, pictureFile);
                var pictureWait = Time.realtimeSinceStartup;
                while (ownPictureLoadCount > 0 && Time.realtimeSinceStartup - pictureWait < 30f)
                    yield return null;
                if (double.TryParse(Argument("-pictureFit", 1), NumberStyles.Float, CultureInfo.InvariantCulture, out var turn) &&
                    double.TryParse(Argument("-pictureFit", 2), NumberStyles.Float, CultureInfo.InvariantCulture, out var east) &&
                    double.TryParse(Argument("-pictureFit", 3), NumberStyles.Float, CultureInfo.InvariantCulture, out var north) &&
                    double.TryParse(Argument("-pictureFit", 4), NumberStyles.Float, CultureInfo.InvariantCulture, out var size))
                {
                    var fit = ownPictures.Find(item => item.Id == selectedPictureId)?.Clone();
                    if (fit != null)
                    {
                        fit.Rotation = turn;
                        fit.OffsetX = east;
                        fit.OffsetY = north;
                        fit.Scale = size;
                        ChangePictureFit(fit);
                    }
                }
                var cutWait = Time.realtimeSinceStartup;
                while (Time.realtimeSinceStartup - cutWait < 3f)
                    yield return null;
                LogSatellite();
            }
            var load = Argument("-satelliteLoad", 1);
            if (load != null)
            {
                StartAerialLoad(load == "tile", load != "heights", load == "heights" || Array.IndexOf(args, "-satelliteHeights") >= 0);
                var loadWait = Time.realtimeSinceStartup;
                while (aerialTask != null && Time.realtimeSinceStartup - loadWait < 600f)
                    yield return null;
                // The last pictures reach the ground through the main thread's queue.
                for (var frame = 0; frame < 10; frame++)
                    yield return null;
                LogSatellite();
                if (steppedEdges.Count > 0)
                    Debug.Log("Satellite: " + steppedEdges.Count + " stepped edge(s) beside the loaded heights.");
            }
            // -satelliteFitEdges bends the tiles beside loaded heights to meet them.
            if (Array.IndexOf(args, "-satelliteFitEdges") >= 0)
            {
                FitSteppedEdges();
                LogSatellite();
            }
            // Zoomed in, the full pictures of the tiles in view come a few times a second.
            var sharpWait = Time.realtimeSinceStartup;
            while (Time.realtimeSinceStartup - sharpWait < 5f)
                yield return null;
            Debug.Log("Satellite: " + groundRenderer.SharpTiles().Count + " tile(s) with their full picture.");
        }
    }
}
