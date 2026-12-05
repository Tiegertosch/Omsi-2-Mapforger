# Spline Performance & Picker Pagination Design

**Date:** 2026-12-04  
**Worktree / Branch:** `optimize_spline_performance_pagination`  
**Scope:** Combined two-phase design covering (1) eliminating multi-second freezes when placing, removing, undoing/redoing, or loading splines, and (2) adding true pagination with page selection, a collapsible side folder selector, and a persistent Recent tab to both the Objects and Splines pickers.

---

## Global Constraints

- **Unity / Platform:** Unity `6000.6.6f1`, URP `17.6.0`, UI Toolkit (UXML/USS), Scripting Backend Mono.
- **Assembly dependency direction:** `Editor.UI` → `Editor.OMSI` → `Editor.Core`; `Editor.OMSI` and `Editor.Core` MUST have zero Unity dependencies so logic tests run outside Unity.
- **Code style:** C# 4 spaces, LF, Allman braces, block-scoped namespaces (`OmsiMapEditor.Core`, `.OMSI`, `.World`, `.UI`), `PascalCase` for types/members, `camelCase` for locals/parameters, English code/comments/UI strings. Every new Unity asset (`.cs`, etc.) requires a `.meta` file.
- **Lossless map editing:** Never modify the original OMSI map folder; workspace edits go exclusively through `OmsiMapWorkspace.Save` / `Revert` / `Delete`; byte-identical round-trip preserved for untouched records.
- **UI & Localization test invariants:**
  - `UnusedStyleClassTests`: **0** unused CSS classes in `Assets/_Project/UI/Resources/EditorShell.uss`. Any removed class (e.g. `.picker-more`, `.panel-folder-bar`) must be removed from USS if unused elsewhere.
  - `LocalizationKeyUsageTests`: Every key referenced in code must exist in `locales/en-US/*.json` with matching placeholders, and **0** unused keys may remain in `locales/en-US` (removed keys and their `@notes` must be deleted across all 8 locale folders: `cs-CZ`, `de-DE`, `en-US`, `es-ES`, `fr-FR`, `it-IT`, `pl-PL`, `pt-PT`).
  - `UiLayoutRulesTests` & `UiTokenContrastTests`: `.picker-panel` must keep `flex-shrink: 1000` (`> picker-options * 100`) and `min-width < 700px`; all colors must come from `--mf-color-*` tokens.
- **Git:** Do not commit or push automatically unless requested by the user.

---

## Phase 1: Eliminating Spline Place, Remove, Undo/Redo, and Load Freezes

### 1.1 Problem Summary (Verified Root Causes)

On large maps (e.g. Berlin-Spandau: 369 tiles, 29,450 objects, 2,486 splines, 9,747 row objects), spline operations stall the main thread for 0.5–5+ seconds due to:

1. **Full-map synchronous terrain hole rasterization** (`MapGroundRenderer.RefreshTerrainHoles`, `OmsiTerrainHoles.Build`): Because *Fit terrain* (`AlignsTerrain`) defaults to `true`, every spline place/delete/undo changes `HoleSignature` and synchronously re-rasterizes every hole object & spline on the entire map into 1024×1024 masks, runs 2-pass `Shrink()` per tile, and destroys/re-uploads every tile's `Texture2D`.
2. **Quadratic junction port checks & synchronous `.sco` reads** (`OmsiJunctions.Check`, `OmsiJunctions.AllPorts`, `EditorShellBootstrap.UpdateRoadPorts`): Opening Road tool parses every `.sco` synchronously on the main thread and drops `roadPorts` on tool close; every spline edit runs $O(P \times 2S + P^2)$ distance checks (~7M+ ops on Spandau).
3. **Uncached disk re-reads on `MapGroundRenderer.RefreshSplines`**: `refreshProfiles` and `refreshTextures` are not seeded from initial load, and `AddSplines()` reads & decodes every spline texture on the edited tile from disk on the main thread even when `splineMaterials` already holds the GPU `Material`.
4. **Workspace missing-file directory enumeration** (`OmsiMapWorkspace.EditedFile`): Unedited tiles miss `File.Exists` in `WorkspacePath` and fall through `OmsiRelativePath.ResolveExistingFile` to `Directory.EnumerateFiles(WorkspacePath)` twice per tile during `OmsiReferenceIndex.Build` and mask checks.
5. **Per-spline synchronous `OmsiReferenceIndex.Build` & full-map `Chains`/`KeepChains`/`ReshapeTerrain`** (`OmsiMapSessionSplines`): Multi-spline deletion rebuilds the reference index $K$ times; `Chains`+`KeepChains` traverse the entire map twice per edit; `ReshapeTerrain` runs unconditionally even when `alignTerrain == false` and scans all map splines + 3×3 `PortAt` object checks.
6. **Redundant full-map `.map` & `.sli` parsing**: `OmsiIdAllocator.ForMap` re-parses all 369 `.map` files synchronously on first placement (`WarmUpIdBoundary` also re-reads them right after `OmsiMapReader.Read`), and 8+ subsystems each maintain isolated `OmsiSplineProfileCatalog` instances (including 3D spline picking after `MapCanvasElement.RefreshSplines` clears `splineRibbons`).
7. **Grouped undo/redo & multi-step placement multipliers** (`EditorShellBootstrap.StepHistory`/`ApplyStep`, `BuildRoadClick`, `BuildCorner`, `BuildParallels`, `InsertGeneratedJunction`): `RefreshSplineViews` is called inside loops per step (2–20× per action) and followed by `RefreshAfterChange`.
8. **Full-map 2D polyline & row placement rebuilds**: `MapCanvasElement.RefreshSplines()` rebuilds all map splines & clears all 3D ribbons; `MapObjectRendererPlacements` invalidates `rowRecords` and re-lays all map attachment rows on any spline change.
9. **Main-thread spline thumbnail I/O** (`RoadToolPanel.RequestPreview` / `TakePreviews`): Synchronous `File.Exists`, `GetLastWriteTimeUtc`, `MD5`, `File.ReadAllBytes`, `LoadImage`, `EncodeToPNG`, and `File.WriteAllBytes` run directly on the main thread with no per-frame upload budget.

---

### 1.2 Phase 1 Architecture & Components

#### A. `OmsiMapWorkspace` Edited-File Index (`Assets/_Project/Scripts/OMSI/OmsiMapWorkspace.cs`)
- Maintain a thread-safe `HashSet<string>` (`OrdinalIgnoreCase`) of existing relative paths under `WorkspacePath` (populated lazily once via a single directory scan if `WorkspacePath` exists, updated atomically on `Save`, `RevertCopy`, `Delete`).
- `EditedFile(string relativePath)` normalizes the path and checks the set in O(1); if absent, returns `null` immediately with zero filesystem calls. If present, resolves the exact path under `WorkspacePath` directly.
- Preserves exact behavior for external edits on `Stamp()` (which still reads `FileInfo` for the resolved file once).

#### B. Seeded `OmsiIdAllocator` & Single-Pass `FirstNewId` (`OmsiIdAllocator.cs`, `OmsiMapSession.cs`, `OmsiMapSessionSplines.cs`, `EditorShellMapOpening.cs`)
- Add `OmsiIdAllocator.FromSummary(OmsiMapSummary summary, IOmsiFileSource source)` which collects IDs already present in `summary.Tiles` (objects, attached objects, splines, spline attachments) and only parses Chrono `tile_*.map` files from disk — eliminating the synchronous 369-tile `.map` re-read on first placement.
- Reuse `summary.NextIdCode` and `summary.HighestBaseTileId` (plus Chrono tiles only when needed) for `FirstNewId()` on original-map open so `WarmUpIdBoundary()` does not re-read all 369 base tiles immediately after `OmsiMapReader.Read()`.

#### C. Thread-Safe Shared `OmsiSplineProfileCatalog` & Allocation-Free Surface Extrusion (`OmsiSplineProfile.cs`)
- Make `OmsiSplineProfileCatalog` thread-safe using a `lock` around dictionary reads/writes (double-checked locking or lock-protected `Dictionary<string, OmsiSplineProfile>` + `Problems`), and add `Invalidate(string assetPath)` / `Clear()` for Road Builder profile edits.
- Pass a single shared `OmsiSplineProfileCatalog` per installation root into `MapGroundRenderer`, `OmsiMapSession` (`SetSharedProfiles`), `EditorShellBootstrap.RoadProfiles()`, `RoadToolPanel`, `OmsiTimetableRoutes`, and `EditorShellPaths`.
- In `OmsiSplineSurface.AddRibbon` and `AddPatchworkRibbon`, replace `foreach (var point in new[] { left, right })` with two direct `AddVertex(...)` calls and replace `mesh.Triangles.AddRange(new[] { ... })` with 6 `mesh.Triangles.Add(...)` calls to eliminate per-step array allocations.

