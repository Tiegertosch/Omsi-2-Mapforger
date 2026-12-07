# Main-Thread Offloading & Hitch Elimination Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use `subagent-driven-development` (recommended) or `executing-plans` to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Eliminate multi-second UI freezes and interactive frame hitches across OMSI MapWorks by moving all Unity-independent I/O, parsing, geometry, image prep, and indexing off the main thread, and time-slicing or spatially indexing the remaining main-thread-only Unity operations.

**Architecture:** Leverage the existing clean assembly boundary (`Editor.OMSI` has zero Unity dependencies) so all file I/O, format parsing, mesh/ribbon/polyline/terrain math, image decoding/packing, and map indexing run on `Task.Run` / `Parallel.For` workers. Synchronize back to the Unity main thread using the codebase's established patterns: generation-guarded coroutines (`EditorShellMapOpening.cs`), scheduled polling (`rootElement.schedule.Execute`), and frame-budgeted queues (`UploadBudgetMilliseconds = 8` in `MapGroundRenderer` / `MapObjectRenderer`).

**Tech Stack:** Unity `6000.6.6f1` (URP `17.6.0`, UI Toolkit, Mono scripting backend), C# (.NET Standard / .NET Framework 4.7.2), `System.Threading.Tasks`, `StbImageSharp` (`ObjectTexturePreparation`), `AsyncGPUReadback`, NUnit EditMode tests.

## Global Constraints

- **Original map is never modified**; all writes go through `OmsiMapWorkspace` (atomic temp-file writes) or explicit export to a separate folder (`CLAUDE.md` hard rule 1).
- **Lossless OMSI format preservation** (encoding, BOM, line endings, unknown records untouched).
- **Code/comments/identifiers/UI strings in English**; 4 spaces, LF, Allman braces, block-scoped namespaces (`CLAUDE.md`, `.editorconfig`).
- **Unity main-thread API rule:** Never touch `UnityEngine.Object`, `Texture2D`, `Mesh`, `Material`, `GameObject`, `VisualElement`, or `Graphics` from worker threads. Value types (`Vector2`, `Vector3`, `Quaternion`, `Matrix4x4`, `Bounds`, `Color32`) and all of `Editor.OMSI` / `Editor.Core` are safe on workers.
- **No silent lock-free mutation races:** Before spawning `Task.Run` over mutable `OmsiMapSummary` / `OmsiMapWorkspace` state, either snapshot the needed data or lock editing (`CanEdit` / modal busy state) and guard completion with a monotonically increasing generation counter (or `ReferenceEquals(summary, currentSummary)` check).
- **Avoid `OrdinalIgnoreCase` dictionary lookups inside hot loops** (Mono costs ~1.5 µs per lookup); cache per-string lookups in an `Ordinal` dictionary.
- **Verification:** Pure C# logic verified via EditMode tests (`Editor.Tests`) or Roslyn NUnit runner; Unity render/UI phases verified via `EditorShellBenchmark` and headless player screenshots on Grundorf and Berlin-Spandau / large test maps.

---

## Phase Overview (Independently Shippable Milestones)

| Phase | Focus | Impact | Risk |
|---|---|---|---|
| **Phase 1** | Multi-second UI/Dialog I/O lockups (Signal Wizard, Export, Heightmap/DEM, `ReloadMap`, small sync I/O) | Eliminates worst 2–15s UI freezes | Low |
| **Phase 2** | Blocking `.Wait()`/`.GetResult()` calls, Road Builder batch rebuild, Timetable & Object List indexing | Eliminates first-edit & tool-open freezes | Low–Medium |
| **Phase 3** | Object Preview pipeline (`MapObjectRendererPreviews`, `ObjectTexturePreparation`, `AsyncGPUReadback`) | Eliminates asset browser scroll stutters & GPU stalls | Medium |
| **Phase 4** | World Renderers (`MapGroundRenderer`, `MapObjectRenderer`, `Placements`, `Loading`, `Contours`) | Eliminates load/edit/eviction spikes & streaming stalls | Medium–High |
| **Phase 5** | 2D/3D Canvas, Picking & Spatial Indexing (`MapCanvas*`, `EditorShellPaths`) | Eliminates first-3D-click freeze & per-frame/per-hover O(N)/O(T²) stalls | Medium–High |
| **Phase 6** | Profiler scopes, Benchmarks, Visual Regression & Docs | Proves gains & prevents regressions | Low |

---

# Phase 1: Eliminate Multi-Second Dialog & File-I/O Lockups

> **Goal:** Remove every multi-second synchronous file/disk freeze triggered from menus, dialogs, and tile operations. Every task in this phase offloads pure `Editor.OMSI` / `System.IO` work onto `Task.Run`.

### Task 1.1: Offload Signal Wizard Full-Installation `.sco` & Cross-Map `.map` Scan

**Files:**
- Modify: `Assets/_Project/Scripts/UI/EditorShellSignalWizard.cs:620-696, 754-801, 890-924`
- Test: `Assets/_Project/Tests/Editor/SignalWizardAsyncTests.cs` (new, or extend existing signal wizard tests)

**Why:** Opening the Signal Wizard scans *all* `*.sco` files in `Sceneryobjects/` (10k–30k+ files) with `File.ReadAllBytes` (`FindSignalHeadTypes`) and enumerates other maps' `tile_*.map` files (`ReferenceUsage`) synchronously on the main thread. Both methods are already `private static` and touch no Unity APIs (only `Debug.Log*`).

**Steps:**
- [ ] **Step 1: Extract pure-C# logging callback / return diagnostics from `FindSignalHeadTypes` and `ReferenceUsage`** so worker threads never call `Debug.Log*` directly if avoidable, and make them testable in isolation.
- [ ] **Step 2: Add generation-guarded background task state** (`signalHeadTypesTask`, `signalHeadTypesRoot`, `signalUsageTask`, `signalUsageKey`) to `EditorShellSignalWizard.cs`.
- [ ] **Step 3: Kick off `Task.Run` when the Signal Wizard opens (or lazily warm on installation scan)**, show a loading state/spinner in the Signal Wizard UI while pending, and poll via `rootElement.schedule.Execute(...).Every(50)` (matching `RunMapCheck`).
- [ ] **Step 4: Guard completion** against closed wizard or switched map (`generation` / `currentSummary` check) before populating dropdowns.
- [ ] **Step 5: Add EditMode test** verifying `FindSignalHeadTypes` and `ReferenceUsage` return identical results when run on a background `Task.Run` over a temp OMSI tree.
- [ ] **Step 6: Run tests and commit** (`Offload signal wizard installation scan to background thread`).

---

### Task 1.2: Offload Full-Map Export (`ExportMap` → `OmsiMapExporter.Export`)

**Files:**
- Modify: `Assets/_Project/Scripts/UI/EditorShellBootstrap.cs:8886-8913` (and busy-guard flag in `CanEdit` / export dialog)
- Test: `Assets/_Project/Tests/Editor/MapExportAsyncTests.cs` (or existing `OmsiMapExporterTests.cs`)

**Why:** `OmsiMapExporter.Export` recursively copies the entire map directory (hundreds of MB / thousands of files on Berlin-Spandau), writes modified workspace files, updates `global.cfg`, and swaps folders synchronously on the main thread.

**Steps:**
- [ ] **Step 1: Add `private bool exportingMap;` (or `Task<OmsiExportReport> exportTask;`)** and include `!exportingMap` in `CanEdit` / disable export dialog confirm & cancel buttons while active so workspace state cannot mutate concurrently.
- [ ] **Step 2: Capture immutable arguments on main thread** (`workspace`, `target`, `friendlyName`, `summaryReference`), set status `"Exporting map..."`, and run `OmsiMapExporter.Export(workspace, target, friendlyName)` inside `Task.Run`.
- [ ] **Step 3: Poll completion via coroutine or `rootElement.schedule.Execute`:** on fault, log exception and show error status; on success, hide export dialog, call `RefreshAfterChange(null)` if `report.InPlace`, and update status with export result.
- [ ] **Step 4: Verify export tests pass** (including in-place export and separate-folder export) and commit (`Offload map export to background thread`).

---

### Task 1.3: Offload Heightmap & GeoTIFF/ASC DEM Load, Apply, and Export

**Files:**
- Modify: `Assets/_Project/Scripts/UI/EditorShellBootstrap.cs:6337-6505` (`ExportHeightMap`, `ChooseHeightMap`, `LayHeightMap`)
- Modify: `Assets/_Project/Scripts/UI/TerrainToolOptions.cs` (add busy/loading indicator toggle while DEM/heightmap job runs)
- Test: Existing `OmsiHeightMapTests.cs` / `OmsiGeoDemTests.cs`

**Why:** `ChooseHeightMap` reads and parses 50–500 MB GeoTIFF/ASC/PNG files synchronously; `LayHeightMap` reprojects/smooths up to 2.85M vertices and writes up to 766 `.terrain` files synchronously; `ExportHeightMap` reads all 766 `.terrain` files and encodes a large 16-bit PNG synchronously.

**Steps:**
- [ ] **Step 1: Add `private bool terrainJobRunning;`** (gating `CanEdit` / terrain tool actions while an import/export runs) and a generation counter.
- [ ] **Step 2: Offload `ChooseHeightMap(path)`:** run `File.ReadAllBytes`, `OmsiGeoDem.Load` / `OmsiTiff.Decode` / `OmsiPng.DecodeGrey`, and normalization in `Task.Run`; on completion, assign `pendingGeoDem` / `pendingHeightMap` and call `terrainOptions.ShowImport(...)` on the main thread.
- [ ] **Step 3: Offload `LayHeightMap()`:** run `session.ImportGeoreferencedDem(...)` or `picture.Smooth(...)` + `session.ImportHeightMap(...)` in `Task.Run`; on completion, push undo step and call `RefreshGround(change.Tiles)` on the main thread.
- [ ] **Step 4: Offload `ExportHeightMap(path)`:** run `session.ExportHeightMap(...)`, `OmsiPng.EncodeGrey16`, and `File.WriteAllBytes` in `Task.Run`; on completion, show success/failure status.
- [ ] **Step 5: Run heightmap/DEM EditMode tests and commit** (`Offload heightmap and DEM import/export to background thread`).

---

### Task 1.4: Route `SaveProjectAs`, `ReloadMap`, Tile Add/Delete, & Rollback Through `OpenMapInBackground`

**Files:**
- Modify: `Assets/_Project/Scripts/UI/EditorShellMapOpening.cs:60-120`
- Modify: `Assets/_Project/Scripts/UI/EditorShellBootstrap.cs:2459-2510, 5540-5543, 7838, 7915, 8011, 8047`

**Why:** `LoadMap` and `ReloadMap` call `ReadMap` synchronously on the main thread, re-reading `global.cfg`, all 766 `.map` tiles, and chrono variants whenever the user runs Save Project As, adds/deletes a tile, or undoes/redoes a tile change.

**Steps:**
- [ ] **Step 1: Add `bool keepView = false` parameter** to `OpenMapInBackground(...)` and `FinishOpening(...)` in `EditorShellMapOpening.cs`, passing `keepView` to `ShowMap(task.Result, projectName, keepView)`.
- [ ] **Step 2: Update `SaveProjectAs` (`L2488`)** to call `OpenMapInBackground(..., keepView: true, opened: ...)`.
- [ ] **Step 3: Replace synchronous `ReloadMap()` callers** (`AddTile`, `DeleteTile`, `StepTileChange`, `ReloadAfterFailedRollBack`) with `ReloadMapInBackground(Action afterReload = null)` backed by `OpenMapInBackground(..., keepView: true, opened: afterReload)`. Keep `LoadMap` only for CLI/batch paths that require immediate synchronous return (or await completion in CLI coroutine).
- [ ] **Step 4: Verify CLI `-openMap` / `-openProject` and interactive Save As / Add Tile / Delete Tile / Undo Tile** preserve camera view and history stack cleanly.
- [ ] **Step 5: Commit** (`Route map reloads and Save Project As through background map reader`).