#### D. Background Reference Index Warmup & Batch Reuse (`OmsiReferenceIndex.cs`, `OmsiMapSession.cs`, `OmsiMapSessionSplines.cs`, `OmsiMapSessionJunctions.cs`, `EditorShellBootstrap.cs`)
- Add `OmsiMapSession.WarmUpReferenceIndex()` which builds/populates `referenceCache` on a background worker after initial map/ground load finishes (with cancellation/generation guard on map close), storing the latest built `OmsiReferenceIndex` + workspace change counter.
- Add `OmsiMapSession.GetReferenceIndex()` which returns the cached index if the workspace write counter has not advanced, or rebuilds using `referenceCache` (now fast thanks to the `OmsiMapWorkspace` O(1) index).
- In `DeleteSelectedSpline` (`EditorShellBootstrap.cs`) and `OmsiMapSessionJunctions.CutOut`, obtain/update one reference index for the batch (or reuse the cached index after patching only touched tile files) instead of rebuilding the full map index $K$ times.

#### E. Local Incremental `KeepChains` & Conditional Scoped `ReshapeTerrain` (`OmsiMapSessionSplines.cs`, `OmsiSplineAttachmentLayout.cs`)
- **Incremental `KeepChains`**: Add a targeted overload `KeepChainsForTiles(summary, change, seedSplineIds, beforeOffsets)` that only walks chains reachable from the added, deleted, or modified splines (and their immediate `PreviousId`/`NextId` neighbours before & after the edit), avoiding two full-map traversals on every edit. Fall back to full-map only for `StoreChainOffsets`.
- **Conditional & scoped `ReshapeTerrain`**:
  - Record `bool AffectsTerrain` on `OmsiSplineChange` (set true on `CreateRoad` only when `alignTerrain == true`; on `DeleteSpline` only when `shaped == true`; on `UpdateSplines`/`SplitSpline`/`SetTerrainAlignment` only when at least one affected spline aligns terrain before or after).
  - Skip `ReshapeTerrain` completely in `CreateRoad`, `Undo`, and `Redo` whenever `!change.AffectsTerrain`.
  - When `ReshapeTerrainAround` does run: compute the world bounding box of `targets` expanded by `reach` **first**, and skip all tiles/splines outside a 2-tile margin of `targets` instead of iterating all 369 tiles and calling `PortAt` for every built-here spline in the map.

#### F. Spatial-Indexed Junction Ports & Non-Blocking Road Tool Entry (`OmsiJunctions.cs`, `EditorShellBootstrap.cs`)
- Add a lightweight tile-bucket index (`Dictionary<long, List<...>>` keyed by `(tileX, tileY)`) inside `OmsiJunctionCatalog.Check()` for both spline endpoints and partner ports, restricting checks to the 3×3 tiles around each port (reduces $O(P \times 2S + P^2)$ to $O(P + S)$).
- Add `OmsiJunctionCatalog.CheckForTiles(summary, allPorts, existingChecks, changedTiles)` to incrementally re-evaluate only ports within 1 tile of `changedTiles` and merge them into `roadPortChecks`.
- Retain `roadPorts` and `roadPortChecks` across `EndRoadTool()` / `BeginRoadTool()` for the same map (only clearing on map close/reload, and invalidating/updating touched tiles when objects or splines change).
- Warm up `roadPorts` on a background worker after map load completes (or asynchronously on first Road tool open if not yet ready), applying results to `RefreshJunctionMarkers()` on completion without blocking the main thread.