---

### Task 1.5: Offload Small Single-File Sync I/O Quick Wins

**Files:**
- Modify: `Assets/_Project/Scripts/UI/EditorShellPictures.cs:57-119` (`LoadOwnPicture`)
- Modify: `Assets/_Project/Scripts/UI/EditorShellTerrainX.cs:31-58` (`ExportTerrainX`)
- Modify: `Assets/_Project/Scripts/UI/EditorShellBootstrap.cs:8812-8838` (`CreateNewMap`)
- Modify: `Assets/_Project/Scripts/UI/EditorShellAerial.cs:1526` (`RemoveLegacySharpCopies`)

**Steps:**
- [ ] **Step 1:** Move `File.ReadAllBytes` + `DecodeOwnPicture` + `session.SaveOwnPictureFile` in `LoadOwnPicture` into `Task.Run` (matching the existing async tile-cutting flow at `L291`).
- [ ] **Step 2:** Move `OmsiTerrainXExport.Build` + `File.WriteAllBytes` in `ExportTerrainX` into `Task.Run`.
- [ ] **Step 3:** Move `OmsiNewMap.Create` in `CreateNewMap` into `Task.Run`, calling `OpenOwnMap` on completion.
- [ ] **Step 4:** Fire-and-forget `session.RemoveLegacySharpCopies()` on `Task.Run` (capturing the directory path string) instead of scanning/deleting files synchronously inside `ShowMap`.
- [ ] **Step 5: Run EditMode tests and commit** (`Offload own-picture load, terrain .x export, new map creation, and legacy cleanup`).

---

# Phase 2: Remove Blocking Waits & Offload Heavy Session / Tool Reads

> **Goal:** Eliminate `.Wait()` / `.GetAwaiter().GetResult()` stalls on background tasks and offload synchronous `TTData`, object-list, and road-builder batch rebuilds.

### Task 2.1: Eliminate Blocking Wait on `firstNewIdTask`

**Files:**
- Modify: `Assets/_Project/Scripts/OMSI/OmsiMapSessionSplines.cs:950-964, 1110-1130`
- Modify: `Assets/_Project/Scripts/UI/EditorShellMapOpening.cs:45` (`ReadMap`)
- Test: Existing spline ID allocation tests

**Why:** `ReadMap` already runs on a background thread (`EditorShellMapOpening.cs:69`) and calls `session.WarmUpIdBoundary(summary)`. However, `FirstNewId()` blocks the main thread via `task.GetAwaiter().GetResult()` if the user edits a spline before the nested task completes.

**Steps:**
- [ ] **Step 1:** Add `WaitForIdBoundary()` (or compute synchronously when already on a worker thread via `WarmUpIdBoundarySync(summary)`) and call it inside `ReadMap` (`EditorShellMapOpening.cs:45`), which is already off the main thread.
- [ ] **Step 2:** Ensure `FirstNewId()` hits the already-completed cached value on all interactive maps opened via `OpenMapInBackground`, eliminating main-thread `.GetResult()` stalls.
- [ ] **Step 3: Run spline/ID EditMode tests and commit** (`Compute ID boundary directly inside background ReadMap worker`).

---

### Task 2.2: Non-Blocking `OmsiReferenceIndex` Acquisition & Background Refresh

**Files:**
- Modify: `Assets/_Project/Scripts/OMSI/OmsiMapSession.cs:830-907`
- Modify: `Assets/_Project/Scripts/UI/EditorShellBootstrap.cs:3122, 5705, 5741, 6083-6095, 8164`
- Test: `Assets/_Project/Tests/Editor/OmsiReferenceIndexTests.cs` (extend)

**Why:** `GetReferenceIndex()` calls `warmup.Wait()` (`L879`) on the main thread if `referenceWarmupTask` is still running, and synchronously re-scans/re-parses files after workspace writes (`WriteCount` mismatch).

**Steps:**
- [ ] **Step 1:** Expose `bool TryGetReadyReferenceIndex(out OmsiReferenceIndex index)` and `Task<OmsiReferenceIndex> GetReferenceIndexAsync()` on `OmsiMapSession` (reusing the in-flight `referenceWarmupTask` if `WriteCount` matches, or starting a new background build without blocking).
- [ ] **Step 2:** Add a helper `WithReferenceIndex(Action<OmsiReferenceIndex> action)` in `EditorShellBootstrap` that runs `action` immediately if ready, or locks editing briefly with a status message and polls `GetReferenceIndexAsync()` before invoking `action`.
- [ ] **Step 3:** Wire `DeleteSelectedSpline`, `DeleteSelectedObjects`, and `CommitObjectEdits` (when transferring tiles / chrono) through `WithReferenceIndex(...)`.
- [ ] **Step 4:** Proactively trigger incremental background re-warming after workspace saves when idle so subsequent deletes are instant.
- [ ] **Step 5: Run reference index & session tests and commit** (`Make reference index warmup non-blocking on main thread`).

---

### Task 2.3: Offload Road Type Save Batch Junction/Row Rebuild & Full-Map Terrain Refit Fallback

**Files:**
- Modify: `Assets/_Project/Scripts/UI/EditorShellRoadBuilder.cs:620-792`
- Modify: `Assets/_Project/Scripts/UI/EditorShellBootstrap.cs:7141-7177` (`RefitTerrainAtJunctions`)

**Why:** Saving a road type used by many junctions synchronously scans `.sco` files, regenerates `.o3d`/`.sco`/`.bmp` meshes, writes files, rebuilds junctions, and re-lays attachment rows on the main thread. `RefitTerrainAtJunctions` falls back to full-map terrain refitting when `junctionTerrainPlaces == null`.

**Steps:**
- [ ] **Step 1:** In `EditorShellRoadBuilder.cs`, capture road type edit parameters and lock the road builder window + map editing while `Task.Run` executes `OmsiRoadTypeUsage.Of`, the `RemakeJunction` loop (`OmsiJunctionRebuild.Prepare`, `OmsiJunctionGenerator.Junction`, `OmsiGeneratedObjectStore.Write`, `session.RebuildJunction`), `TakeRows`/`LayRows`, and `KeepBusLanes`.
- [ ] **Step 2:** On completion on the main thread, push the combined undo step, call `RefreshSplineViews` / `RefreshAfterChange(changedTiles)`, and unlock the UI.
- [ ] **Step 3:** In `RefitTerrainAtJunctions`, when `junctionTerrainPlaces == null` (full-map fallback), run `session.RefitTerrainAtJunctions` in `Task.Run` and apply `groundRenderer?.RefreshTerrain(tiles)` + `objectRenderer?.RefreshTerrain(tiles, session.Source)` on completion.
- [ ] **Step 4: Run road builder & junction EditMode tests and commit** (`Offload road type batch junction rebuild and full-map junction terrain refit`).

---

### Task 2.4: Offload `OmsiTimetable.Read`, `ListStopObjects`, & `OmsiPlacedObjectIndex.Build`

**Files:**
- Modify: `Assets/_Project/Scripts/UI/EditorShellLine.cs:133-135`
- Modify: `Assets/_Project/Scripts/UI/EditorShellTimetable.cs:81-93`
- Modify: `Assets/_Project/Scripts/UI/EditorShellBusStop.cs:210-211`
- Modify: `Assets/_Project/Scripts/UI/EditorShellChronoLines.cs:33`
- Modify: `Assets/_Project/Scripts/UI/EditorShellObjectList.cs:98-176, 384-410`

**Why:** Opening Line/Timetable/BusStop/ChronoLines tools synchronously reads hundreds of `TTData` files and scans all 766 tiles for stop objects, even though `StartRoutesBuild` already reads `TTData` in `Task.Run`. Opening the Objects popup synchronously indexes 30k–60k objects on the main thread.

**Steps:**
- [ ] **Step 1:** Cache the last `OmsiTimetable` (keyed by `workspace.WriteCount` + `chronoDate`) or load `OmsiTimetable.Read` + `ListStopObjects` inside `Task.Run` with a loading state when opening Line, Timetable, BusStop, and ChronoLines UIs.
- [ ] **Step 2:** In `EditorShellObjectList.cs`, run `OmsiPlacedObjectIndex.Build` inside `Task.Run` (capturing a tile snapshot + `contentOrigins`), show a brief loading label in the popup, and populate the virtualized `ListView` on completion.
- [ ] **Step 3:** Debounce search-field filter changes (e.g. 120ms via `schedule.Execute`) before running `RebuildObjectRows`.
- [ ] **Step 4: Run timetable & object list EditMode tests and commit** (`Offload timetable reads and placed-object index building`).

---

# Phase 3: Object Preview Pipeline & Missing Worker Texture Decodes

> **Goal:** Eliminate asset-browser scroll stutters, synchronous GPU `ReadPixels` stalls, and main-thread PNG/JPG decoding in `ReadKinds` and spline textures.

### Task 3.1: Enable `ObjectTexturePreparation.TryDecode` in `ReadKinds` and `ReadSplineTexture`

**Files:**
- Modify: `Assets/_Project/Scripts/World/MapObjectRenderer.cs:557-568` (`ReadKinds` / `ReadTexture`)
- Modify: `Assets/_Project/Scripts/World/MapGroundRenderer.cs:1659-1682, 2332-2351` (`ReadSplineTexture`, `UploadSplineTexture`)
- Modify: `Assets/_Project/Scripts/World/ObjectTexturePreparation.cs` (add optional vertical flip flag if splines need bottom-up rows)
- Test: `Assets/_Project/Tests/Editor/ObjectTexturePreparationTests.cs` (extend)

**Why:** Currently only `MapObjectRendererLoading.KindStream` calls `ObjectTexturePreparation.TryDecode`. Incremental object loads, placement previews (`ReadKinds`), and spline PNG/JPG textures (`ReadSplineTexture`) all fall back to main-thread `Texture2D.LoadImage` + CPU downscale.

**Steps:**
- [ ] **Step 1:** Call `ObjectTexturePreparation.TryDecode(bytes, MaximumTextureSize)` inside `MapObjectRenderer.ReadTexture` (used by `ReadKinds`) so PNG/JPG textures populate `TextureData.Prepared` on the worker thread.
- [ ] **Step 2:** Call `ObjectTexturePreparation.TryDecode(bytes, MaximumTextureSize)` inside `MapGroundRenderer.ReadSplineTexture` (with appropriate row orientation for spline UVs) and upload via `SetPixelData` in `UploadSplineTexture`, keeping `LoadImage` only as a fallback for unsupported formats.
- [ ] **Step 3: Add EditMode unit test** verifying decoded dimensions, downscale cap (`<= 1024`), and row orientation.
- [ ] **Step 4: Run tests and commit** (`Decode PNG/JPG textures on worker threads for ReadKinds and splines`).

---

### Task 3.2: Offload Preview Disk Cache Lookup & Decode (`RequestPreview` / `LoadStoredPreview`)

**Files:**
- Modify: `Assets/_Project/Scripts/World/MapObjectRendererPreviews.cs:75-108, 379-417`

**Why:** Scrolling the object picker calls `RequestPreview` 30–60× in one frame, executing synchronous `File.Exists`, `File.GetLastWriteTimeUtc`, MD5 hashing, `File.ReadAllBytes`, and `Texture2D.LoadImage` on the main thread.