#### G. Incremental Per-Tile Terrain Holes & Async Swap (`OmsiTerrainHoles.cs`, `MapGroundRenderer.cs`)
- Refactor `OmsiTerrainHoleCatalog` to add `BuildForTiles(IEnumerable<OmsiHolePlacement> placements, IEnumerable<KeyValuePair<long, OmsiSplineRecord>> splines, OmsiSplineProfileCatalog profiles, ISet<long> targetTiles, double tileSize)` which only allocates/rasterizes/shrinks masks for `targetTiles` (filtering input placements/splines to the 3×3 neighborhood of `targetTiles`).
- In `MapGroundRenderer`:
  - Replace single global `holes.Signature` with per-tile hole signatures (`Dictionary<long, string>`).
  - When `RefreshTerrainHoles(summary, IEnumerable<OmsiTileSummary> changedTiles = null)` is called:
    - If `changedTiles` is provided, inspect only `changedTiles` and their 1-tile neighbors (the maximum reach of a spline/object crossing a tile edge) to find tiles whose hole signature changed.
    - If zero tile signatures changed, return in <0.5 ms!
    - For tiles whose signature changed, dispatch a background `Task.Run` (with monotonic `holeRefreshGeneration` so rapid edits supersede older jobs) running `BuildForTiles` for **only those dirty tiles**.
    - In `MapGroundRenderer.Update()`, when the background task finishes and matches `holeRefreshGeneration`, call `ApplyHoles` only for the returned dirty tiles.
  - Expose `MapGroundRenderer.FlushPendingUpdates()` (waits for active spline/hole background tasks and applies them immediately) for CLI `-screenshot`, `-benchmark`, and EditMode tests.

#### H. Cached & Async-Fallback `MapGroundRenderer.RefreshSplines` + Upload Budgeting (`MapGroundRenderer.cs`)
- Seed `MapGroundRenderer` with the shared `OmsiSplineProfileCatalog` (reusing `holes.Profiles` if none injected).
- In `AddSplines(...)`, accept an optional `HashSet<string> existingMaterialKeys` (`splineMaterials.Keys`): when a texture key already has a compiled Unity `Material` in `splineMaterials`, **skip `ReadSplineTexture()` completely** (no disk read, no image decode).
- When `RefreshSplines(tiles)` encounters only already-cached profiles & materials (99% of interactive edits), rebuild just the changed tiles' meshes synchronously (~1–3 ms) with zero disk I/O.
- If a newly placed spline references an uncached profile or texture not yet in `splineMaterials`, run `AddSplines` + `ReadSplineTexture` on a background worker (coalesced per generation) and swap the changed tiles' spline meshes + materials in `Update()` so the main thread never stalls on disk I/O or texture decode.
- In `ContinueBuild()`, check `watch.Elapsed.TotalMilliseconds < UploadBudgetMilliseconds` between spline material uploads as well as between tiles so initial map load does not spike >50 ms on a single frame.

#### I. Batched Refreshes, Per-Tile 2D/3D Canvas & Scoped Object Rows (`EditorShellBootstrap.cs`, `MapCanvasElement.cs`, `MapObjectRendererPlacements.cs`)
- **Batch `StepHistory` / `ApplyStep`**: Pass a `SplineRefreshAccumulator` (`HashSet<OmsiTileSummary> tiles`, `HashSet<OmsiTileSummary> terrainTiles`, `bool hasSplineChanges`) through `ApplyStep` / `ApplyUnit`. Call `RefreshSplineViews` **once** after all steps in a group complete, and tell `RefreshAfterChange` to skip redundant `RefreshTerrainHoles` / `RefreshPlacements` / `mapCanvas.Refresh` already covered.
- **Batch road placement**: In `BuildRoadClick`, `BuildCorner`, `BuildParallels`, and `InsertGeneratedJunction`, accumulate changed tiles & terrain tiles and invoke `RefreshSplineViews` **once** per user click.
- **Incremental `MapCanvasElement.RefreshSplines(IReadOnlyList<OmsiTileSummary> changedTiles)`**: Remove only spline polylines belonging to `changedTiles` and rebuild polylines for those tiles only; update `splineRibbons` incrementally for those tiles (instead of setting `splineRibbons = null` and triggering a full-map 3D ribbon rebuild).
- **Scoped `MapObjectRendererPlacements`**: Track per-tile spline/attachment fingerprints or check whether any edited tile (or chain touching it) has `SplineAttachments` before invalidating `rowRecords`; when no attachments are affected, skip `LayRows()` and `BuildRows()` completely.