**Steps:**
- [ ] **Step 1:** Introduce a `ConcurrentQueue<string> cacheCheckRequests` and `ConcurrentQueue<PreviewCacheHit> cacheCheckResults` serviced by a single background worker `Task`.
- [ ] **Step 2:** On `RequestPreview(assetPath)`: if already in `previewImages` (RAM cache), return immediately; otherwise enqueue onto `cacheCheckRequests` (deduplicated) and return `null` immediately (zero disk I/O on main thread).
- [ ] **Step 3:** On the background worker: compute `PreviewFile` (`stat` + MD5), check `File.Exists`, read PNG bytes, and decode with `ObjectTexturePreparation.TryDecode` (or `StbImageSharp`). If cache hit, enqueue decoded RGBA pixels into `cacheCheckResults`; if cache miss, enqueue `assetPath` into the render queue.
- [ ] **Step 4:** In `UpdatePreviews()` (main thread, budgeted under `UploadBudgetMilliseconds`): drain `cacheCheckResults`, create `Texture2D`, call `SetPixelData` + `Apply(false, true)`, store in `previewImages`, and fire `PreviewReady`.
- [ ] **Step 5: Verify object picker scrolling smoothness and commit** (`Offload preview thumbnail cache lookup and PNG decode to worker`).

---

### Task 3.3: Replace `ReadPixels` with `AsyncGPUReadback` & Offload `StorePreview` PNG Encode/Write

**Files:**
- Modify: `Assets/_Project/Scripts/World/MapObjectRendererPreviews.cs:114-249, 287-357, 419-426`

**Why:** `DrawPreview` calls `Texture2D.ReadPixels` (blocking CPU until GPU finishes rendering), and `StorePreview` calls `EncodeToPNG()` + `File.WriteAllBytes` synchronously on the main thread up to twice per frame.

**Steps:**
- [ ] **Step 1:** Maintain a small ring of reusable `RenderTexture` targets (e.g. 2–4) so `AsyncGPUReadback.Request(rt, 0, TextureFormat.RGBA32, callback)` can run without overwriting in-flight targets.
- [ ] **Step 2:** When `AsyncGPUReadback` completes (on main thread with `NativeArray<byte>`):
  - Copy raw RGBA bytes into a `byte[]` (fast memcpy, ~64 KB for 128×128).
  - Create the display `Texture2D` via `SetPixelData` + `Apply(false, true)` and fire `PreviewReady`.
  - Enqueue `(assetPath, width, height, rawRgbaBytes)` into a `ConcurrentQueue` for a background writer `Task`.
- [ ] **Step 3:** On the background writer `Task`: encode PNG using pure C# (`OmsiPng` or `ImageConversion.EncodeArrayToPNG` — note: verify whether `OmsiPng` supports RGBA8; if not, add a ~40-line RGBA8 PNG encoder to `OmsiPng.cs` in `Editor.OMSI` using `System.IO.Compression.DeflateStream`) and write to disk via `File.WriteAllBytes`.
- [ ] **Step 4:** Add EditMode test for RGBA8 PNG encode/decode roundtrip if adding to `OmsiPng.cs`.
- [ ] **Step 5: Verify preview generation in player + commit** (`Use AsyncGPUReadback and background PNG writer for object previews`).

---

# Phase 4: World Renderers — Offload CPU Prep & Time-Slice Unity Uploads

> **Goal:** Make `MapGroundRenderer`, `MapObjectRenderer`, `MapObjectRendererPlacements`, `MapObjectRendererLoading`, and `MapGroundRendererContours` strictly frame-budgeted on the main thread, with all pure-C# computation on worker threads.

### Task 4.1: Offload `MapObjectRendererPlacements` Matrix & Row Relayout

**Files:**
- Modify: `Assets/_Project/Scripts/World/MapObjectRendererPlacements.cs:189-319, 356-520, 611-634`

**Why:** `LayRows()`, `DescribeRows()`, `DescribeTile()`, `BuildTile()`, and `BuildRows()` run unbudgeted on the main thread whenever `stream == null` or `checkRecords == true`, stalling for hundreds of milliseconds on 766-tile maps.

**Steps:**
- [ ] **Step 1:** Audit `BuildTile`, `BuildRows`, and `LayRows` to confirm they only read immutable snapshots (`OmsiTerrain`, `OmsiObjectModel`, snapshotted tile records) and compute `Vector3`/`Quaternion`/`Matrix4x4`/`Bounds`. Extract a self-contained `PlacementBuildInput` snapshot struct.
- [ ] **Step 2:** Run `LayRows` + `DescribeTile` diffing + `Parallel.For` over dirty tiles (`BuildTile`) inside a background `Task.Run` with generation tracking (cancelling/discarding stale jobs if a newer `RefreshPlacements` arrives).
- [ ] **Step 3:** On the main thread in `UpdatePlacements()`, when the task finishes, swap the completed `TilePlacements` / row segments, update `instanceOf`, and run `Assemble()` (or time-slice `Assemble()` if `kinds.Count` is large).
- [ ] **Step 4: Run placement/attachment EditMode tests + benchmark on Berlin-Spandau and commit** (`Offload object placement and spline row layout to worker threads`).

---

### Task 4.2: Unify & Offload `RefreshTerrain` + Worker Terrain Mesh Prep

**Files:**
- Modify: `Assets/_Project/Scripts/World/MapGroundRenderer.cs:829-875, 1813-1838, 2372-2412`
- Modify: `Assets/_Project/Scripts/World/MapObjectRenderer.cs:329-348`
- Modify: `Assets/_Project/Scripts/UI/EditorShellBootstrap.cs` (where both `groundRenderer.RefreshTerrain` and `objectRenderer.RefreshTerrain` are called)

**Why:** Both renderers independently call `source.ReadAllBytes` + `OmsiTerrain.Parse` on the main thread, and `MapGroundRenderer` builds 61×61 terrain meshes (3,721 verts, 21,600 indices) synchronously on the main thread.

**Steps:**
- [ ] **Step 1:** Extract a single `private static readonly int[] TerrainTriangles61 = BuildTerrainTriangles(61);` shared by all terrain and imagery meshes (eliminating 21,600-int allocations per tile).
- [ ] **Step 2:** Extract pure-C# `BuildTerrainGeometry(OmsiTerrain terrain, float tileSize)` returning `(Vector3[] vertices, Vector3[] normals, Vector2[] uvs)` and call it on worker threads both in `MapGroundRenderer.Read()` (map open) and in a new async `RefreshTerrain` worker.
- [ ] **Step 3:** Also pre-warm `terrain.TryGetRange(out _, out _)` on the worker thread right after `OmsiTerrain.Parse` (eliminates the 2.85M-float first-call scan in `MapGroundRendererContours.cs:64-70`).
- [ ] **Step 4:** Have `MapGroundRenderer` expose or pass the newly parsed `Dictionary<long, OmsiTerrain>` to `MapObjectRenderer.ApplyParsedTerrain(...)` so `.terrain` files are never read twice from disk.
- [ ] **Step 5: Run terrain tests + verify terrain brush/ramp responsiveness and commit** (`Offload terrain parsing and mesh generation and share parsed terrain between renderers`).

---

### Task 4.3: Move `RefreshTerrainHoles` Disk I/O Off Main Thread & Remove Blocking `FlushPendingUpdates`

**Files:**
- Modify: `Assets/_Project/Scripts/World/MapGroundRenderer.cs:392-569, 585-619, 663-705, 940-1069`

**Why:** `RefreshTerrainHoles` calls `ObjectHole()` and `Profiles.Get()` (disk I/O on cache miss) and builds `TileHoleSignature` strings on the main thread before spawning `Task.Run`. `RefreshSplines` runs `OmsiSplineSurface.Build` synchronously with no cap when profiles are cached. `FlushPendingUpdates` blocks via `.GetAwaiter().GetResult()`.

**Steps:**
- [ ] **Step 1:** In `RefreshTerrainHoles`, take a minimal main-thread snapshot of tile object/spline paths & transforms, then move `ObjectHole()`, `Profiles.Get()`, `IndexTileHoleSources`, `TileHoleSignature` diffing, and `BuildForTiles` entirely inside `holeRefreshTask`.
- [ ] **Step 2:** In `RefreshSplines`, only use the synchronous fast path when `targetTiles.Count <= 2` and total splines `<= 64`; otherwise always dispatch to `splineRefreshTask`.
- [ ] **Step 3:** Queue completed hole and spline tile results into `pendingHoleApplies` / `pendingSplineApplies` and drain them in `Update()` under `UploadBudgetMilliseconds` (8ms).
- [ ] **Step 4:** Restrict `FlushPendingUpdates()` strictly to headless `-screenshot` / batch mode (where blocking is required before frame capture), never interactive edits.
- [ ] **Step 5: Verify hole cutting, spline edits, and `RefreshProfiles` and commit** (`Move terrain hole indexing off main thread and budget hole/spline applies`).

---

### Task 4.4: Move Image Byte Prep & Vertex Packing to Workers

**Files:**
- Modify: `Assets/_Project/Scripts/World/MapGroundRenderer.cs:1435-1459, 1507-1523, 2430-2502`
- Modify: `Assets/_Project/Scripts/World/MapObjectRenderer.cs:867-921, 1254-1302`
- Modify: `Assets/_Project/Scripts/World/MapObjectRendererLoading.cs`

**Why:** Pure C# pixel loops (alpha opacity checks, RGBA→RGB24 conversion, vertical row-flipping in `Upload`, `UploadMask`, `UploadImage`) and `Vector3[]`/`Vector2[]`/bounds packing in `BuildKind` still run on the main thread.

**Steps:**
- [ ] **Step 1:** Flip ground mask rows inside `DecodeMasks` worker (`MapGroundRenderer.cs:1446`) so `UploadMask` only calls `SetPixelData` + `Apply`.
- [ ] **Step 2:** Move ground layer texture opacity scan, RGBA→RGB24 conversion, and row-flipping into `MapGroundRenderer.Read()`.
- [ ] **Step 3:** Move `UploadImage`'s alpha scan & channel conversion into `ReadTextureFile()` on the object loader workers.
- [ ] **Step 4:** Pack `Vector3[]` positions/normals, `Vector2[]` UVs, and compute `Bounds` inside `ReadKind()` on the worker thread so `BuildKind()` only assigns arrays and `mesh.bounds` (skipping `mesh.RecalculateBounds()`).
- [ ] **Step 5: Run visual screenshot checks on Grundorf & Berlin-Spandau (verifying no flipped textures or broken alpha) and commit** (`Move image byte preparation and mesh vertex packing to worker threads`).

---

### Task 4.5: Time-Slice Remaining Main-Thread Unity Object Loops & Fix O(N²) Eviction

**Files:**
- Modify: `Assets/_Project/Scripts/World/MapObjectRendererLoading.cs:371-419` (`RenewMaterialsInMapOrder`)
- Modify: `Assets/_Project/Scripts/World/MapObjectRenderer.cs:1177-1251` (`EvictUnusedKinds`, `UnloadKind`, `owned`)
- Modify: `Assets/_Project/Scripts/World/MapGroundRenderer.cs:1710-1734, 1742-1767, 1918-2001, 1365-1411`
- Modify: `Assets/_Project/Scripts/World/MapGroundRendererContours.cs:73-139`