#### J. Off-Main-Thread Spline Thumbnails (`RoadToolPanel.cs`, `OmsiPng.cs`)
- Add `OmsiPng.EncodeRgba32(int width, int height, byte[] rgba)` and `OmsiPng.TryDecodeRgba32(byte[] png, out int width, out int height, out byte[] rgba)` (reusing the existing PNG chunk/CRC/zlib helpers in `OmsiPng.cs`) so PNG reading, decoding, encoding, and disk writing require zero Unity main-thread calls.
- Move `LoadStoredPreview` (`PreviewFile`, `File.Exists`, `GetLastWriteTimeUtc`, `MD5`, `File.ReadAllBytes`, `OmsiPng.TryDecodeRgba32`) and `StorePreview` (`OmsiPng.EncodeRgba32` + `File.WriteAllBytes`) onto the background `DrawPreviews` worker thread.
- `TakePreviews()` runs on the main thread doing only `Texture2D.LoadRawTextureData` + `Apply(false, true)` with a hard per-tick cap (`MaxPreviewUploadsPerTick = 6`) so scrolling fast through pages never causes frame spikes.
- Share the installation's `OmsiSplineProfileCatalog` in `StartSorting()` and `DrawPreviews()` so `.sli` files are not parsed redundantly.

#### K. Profiler Instrumentation (`PerformanceProfiler.cs`, `EditorShellBootstrap.cs`, `MapGroundRenderer.cs`)
- Add `ProfilerScopeId` entries for `SplinePlace`, `SplineRefreshCanvas`, `SplineRefreshMeshes`, `SplineRefreshHoles`, and `SplineRefreshPorts` so both the in-app Profiler window and `-benchmark` quantify before/after timings.

---

## Phase 2: Pagination, Collapsible Side Folder Selector & Recent Items (Objects & Splines)

### 2.1 Pure-Logic Data Models (Unity-Independent, in `Assets/_Project/Scripts/Core/`, `OmsiMapEditor.Core`)

Placing pure logic models in `Editor.Core` (`OmsiMapEditor.Core`, which `Editor.UI` already references and which has zero Unity dependencies) keeps all pagination, folder-tree, and MRU logic 100% unit-testable via NUnit even outside Unity.

1. **`CatalogPagination`** (`Assets/_Project/Scripts/Core/CatalogPagination.cs`)
   - Supported page sizes: `public static readonly int[] PageSizes = { 24, 48, 96 };`, `DefaultPageSize = 48`.
   - `Compute(int totalItems, int requestedPage, int pageSize)` returns `CatalogPageState`:
     - `TotalItems`, `PageSize`, `TotalPages` (`>= 1`), `CurrentPage` (1-based, clamped to `[1, TotalPages]`), `StartIndex`, `Count`, `FirstItemNumber`, `LastItemNumber`.
   - `PageSlots(int currentPage, int totalPages)` returns a compact sequence of `CatalogPageSlot` (`Page(int number)` or `Ellipsis`) with at most 7 slots:
     - Always shows `1` and `totalPages`, plus `[currentPage - 1, currentPage, currentPage + 1]`, inserting `Ellipsis` where gaps > 1 exist (e.g. `1 … 4 [5] 6 … 20`, or `1 2 3 4 5` when `totalPages <= 7`).