**Steps:**
- [ ] **Step 1 (`MapObjectRenderer.cs`):** Change `List<UnityEngine.Object> owned` to `HashSet<UnityEngine.Object>` (fixes O(N²) `owned.Remove` in `UnloadKind`) and time-slice `EvictUnusedKinds` to evict within `UploadBudgetMilliseconds` per frame.
- [ ] **Step 2 (`MapObjectRendererLoading.cs`):** Time-slice `RenewMaterialsInMapOrder` across frames using an index cursor under `UploadBudgetMilliseconds` (cloning/destroying a batch of kinds per frame instead of all kinds in one frame).
- [ ] **Step 3 (`MapGroundRenderer.cs`):**
  - Time-slice `BeginBuild` ground layer texture uploads across frames under `UploadBudgetMilliseconds`.
  - Compute `RefreshWater` `Color32[3721]` shore-fade buffers off-thread (or time-slice per-tile water creation).
  - Cache `MasksWanted()` boolean inside the 0.2s `UpdateMasks` tick instead of re-sorting all tiles on every `IsLoading` getter call.
  - Move `RefreshMasks`'s `maskSource.FileExists(path)` probing into the mask worker task.
- [ ] **Step 4 (`MapGroundRendererContours.cs`):** Time-slice `BuildContourSurfaces` across frames under `UploadBudgetMilliseconds` (instead of creating 766 `GameObject`s in 1 frame on first toggle).
- [ ] **Step 5: Run benchmark & screenshot check and commit** (`Time-slice world renderer uploads, material reorder, contours, and fix O(N^2) eviction`).

---

# Phase 5: 2D/3D Canvas, Picking & Spatial Indexing

> **Goal:** Eliminate first-3D-click freezes, O(T²) pointer-move stalls, O(K×S) spline refresh shifts, and full-map unindexed per-frame scans in `MapCanvas*` and `EditorShellPaths`.

### Task 5.1: Cache `FreeTilePlaces` & Fix `SetTrafficHighlight` O(P×S) Lookup

**Files:**
- Modify: `Assets/_Project/Scripts/UI/MapCanvasTiles.cs:28-102, 141-170`
- Modify: `Assets/_Project/Scripts/UI/MapCanvasTraffic.cs:121-132`
- Test: `Assets/_Project/Tests/Editor/MapCanvasTilesTests.cs` (new or extend)

**Why:** `FreeTilePlaces()` + `NearestTilePoint()` runs O(T²) with heap allocations on *every mouse move* and *every 3D redraw*. `SetTrafficHighlight` runs `splines.Find(...)` instead of the existing `splineByRecord` dictionary.

**Steps:**
- [ ] **Step 1:** Precompute `cachedFreeTilePlaces` (storing `(Vector2Int Place, Vector2Int NearestTile)`) once in `SetMap` and invalidate only when tiles are added/removed. Zero allocations per mouse move / redraw; O(1) neighbor lookup.
- [ ] **Step 2:** Replace `splines.Find(...)` in `MapCanvasTraffic.SetTrafficHighlight` (`L121-132`) with `splineByRecord.TryGetValue(...)`.
- [ ] **Step 3: Run tests and commit** (`Cache free tile places and use O(1) spline lookup for traffic highlights`).

---

### Task 5.2: Tile-Bucketed Spline Polylines & Off-Thread `BuildCaches` / `OmsiSplineRibbon`

**Files:**
- Modify: `Assets/_Project/Scripts/UI/MapCanvasElement.cs:1306-1361, 1646-1700, 1985-2011, 2191-2306, 2481-2508, 2628-2678, 3373-3468, 4706-4762`
- Modify: `Assets/_Project/Scripts/UI/MapCanvasTraffic.cs:77-118, 167-222`
- Test: `Assets/_Project/Tests/Editor/SplineSpatialIndexTests.cs`

**Why:** `BuildCaches()` tessellates all 71k+ splines synchronously on `SetMap`; `SplineRibbons()` builds 71k+ ribbons synchronously on the first 3D click (plus potential `.sli` disk I/O); `RefreshSplines` does O(K×S) `RemoveAt`; every 2D redraw scans all 71k+ splines 3–4×.

**Steps:**
- [ ] **Step 1:** Change canvas spline storage from a flat `List<SplinePath>` to tile-bucketed `Dictionary<(int X, int Y), List<SplinePath>>` (plus a per-tile `List<SplinePath>` of splines with `Rules.Count > 0` for `DrawTrafficLabels`).
- [ ] **Step 2:** Compute `SplinePath` polylines & bounds on a background `Task.Run` when `SetMap` runs (showing tiles immediately and repainting once polylines land, just like outlines/routes).
- [ ] **Step 3:** Update `RefreshSplines(changedTiles)` to rebuild only `splinesByTile[tileKey]` — O(splines_in_changed_tiles) instead of O(K×S) `RemoveAt`.
- [ ] **Step 4:** Build tile-bucketed `OmsiSplineRibbon` caches on a background `Task.Run` (or lazily per tile intersected by the 3D ray using `RoadProfiles()`), so `TryPickSpline3D` only visits ray-intersected tiles and never freezes on first 3D click.
- [ ] **Step 5:** Update `DrawSplines`, `DrawLineSplines`, `DrawRoad`, `TryPickSpline`, `TrySplineAtWorld`, and `SplinesInBox`/`SplinesInBox3D` to iterate only visible/intersected tile buckets.
- [ ] **Step 6: Run spline picking/canvas tests + verify 2D/3D rendering and commit** (`Tile-bucket canvas splines and build polylines and 3D ribbons off-thread`).

---

### Task 5.3: Offload AI Path Conversion, Simplification, & `PathsSection` Aggregations

**Files:**
- Modify: `Assets/_Project/Scripts/UI/EditorShellPaths.cs:99-273, 315-321, 501-505, 635`
- Modify: `Assets/_Project/Scripts/UI/MapCanvasPaths.cs:121-157, 421-672, 788-825`

**Why:** `SetPaths` converts 100k–300k paths on the main thread; `Simplify` runs Douglas-Peucker inside `OnGenerateVisualContent`; `PathsSection` scans 100k–300k paths 6–7× per popup render and calls `profiles.Get` synchronously; `ApplyPathRules` calls `RefreshAfterChange(null)`.

**Steps:**
- [ ] **Step 1:** Share `RoadProfiles()` inside `EditorShellPaths.BuildPaths` instead of creating a throwaway `new OmsiSplineProfileCatalog`.
- [ ] **Step 2:** Inside the existing `BuildPaths` `Task.Run` worker, build:
  - Tile-bucketed `PathLine` structs (`Dictionary<(int X, int Y), List<PathLine>>`), including precomputed Douglas-Peucker `Simplified` indices for fixed-height spline paths.
  - Precomputed per-kind counts, open-ends list, and element lookup dictionary `Dictionary<(int tileX, int tileY, int elementId, bool onSpline), List<OmsiMapPath>>`.
- [ ] **Step 3:** Update `MapCanvasPaths.StrokePaths` to iterate only visible tile buckets, reuse pooled scratch lists, and remove per-arrow `new float[]` allocations in `AddPathArrows`.
- [ ] **Step 4:** Update `PathsSection`, `AddPathDetails`, and `AddPathRuleEditor` to read the precomputed counts/dictionaries (zero full-list `FindAll` scans).
- [ ] **Step 5:** Pass explicit changed tiles to `RefreshAfterChange(changedTiles)` in `ApplyPathRules` (`L635`).
- [ ] **Step 6: Verify 2D/3D path overlay & path rules popup and commit** (`Build tile-bucketed AI path geometry and lookup indices on paths worker`).

---

### Task 5.4: Incremental `ObjectsByTile` / Outlines, Off-Thread `StartPlacement`, & Tile-Indexed Picking

**Files:**
- Modify: `Assets/_Project/Scripts/UI/MapCanvasElement.cs:1452-1548, 1947, 3333-3363, 3508-3569, 4177-4207, 4765-4955`
- Modify: `Assets/_Project/Scripts/UI/EditorShellBootstrap.cs:8370-8387` (`StartPlacement`)
- Modify: `Assets/_Project/Scripts/World/MapObjectRenderer.cs:1308-1345, 1498-1564` (`TryFindAttachPoint`, `TryPick`)

**Why:** Every `Refresh()` rebuilds `ObjectsByTile()` for all 43k objects; `StartPlacement` synchronously reads `.sco`/`.o3d` and rebuilds all footprints; `Markers`, `TryPick`, `TileAt`, and `TryFindAttachPoint` linearly scan all tiles/objects.

**Steps:**
- [ ] **Step 1:** Index `TileObjects` in `Dictionary<(int X, int Y), TileObjects>` for O(1) `TileAt` and visible-tile iteration; add incremental `RefreshObjects(IEnumerable<OmsiTileSummary> changedTiles)` and `AddOutline(string key, Footprint footprint)`.
- [ ] **Step 2:** Precompute `Footprint` structs (including cached `Vector2[][] HullContours` to fix `L1947` per-object array alloc) inside `StartOutlineBuild`'s worker thread.
- [ ] **Step 3:** Move `StartPlacement`'s `.sco` + `OmsiObjectOutlineCatalog.Get` read onto `Task.Run` (or shared catalog) and call `AddOutline` instead of full `SetOutlines`.
- [ ] **Step 4:** Maintain a per-tile list of model-less objects (updated in `UpdateModelFlags`) and cull tiles by `MarkerReach` (400m) in `Markers(camera)`.
- [ ] **Step 5:** Add tile-AABB ray pruning to `MapObjectRenderer.TryPick` and precomputed occupied-point `HashSet` + cached `AttachMatrix` to `TryFindAttachPoint`.
- [ ] **Step 6:** Cache `DrawTileBorder3D` points per `(selectedTile, GroundVersion)`.
- [ ] **Step 7: Run picking/canvas tests + benchmark and commit** (`Add incremental tile-indexed object/outline caches and spatial ray pruning`).

---

# Phase 6: Profiler Coverage, Benchmarks & Documentation

### Task 6.1: Add Missing Profiler Scopes & Run Before/After Benchmarks

**Files:**
- Modify: `Assets/_Project/Scripts/Core/PerformanceProfiler.cs`
- Modify: `Assets/_Project/Scripts/UI/MapCanvasElement.cs`, `MapCanvasTiles.cs`, `Assets/_Project/Scripts/World/MapGroundRenderer.cs`, `MapObjectRendererPreviews.cs`

**Steps:**
- [ ] **Step 1:** Add `ProfilerScopeId` entries for `CanvasOutlines`, `CanvasObjects`, `CanvasTileAdders`, `CanvasObjectsByTile`, `CanvasSplineRibbons`, `TerrainRefresh`, and `PreviewCacheRead`.
- [ ] **Step 2:** Run full EditMode test suite (`-runTests -testPlatform EditMode`).
- [ ] **Step 3:** Run `EditorShellBenchmark` on Grundorf and Berlin-Spandau / KTKW and record main-thread p95/max frame times and event durations (OpenMap, Export, DEM import, Signal Wizard, first 3D click, 2D/3D pan, asset browser scroll).
- [ ] **Step 4:** Run visual screenshot checks (`-screenshot ... -language en-US -quit`) on Grundorf (`0 -1 150 150 0.25`) and Berlin-Spandau (`2402 11279 200 200 0.4`) in both 2D and 3D.

---

### Task 6.2: Update Documentation

**Files:**
- Modify: `Documentation/Architecture.md` (threading model, worker boundaries, frame budgets)
- Modify: `Documentation/Roadmap.md`
- Modify: `README.md` (if user-visible responsiveness milestones warrant mention)
- Modify: `Documentation/Decisions.md` (new ADR documenting the background worker & frame-budgeting architecture)

**Steps:**
- [ ] **Step 1:** Document the unified background-job and frame-budgeting rules in `Documentation/Architecture.md` and `Documentation/Decisions.md`.
- [ ] **Step 2:** Update `Documentation/Roadmap.md` and `Documentation/DevelopmentSetup.md` validation status.
- [ ] **Step 3:** Commit documentation updates.