2. **`CatalogFolderTree`** (`Assets/_Project/Scripts/Core/CatalogFolderTree.cs`)
   - Built from `(string rootFolder, IEnumerable<string> assetPaths)` where paths are installation-relative (e.g., `Sceneryobjects\Buildings\House.sco` or `Splines\Marcel\str_2spur.sli`).
   - Produces a sorted tree of `CatalogFolderNode`:
     - `Path` (relative folder path, e.g. `Sceneryobjects\Buildings`), `Name` (leaf segment), `Depth` (0 for direct children of root), `ItemCount` (recursive count of matching items in this folder and all descendants), `Children` (sorted case-insensitively).
   - `ContainsPath(string folderPath, string assetPath)`: returns `true` if `folderPath` is null/root, or if `assetPath` lies recursively under `folderPath + Path.DirectorySeparatorChar` (case-insensitive, normalizing `/` and `\`).
   - `VisibleNodes(IReadOnlyCollection<string> expandedFolders)` flattens the tree in depth-first order for rendering in the sidebar `ScrollView`.
   - Optional metadata callback for Objects: `IsBaseGame` (all items in subtree are base game) and `IsMarkedDlc` (folder or ancestor marked as DLC by hand).

3. **`RecentAssetStore`** (`Assets/_Project/Scripts/Core/RecentAssetStore.cs`)
   - Default capacity: `30`.
   - `Record(string path)`: ignores null/whitespace, removes any existing case-insensitive match, inserts at index `0`, trims to capacity `30`.
   - `Items`: `IReadOnlyList<string>` in most-recent-first order.
   - `Serialize()` / `Load(string stored)`: newline-separated string for `PlayerPrefs` storage (`"Mapforge.RecentObjects"`, `"Mapforge.RecentSplines"`).

---

### 2.2 Shared Picker Chrome (`ToolCatalog.cs` & `EditorShell.uss`)

#### Layout Structure Inside `.picker-panel`

```
┌────────────────────────────────────────────────────────────────────────────┐
│ [SidebarToggle] [Tabs: InMap | Recent | Fav | ... | Library | Cats] [🔍][X] │  ← .picker-header (44px)
│ [ActiveFolderPill ×] (only when sidebar collapsed & folder != All)          │
├──────────────────────┬─────────────────────────────────────────────────────┤
│ All folders    (640) │  [Tile] [Tile] [Tile] [Tile] [Tile] [Tile] [Tile]   │  ← .picker-body (flex-row)
│ ▸ Addon_A      (120) │  [Tile] [Tile] [Tile] [Tile] [Tile] [Tile] [Tile]   │
│ ▾ Buildings    (210) │                                                     │
│     Houses      (95) ├─────────────────────────────────────────────────────┤
│     Shops      (115) │ ‹ [1] … [4][5][6] … [14] ›  [ 5 ]/14  49–96/640 [48]│  ← .picker-pagination (28px)
└──────────────────────┴─────────────────────────────────────────────────────┘
  .picker-sidebar (~190px)   .picker-content (flex-grow: 1)
```

- **Width & responsiveness (`EditorShell.uss`)**:
  - `.picker-panel`: `width: 960px; max-width: 960px; min-width: 380px; height: 226px; flex-shrink: 1000;` (slightly taller by 16 px or keeping `210–226px` so two full 70 px tile rows + the 28 px pagination bar sit cleanly without vertical clipping; verified against `UiLayoutRulesTests`).
  - When `RoadToolPanel.Dock(float? pickerWidth)` runs with `pickerWidth < 520f`, the folder sidebar auto-collapses (without overwriting the user's saved `PlayerPrefs` preference) and restores when undocked.
- **Folder Sidebar Toggle & Collapsed Pill**:
  - Header left gets a toggle button (`panel-left` Lucide icon added to `LucideIcons.cs`) with active highlight when open. Preference persisted under `PlayerPrefs` key `"Mapforge.PickerSidebarOpen"` (default `1` = open).
  - When the sidebar is collapsed and a specific folder filter is active, a compact `.picker-folder-pill` button appears in the header showing `FolderName ×` — clicking it clears back to `"All folders"`.
- **Folder Tree Rows (`.picker-folder-row`)**:
  - Fixed-height compact rows (`22px`) inside `.picker-sidebar` (`ScrollView`):
    - Indent based on `node.Depth` (`depth * 12px`).
    - Expand/collapse chevron button (`chevron-right` / `chevron-down`, or invisible spacer for leaf folders).
    - Folder name (`text-overflow: ellipsis`, tooltip showing full relative path and item count).
    - Right-aligned muted count badge (`node.ItemCount`).
    - On `ObjectLibraryPanel`, non-base-game folders also get a compact `tag` icon button (`.dlc-mark-button`) to toggle manual DLC folder marking, replacing the old mark button on inline `FolderTile`s.
- **Pagination Bar (`.picker-pagination`)**:
  - Reusable sub-control built into `ToolCatalog` (opt-in via constructor flag `paginated: true`, so non-paginated tools like Ground Paint / Markings are unaffected).
  - Controls:
    - Previous button (`chevron-left`, disabled on page 1).
    - Numbered page pill buttons (`.picker-page-btn`, active page `.picker-page-active`) and `…` labels from `CatalogPagination.PageSlots(...)`.
    - Next button (`chevron-right`, disabled on last page).
    - Direct page-jump `TextField` (`.picker-page-input`, commits on Enter or Blur, clamps to `[1, TotalPages]`) + `/ {totalPages}` label.
    - Item range label (`{from}–{to} / {total}`).
    - Compact page-size selector cycling or dropdown/segmented pills (`24`, `48`, `96`, default `48`, persisted under `PlayerPrefs` key `"Mapforge.PickerPageSize"`).
  - When `totalItems == 0`, pagination bar hides (`DisplayStyle.None`) so empty-state text is clean.
  - Switching page rebuilds only the current page's tiles (at most 24–96 tiles instead of growing DOM unboundedly), resets tile scroll to `0`, and immediately triggers `RequestVisiblePreviews()`.

---

### 2.3 Panel Integration

#### `ObjectLibraryPanel` (`Assets/_Project/Scripts/UI/ObjectLibraryPanel.cs`)
- **Tabs**: `InMap` (`map-pin`), **`Recent`** (`clock`), `Favorites` (`star`), `Library` (`library`), + 8 `OmsiObjectCategory` tabs.
- **Filtering pipeline** (in `Refresh()`):
  1. Compute candidate paths for the active tab (or all `library ∪ used.Keys` when search text is non-empty), applying `HideDlc` (skipped on `InMap`).
  2. Build folder tree counts from the current tab's eligible items (or from `library ∪ used.Keys` respecting `HideDlc` so the tree remains stable and predictable while switching tabs — let's show counts matching the active tab/search so zero-count folders are cleanly omitted or dimmed, and clicking any folder always shows accurate results!). Specifically:
     - When `tab == Tab.Library` (no search): tree lists all non-hidden `library ∪ used.Keys` folders with counts.
     - On other tabs (`InMap`, `Recent`, `Favorites`, `Category`, or active search): tree lists folders present in the current tab's filtered set (keeping the currently selected folder visible even if 0 so the user can always see/clear it).
  3. Apply recursive folder filter (`CatalogFolderTree.ContainsPath(selectedFolder, path)`).
  4. Sort: `InMap` most-used first; `Recent` most-recently-placed first; all others alphabetical by filename then full path.
  5. Slice via `CatalogPagination.Compute(entries.Count, currentPage, pageSize)` and render only that page's tiles (inline `FolderTile` and `folderBar` removed).
- **Recent recording**: `public void RecordRecent(string path)` updates `recentStore` (`PlayerPrefs` `"Mapforge.RecentObjects"`), refreshes immediately if `tab == Tab.Recent`. Called from `EditorShellBootstrap` on successful single-object placement (`PlaceObject`) and row placement (`PlaceAttachment`).
- **Page reset**: Changing tab, folder, search text, or page size resets `currentPage = 1` and scrolls `tiles` to top.
- **CLI `ShowState` compatibility**: Update `ObjectLibraryPanel.ShowState(tabName, location, searchText)` so `"recent"` tab and folder paths continue to work for command-line checks.

#### `RoadToolPanel` (`Assets/_Project/Scripts/UI/RoadToolPanel.cs`)
- **Tabs**: `InMap` (`map-pin`, kept sorted most-used in map first), **`Recent`** (`clock`), `Favorites` (`star`), `MyRoads` (`user`), **`Library`** (`library`, all splines), + 8 `OmsiSplineCategory` tabs.
- **Filtering pipeline** (in `Refresh()`):
  1. Compute candidate paths for active tab (or all `profiles` when searching), applying `HideDlc` (skipped on `InMap`).
  2. Build folder tree rooted at `Splines` from candidate paths (including `Splines\Mapforge\...` for user-made road types).
  3. Apply recursive folder filter (`CatalogFolderTree.ContainsPath(selectedFolder, path)`).
  4. Sort: `InMap` most-used first; `Recent` most-recently-placed first; `Library`/other tabs alphabetical by filename then path.
  5. Slice via `CatalogPagination.Compute(shownProfiles.Count, currentPage, pageSize)` and build only that page's tiles; prune stale off-page items from `previewQueue`.
- **Recent recording**: `public void RecordRecent(string path)` updates `recentStore` (`PlayerPrefs` `"Mapforge.RecentSplines"`), refreshes immediately if `tab == Tab.Recent`. Called from `EditorShellBootstrap` on successful `CreateRoad` (base map) and `CreateRoadInVariant` (chrono variant).
- **Empty-state messages**: Add `objects.empty.recent`, `roadtool.empty.recent`, `roadtool.empty.library` (and folder-filtered empty message when a folder filter yields 0 items).

---

### 2.4 Localization & Cleanup

- **New keys in `locales/en-US/`** (`objects.json`, `roadtool.json`, and shared keys in `ui3.json` or `objects.json` — keeping with existing domain split):
  - `objects.tab.recent`, `objects.tab.recent.tooltip`, `objects.empty.recent`
  - `roadtool.tab.recent`, `roadtool.tab.recent.tooltip`, `roadtool.empty.recent`
  - `roadtool.tab.library`, `roadtool.tab.library.tooltip`, `roadtool.empty.library`
  - `catalog.folders.toggle`, `catalog.folders.toggle.tooltip`, `catalog.folders.all`, `catalog.folders.clear.tooltip`
  - `catalog.page.prev.tooltip`, `catalog.page.next.tooltip`, `catalog.page.jump.tooltip`, `catalog.page.of`, `catalog.page.range`, `catalog.page.size.tooltip`
- **Removed unused keys (deleted from all 8 languages in `locales/`)**:
  - `objects.more`, `objects.more.tooltip`, `objects.up.tooltip`, `objects.folder.tooltip`, `objects.folder.count` (verify with `LocalizationKeyUsageTests` that zero unused keys remain).
- **Removed unused CSS classes from `EditorShell.uss`**:
  - `.picker-more`, `.panel-folder-bar`, `.panel-folder-label`, `.object-folder-preview`, `.object-folder-count` (check grep across `Assets/_Project/Scripts` first; remove any no longer referenced so `UnusedStyleClassTests` stays at 0).
- **Lucide icon**: Add `"panel-left"` SVG path in `LucideIcons.cs` (using existing `"clock"`, `"library"`, `"folder"`, `"chevron-left"`, `"chevron-right"`, `"chevron-down"`, `"tag"`, `"x"`).

---

### 2.5 Verification & Testing Plan

1. **Automated Unit Tests (`Editor.Tests`)**:
   - `OmsiMapWorkspaceTests`: O(1) `EditedFile` cache consistency across `Save`, `Revert`, `Delete`, external files, and `Stamp`.
   - `OmsiTerrainHolesTests`: `BuildForTiles` produces byte-identical hole masks to full `Build` for affected tiles while touching only target tiles.
   - `OmsiJunctionTests`: Spatial-indexed `Check` & `CheckForTiles` produce identical `OmsiJunctionPortCheck` results to brute-force checks across multi-tile maps.
   - `OmsiRoadTests`: `CreateRoad(..., alignTerrain: false)` skips `ReshapeTerrain`; `AffectsTerrain` flag accurate on `CreateRoad` / `DeleteSpline` / `Undo` / `Redo`; incremental `KeepChains` matches full-map `KeepChains`; `OmsiIdAllocator.FromSummary` matches `OmsiIdAllocator.ForMap`.
   - `CatalogPaginationTests`: edge cases (`0` items, exact multiples, clamping, slot ellipses for 1..50 pages, page sizes `24/48/96`).
   - `CatalogFolderTreeTests`: nested paths, mixed `/` and `\`, recursive counts, expand/collapse flattening, prefix matching, DLC/base-game flags.
   - `RecentAssetStoreTests`: deduplication, MRU ordering, capacity cap 30, serialize/load round-trip.
   - Existing repo guard tests: `UnusedStyleClassTests`, `LocalizationKeyUsageTests`, `LocalizationTests`, `UiLayoutRulesTests`, `UiTokenContrastTests`, `PerformanceProfilerTests`.
2. **Performance & Visual Verification**:
   - Benchmark spline placement, multi-delete, grouped undo/redo, and map load on Grundorf and Berlin-Spandau (via `PerformanceProfiler` / `-benchmark`).
   - Visual screenshot checks of Objects and Splines pickers (sidebar open, sidebar collapsed with active folder pill, pagination bar across pages, Recent tab, docked narrow mode next to Road Builder).
