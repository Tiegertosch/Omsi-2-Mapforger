# Spline Performance & Picker Pagination Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Eliminate multi-second freezes when placing, deleting, undoing/redoing, or loading splines, and upgrade both the Objects and Splines pickers with true page-based pagination, a collapsible side folder tree, and a persistent Recent tab.

**Architecture:** Phase 1 replaces full-map synchronous work across `Editor.OMSI`, `Editor.World`, and `Editor.UI` with per-tile incremental updates, spatial indexing, a shared thread-safe spline profile catalog, an O(1) workspace edited-file cache, batched view refreshes, and coalesced background workers for heavy terrain-hole rasterization and thumbnail I/O (with a deterministic `FlushPendingUpdates()` hook for CLI/tests). Phase 2 introduces three pure Unity-independent models in `Editor.Core` (`CatalogPagination`, `CatalogFolderTree`, `RecentAssetStore`), embeds reusable collapsible folder-sidebar and pagination-bar chrome in `ToolCatalog`, and wires both `ObjectLibraryPanel` and `RoadToolPanel` to them.

**Tech Stack:** Unity `6000.6.6f1`, URP `17.6.0`, UI Toolkit (UXML/USS), C# (.NET Framework 4.8 / Mono), NUnit (`Editor.Tests`), `.NET 9` SDK (`dotnet`) for headless pure-logic tests & `Tools/LocaleCheck`.

## Global Constraints

- **Unity / Platform:** Unity `6000.6.6f1`, URP `17.6.0`, UI Toolkit, Scripting Backend Mono.
- **Assembly direction:** `Editor.UI` → `Editor.OMSI` → `Editor.Core`; `Editor.Core` and `Editor.OMSI` MUST have zero Unity dependencies.
- **Code style:** 4 spaces, LF, Allman braces, block-scoped namespaces (`OmsiMapEditor.Core`, `.OMSI`, `.World`, `.UI`), `PascalCase` types/members, `camelCase` locals/params, English code/comments/UI text. Every new `.cs` asset in `Assets/_Project/` needs a matching `.meta` file.
- **Lossless editing:** Never modify the original OMSI map folder; workspace edits go only through `OmsiMapWorkspace.Save` / `Revert` / `Delete`; byte-identical round-trip for untouched records.
- **Strict repo test invariants:**
  - `UnusedStyleClassTests`: 0 unused CSS classes in `Assets/_Project/UI/Resources/EditorShell.uss`.
  - `LocalizationKeyUsageTests`: every code key exists in `locales/en-US/*.json` with matching placeholders, and 0 unused keys remain in `locales/en-US` (remove obsolete keys and `@notes` from all 8 locale directories).
  - `UiLayoutRulesTests` & `UiTokenContrastTests`: `.picker-panel` keeps `flex-shrink: 1000` (`> picker-options * 100`) and `min-width < 700px`; all colors use `--mf-color-*` tokens.
- **Git:** Do NOT commit or push automatically unless explicitly requested by the user.

---

## Testing Strategy Note

- **Fast pure-logic checks (`Editor.Core` & `Editor.OMSI` without Unity):** Create a temporary scratchpad test project outside the repo (or run Unity EditMode tests). Example scratchpad command pattern (referencing `Assets/_Project/Scripts/Core/**/*.cs`, `Assets/_Project/Scripts/OMSI/*.cs` excluding `Editor/`, and specific test `.cs` files with `NUnit` + `NUnit3TestAdapter` + `Microsoft.NET.Test.Sdk`):
  ```bash
  dotnet test /tmp/mapforge-logic-tests/LogicTests.csproj --filter "FullyQualifiedName~<TestClassName>"
  ```
- **Locale validation (zero Unity needed):**
  ```bash
  dotnet run --project Tools/LocaleCheck -- locales
  ```
- **Full Unity EditMode suite (includes `Editor.World`, `Editor.UI`, `UnusedStyleClassTests`, `LocalizationKeyUsageTests`, `UiLayoutRulesTests`):**
  ```bash
  <UNITY_BIN> -batchmode -nographics -projectPath "$PWD" -runTests -testPlatform EditMode -testResults /tmp/editmode-results.xml -logFile /tmp/editmode.log
  ```

---

## Phase 1: Spline Performance Optimizations

### Task 1: `OmsiMapWorkspace` O(1) Edited-File Index

**Files:**
- Modify: `Assets/_Project/Scripts/OMSI/OmsiMapWorkspace.cs:12-277`
- Test: `Assets/_Project/Tests/Editor/OmsiMapWorkspaceTests.cs`

**Interfaces:**
- Consumes: `OmsiRelativePath.Normalize`, `OmsiRelativePath.ResolveExistingFile`, `OmsiRelativePath.ResolveNewFile`.
- Produces: Zero-disk-scan `EditedFile(string relativePath)` inside `OmsiMapWorkspace` via thread-safe `editedFiles` cache synchronized across `Save`, `RevertCopy`, `Delete`, and `FileExists`/`Stamp`.

- [ ] **Step 1: Write failing test for workspace edited-file cache consistency**

Add to `Assets/_Project/Tests/Editor/OmsiMapWorkspaceTests.cs`:

```csharp
[Test]
public void EditedFileCacheTracksSaveRevertDeleteAndUneditedLookups()
{
    var root = Path.Combine(Path.GetTempPath(), "mapforge-ws-cache-" + Guid.NewGuid().ToString("N"));
    var original = Path.Combine(root, "orig");
    var workspaceDir = Path.Combine(root, "work");
    Directory.CreateDirectory(original);
    File.WriteAllText(Path.Combine(original, "tile_0_0.map"), "orig-0");
    File.WriteAllText(Path.Combine(original, "tile_1_0.map"), "orig-1");
    try
    {
        var workspace = new OmsiMapWorkspace(original, workspaceDir);
        Assert.IsTrue(workspace.FileExists("tile_0_0.map"));
        Assert.IsFalse(workspace.IsModified("tile_0_0.map"));
        Assert.IsNotNull(workspace.Stamp("tile_0_0.map"));

        workspace.Save("tile_0_0.map", System.Text.Encoding.UTF8.GetBytes("edited-0"));
        Assert.IsTrue(workspace.IsModified("tile_0_0.map"));
        Assert.AreEqual("edited-0", System.Text.Encoding.UTF8.GetString(workspace.ReadAllBytes("tile_0_0.map")));

        // Saving identical bytes to original removes the workspace copy and clears modified state.
        workspace.Save("tile_0_0.map", System.Text.Encoding.UTF8.GetBytes("orig-0"));
        Assert.IsFalse(workspace.IsModified("tile_0_0.map"));

        // Re-save then Delete removes workspace copy and hides original.
        workspace.Save("tile_1_0.map", System.Text.Encoding.UTF8.GetBytes("edited-1"));
        Assert.IsTrue(workspace.IsModified("tile_1_0.map"));
        workspace.Delete("tile_1_0.map");
        Assert.IsFalse(workspace.FileExists("tile_1_0.map"));
        Assert.IsNull(workspace.Stamp("tile_1_0.map"));

        // Save restores deleted file and registers in cache.
        workspace.Save("tile_1_0.map", System.Text.Encoding.UTF8.GetBytes("restored-1"));
        Assert.IsTrue(workspace.FileExists("tile_1_0.map"));
        Assert.IsTrue(workspace.IsModified("tile_1_0.map"));

        // A fresh workspace instance discovers pre-existing files in workspaceDir.
        var reopened = new OmsiMapWorkspace(original, workspaceDir);
        Assert.IsTrue(reopened.IsModified("tile_1_0.map"));
        Assert.IsFalse(reopened.IsModified("tile_0_0.map"));
    }
    finally
    {
        if (Directory.Exists(root))
            Directory.Delete(root, true);
    }
}
```

- [ ] **Step 2: Run test to confirm current behavior & baseline**

Run: `dotnet test /tmp/mapforge-logic-tests/LogicTests.csproj --filter "FullyQualifiedName~OmsiMapWorkspaceTests"`
Expected: Existing workspace tests pass; ready to add O(1) `editedFiles` cache.

- [ ] **Step 3: Implement `editedFiles` dictionary in `OmsiMapWorkspace.cs`**

In `Assets/_Project/Scripts/OMSI/OmsiMapWorkspace.cs`:
1. Add fields:
```csharp
private readonly object editedFilesLock = new object();
private Dictionary<string, string> editedFiles;
```
2. Add lazy initializer `EnsureEditedFilesLocked()`:
```csharp
private Dictionary<string, string> EnsureEditedFilesLocked()
{
    if (editedFiles != null)
        return editedFiles;
    editedFiles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    if (!Directory.Exists(WorkspacePath))
        return editedFiles;
    foreach (var fullPath in Directory.EnumerateFiles(WorkspacePath, "*", SearchOption.AllDirectories))
    {
        if (fullPath.EndsWith(".mapforge-tmp", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(fullPath, DeletedListPath, StringComparison.OrdinalIgnoreCase))
            continue;
        var relative = OmsiRelativePath.Normalize(fullPath.Substring(WorkspacePath.Length).TrimStart(Path.DirectorySeparatorChar));
        editedFiles[relative] = fullPath;
    }
    return editedFiles;
}
```
3. Update `EditedFile(string relativePath)`:
```csharp
private string EditedFile(string relativePath)
{
    var normalized = OmsiRelativePath.Normalize(relativePath);
    lock (editedFilesLock)
    {
        var map = EnsureEditedFilesLocked();
        if (!map.TryGetValue(normalized, out var fullPath))
            return null;
        if (File.Exists(fullPath))
            return fullPath;
        map.Remove(normalized);
        return null;
    }
}
```
4. Update `Save(...)` right after `File.Move(temporary, target)`:
```csharp
var normalized = OmsiRelativePath.Normalize(relativePath);
lock (editedFilesLock)
    EnsureEditedFilesLocked()[normalized] = target;
```
5. Update `RevertCopy(...)` and `Delete(...)` after `File.Delete(edited)`:
```csharp
var normalized = OmsiRelativePath.Normalize(relativePath);
lock (editedFilesLock)
    editedFiles?.Remove(normalized);
```

- [ ] **Step 4: Run `OmsiMapWorkspaceTests` and verify PASS**

Run: `dotnet test /tmp/mapforge-logic-tests/LogicTests.csproj --filter "FullyQualifiedName~OmsiMapWorkspaceTests"`
Expected: All tests PASS.

---

### Task 2: Seeded `OmsiIdAllocator.FromSummary` & Single-Pass `FirstNewId`

**Files:**
- Modify: `Assets/_Project/Scripts/OMSI/OmsiIdAllocator.cs:78-127`
- Modify: `Assets/_Project/Scripts/OMSI/OmsiMapSessionSplines.cs:251, 464, 905-947`
- Modify: `Assets/_Project/Scripts/UI/EditorShellMapOpening.cs:39-53`
- Test: `Assets/_Project/Tests/Editor/OmsiRoadTests.cs`

**Interfaces:**
- Produces:
  - `public static OmsiIdAllocator FromSummary(OmsiMapSummary summary, IOmsiFileSource source, string globalConfigRelativePath = "global.cfg")`
  - `public void WarmUpIdBoundary(OmsiMapSummary summary = null)` (seeds `FirstNewId` from `summary` + Chrono tiles without re-parsing all base `.map` files).

- [ ] **Step 1: Write failing test for `OmsiIdAllocator.FromSummary`**

Add to `Assets/_Project/Tests/Editor/OmsiRoadTests.cs`:

```csharp
[Test]
public void IdAllocatorFromSummaryMatchesForMapWithoutRereadingBaseTiles()
{
    var mapFolder = CreateMinimalMap();
    try
    {
        var source = new OmsiFolderSource(mapFolder);
        var summary = OmsiMapReader.Read(source, "global.cfg");
        var fromMap = OmsiIdAllocator.ForMap(source, "global.cfg");
        var fromSummary = OmsiIdAllocator.FromSummary(summary, source, "global.cfg");

        Assert.AreEqual(fromMap.NextIdCode, fromSummary.NextIdCode);
        Assert.AreEqual(fromMap.HighestUsedId, fromSummary.HighestUsedId);
        Assert.AreEqual(fromMap.NextFreeId, fromSummary.NextFreeId);
    }
    finally
    {
        Directory.Delete(mapFolder, true);
    }
}
```

- [ ] **Step 2: Run test to verify it fails to compile**

Run: `dotnet test /tmp/mapforge-logic-tests/LogicTests.csproj --filter "FullyQualifiedName~IdAllocatorFromSummaryMatchesForMapWithoutRereadingBaseTiles"`
Expected: FAIL (`OmsiIdAllocator` does not contain `FromSummary`).

- [ ] **Step 3: Implement `OmsiIdAllocator.FromSummary` and wire `OmsiMapSessionSplines` & `EditorShellMapOpening`**

In `Assets/_Project/Scripts/OMSI/OmsiIdAllocator.cs`:
```csharp
/// <summary>
/// Builds an allocator using IDs already parsed in <paramref name="summary"/> for base tiles, reading only
/// Chrono tiles from <paramref name="source"/> instead of re-parsing every base tile file.
/// </summary>
public static OmsiIdAllocator FromSummary(OmsiMapSummary summary, IOmsiFileSource source, string globalConfigRelativePath = "global.cfg")
{
    if (summary == null)
        throw new ArgumentNullException(nameof(summary));
    if (source == null)
        throw new ArgumentNullException(nameof(source));

    var ids = new List<int>();
    foreach (var tile in summary.Tiles)
    {
        foreach (var item in tile.Objects)
            ids.Add(item.Id);
        foreach (var attached in tile.AttachedObjects)
            ids.Add(attached.Id);
        foreach (var spline in tile.Splines)
            ids.Add(spline.Id);
        foreach (var attachment in tile.SplineAttachments)
            ids.Add(attachment.Id);
    }

    foreach (var chronoTile in source.EnumerateFiles("Chrono", "tile_*.map", true))
    {
        string relative;
        try
        {
            relative = OmsiRelativePath.Normalize(chronoTile);
        }
        catch (ArgumentException)
        {
            continue;
        }
        if (source.FileExists(relative))
            ids.AddRange(OmsiTileRecords.DefinedIds(OmsiRecordFile.Parse(source.ReadAllBytes(relative), OmsiTileRecordLayouts.Instance)));
    }

    return new OmsiIdAllocator(summary.NextIdCode, ids);
}
```

In `Assets/_Project/Scripts/OMSI/OmsiMapSessionSplines.cs`:
- Replace `ids = ids ?? OmsiIdAllocator.ForMap(workspace, GlobalConfigFileName);` at lines 251 and 464 (and any other `CreateRoad` / `PlaceObject` site that receives `summary`) with `ids = ids ?? OmsiIdAllocator.FromSummary(summary, workspace, GlobalConfigFileName);`.
- Update `WarmUpIdBoundary(OmsiMapSummary summary = null)`:
  - When `summary != null` and workspace has zero modified base tiles (fresh open) or `OmsiNewMap.IsMadeHere(root)`: compute `firstNewId` directly from `OmsiNewMap.FirstBuiltId` or `Math.Max(Math.Max(summary.NextIdCode, summary.HighestBaseTileId + 1), 1)` plus only Chrono tiles of `RootPath` on the background task (if workspace already has modified base tiles, fall back to reading only those modified tiles from `RootPath` + summary for unmodified tiles!).
- In `Assets/_Project/Scripts/UI/EditorShellMapOpening.cs:45`, pass `summary`: `session.WarmUpIdBoundary(summary);`.

- [ ] **Step 4: Run `OmsiRoadTests` and verify PASS**

Run: `dotnet test /tmp/mapforge-logic-tests/LogicTests.csproj --filter "FullyQualifiedName~OmsiRoadTests"`
Expected: All tests PASS.

---

### Task 3: Thread-Safe Shared `OmsiSplineProfileCatalog` & Allocation-Free Surface Extrusion

**Files:**
- Modify: `Assets/_Project/Scripts/OMSI/OmsiSplineProfile.cs:640-767`
- Modify: `Assets/_Project/Scripts/OMSI/OmsiMapSessionSplines.cs:1051-1068`
- Test: `Assets/_Project/Tests/Editor/OmsiSplineProfileTests.cs`

**Interfaces:**
- Produces on `OmsiSplineProfileCatalog`:
  - Thread-safe `Get(string assetPath)` and `TryGetCached(string assetPath, out OmsiSplineProfile profile)`
  - `public string InstallationRoot { get; }`
  - `public void Invalidate(string assetPath)` and `public void Clear()`
  - `public IReadOnlyList<string> SnapshotProblems()`
- Produces on `OmsiMapSession`:
  - `public void SetSharedSplineProfiles(OmsiSplineProfileCatalog catalog)`

- [ ] **Step 1: Write failing tests for thread safety, `TryGetCached`, and `Invalidate`**

Add to `Assets/_Project/Tests/Editor/OmsiSplineProfileTests.cs`:

```csharp
[Test]
public void ProfileCatalogIsThreadSafeAndSupportsTryGetCachedAndInvalidate()
{
    var root = Path.Combine(Path.GetTempPath(), "mapforge-sli-cat-" + Guid.NewGuid().ToString("N"));
    var splineDir = Path.Combine(root, "Splines");
    Directory.CreateDirectory(splineDir);
    var file = Path.Combine(splineDir, "test.sli");
    File.WriteAllText(file, "[profile]\n0\n[profilepnt]\n-2\n0\n0\n0.2\n[profilepnt]\n2\n0\n1\n0.2\n");
    try
    {
        var catalog = new OmsiSplineProfileCatalog(root);
        Assert.IsFalse(catalog.TryGetCached(@"Splines\test.sli", out _));

        var results = new OmsiSplineProfile[16];
        System.Threading.Tasks.Parallel.For(0, results.Length, i =>
        {
            results[i] = catalog.Get(@"Splines\test.sli");
        });
        foreach (var profile in results)
            Assert.IsNotNull(profile);
        Assert.IsTrue(catalog.TryGetCached(@"Splines\test.sli", out var cached));
        Assert.AreSame(results[0], cached);

        File.WriteAllText(file, "[profile]\n0\n[profilepnt]\n-4\n0\n0\n0.2\n[profilepnt]\n4\n0\n1\n0.2\n");
        catalog.Invalidate(@"Splines\test.sli");
        Assert.IsFalse(catalog.TryGetCached(@"Splines\test.sli", out _));
        var reloaded = catalog.Get(@"Splines\test.sli");
        Assert.AreEqual(4.0, reloaded.RightEdge, 1e-6);
    }
    finally
    {
        if (Directory.Exists(root))
            Directory.Delete(root, true);
    }
}
```

- [ ] **Step 2: Run test to verify it fails to compile**

Run: `dotnet test /tmp/mapforge-logic-tests/LogicTests.csproj --filter "FullyQualifiedName~OmsiSplineProfileTests"`
Expected: FAIL (`TryGetCached` / `Invalidate` do not exist).

- [ ] **Step 3: Implement thread-safe `OmsiSplineProfileCatalog` and allocation-free `AddRibbon` / `AddPatchworkRibbon`**

In `Assets/_Project/Scripts/OMSI/OmsiSplineProfile.cs`:
1. In `AddRibbon` (L640-663):
```csharp
for (var step = 0; step <= steps; step++)
{
    var nominal = startTrim + (spline.LengthMeters - startTrim - endTrim) * step / steps;
    var leftAcross = left.X * mirror;
    var leftDistance = Skewed(spline, nominal, leftAcross);
    AddVertex(mesh, spline, leftDistance, leftAcross, left,
        scaleByLength ? (double)step / steps * left.VPerMeter * mirror : left.VPerMeter * (leftDistance + offset) * mirror - whole);

    var rightAcross = right.X * mirror;
    var rightDistance = Skewed(spline, nominal, rightAcross);
    AddVertex(mesh, spline, rightDistance, rightAcross, right,
        scaleByLength ? (double)step / steps * right.VPerMeter * mirror : right.VPerMeter * (rightDistance + offset) * mirror - whole);
}
for (var step = 0; step < steps; step++)
{
    var a = first + step * 2;
    mesh.Triangles.Add(a);
    mesh.Triangles.Add(a + 2);
    mesh.Triangles.Add(a + 1);
    mesh.Triangles.Add(a + 1);
    mesh.Triangles.Add(a + 2);
    mesh.Triangles.Add(a + 3);
}
```
Apply the same removal of `new[] { left, right }` and `new[] { first, ... }` in `AddPatchworkRibbon` (L686-692).

2. In `OmsiSplineProfileCatalog` (L729-767):
```csharp
public sealed class OmsiSplineProfileCatalog
{
    private readonly object gate = new object();
    private readonly string installationRoot;
    private readonly Dictionary<string, OmsiSplineProfile> profiles = new Dictionary<string, OmsiSplineProfile>(StringComparer.OrdinalIgnoreCase);

    public OmsiSplineProfileCatalog(string installationRoot)
    {
        this.installationRoot = System.IO.Path.GetFullPath(installationRoot);
    }

    public string InstallationRoot => installationRoot;

    /// <summary>Problems met while reading, one per file.</summary>
    public List<string> Problems { get; } = new List<string>();

    public bool TryGetCached(string assetPath, out OmsiSplineProfile profile)
    {
        if (string.IsNullOrWhiteSpace(assetPath))
        {
            profile = null;
            return false;
        }
        lock (gate)
            return profiles.TryGetValue(assetPath, out profile);
    }

    public void Invalidate(string assetPath)
    {
        if (string.IsNullOrWhiteSpace(assetPath))
            return;
        lock (gate)
            profiles.Remove(assetPath);
    }

    public void Clear()
    {
        lock (gate)
        {
            profiles.Clear();
            Problems.Clear();
        }
    }

    public OmsiSplineProfile Get(string assetPath)
    {
        if (string.IsNullOrWhiteSpace(assetPath))
            return null;
        lock (gate)
            if (profiles.TryGetValue(assetPath, out var cached))
                return cached;

        OmsiSplineProfile profile = null;
        string problem = null;
        try
        {
            var path = OmsiRelativePath.ResolveExistingFile(installationRoot, assetPath);
            if (path != null)
                profile = OmsiSplineProfile.Parse(File.ReadAllBytes(path), assetPath);
            else
                problem = assetPath + " not found";
        }
        catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException || exception is ArgumentException)
        {
            problem = assetPath + ": " + exception.Message;
        }
        lock (gate)
        {
            if (profiles.TryGetValue(assetPath, out var existing))
                return existing;
            if (problem != null)
                Problems.Add(problem);
            profiles.Add(assetPath, profile);
            return profile;
        }
    }
}
```
3. In `OmsiMapSessionSplines.cs`: add `public void SetSharedSplineProfiles(OmsiSplineProfileCatalog catalog)` and keep `ForgetProfiles()` calling `shapeProfiles?.Clear()` (or invalidating specific path via `ForgetProfile(string path)`).

- [ ] **Step 4: Run `OmsiSplineProfileTests` and verify PASS**

Run: `dotnet test /tmp/mapforge-logic-tests/LogicTests.csproj --filter "FullyQualifiedName~OmsiSplineProfileTests"`
Expected: All tests PASS.

---

### Task 4: Background `OmsiReferenceIndex` Warmup & Batch Reuse on Delete / Junction CutOut

**Files:**
- Modify: `Assets/_Project/Scripts/OMSI/OmsiMapSession.cs` (where `BuildReferenceIndex` and `referenceCache` live)
- Modify: `Assets/_Project/Scripts/OMSI/OmsiMapSessionSplines.cs:321-395`
- Modify: `Assets/_Project/Scripts/OMSI/OmsiMapSessionJunctions.cs:117-170`
- Modify: `Assets/_Project/Scripts/UI/EditorShellBootstrap.cs:3011-3108`
- Test: `Assets/_Project/Tests/Editor/OmsiRoadTests.cs`

**Interfaces:**
- Produces on `OmsiMapSession`:
  - `public void WarmUpReferenceIndex()` (runs `OmsiReferenceIndex.Build` on a background thread into `referenceCache` + `cachedReferenceIndex` keyed by `workspace.WriteCount`, guarded by lock/disposal)
  - `public OmsiReferenceIndex GetReferenceIndex()` (returns cached index if `workspace.WriteCount` matches; otherwise updates using `referenceCache`)
  - `public OmsiSplineChangeResult DeleteSplines(OmsiMapSummary summary, IReadOnlyList<KeyValuePair<OmsiTileSummary, OmsiSplineRecord>> targets)` OR batch-reused `references` with incremental update in `DeleteSelectedSpline` and `OmsiMapSessionJunctions.CutOut`.

- [ ] **Step 1: Write failing test verifying multi-spline deletion reuses one reference index & warms up cleanly**

Add to `Assets/_Project/Tests/Editor/OmsiRoadTests.cs`:

```csharp
[Test]
public void WarmUpReferenceIndexCachesIndexUntilWorkspaceWritesAdvance()
{
    var mapFolder = CreateMinimalMap();
    var workFolder = Path.Combine(Path.GetTempPath(), "mapforge-ref-warm-" + Guid.NewGuid().ToString("N"));
    try
    {
        var session = OmsiMapSession.OpenWorkspace(Path.Combine(mapFolder, "global.cfg"), workFolder);
        session.WarmUpReferenceIndex();
        var first = session.GetReferenceIndex();
        var second = session.GetReferenceIndex();
        Assert.AreSame(first, second);
    }
    finally
    {
        if (Directory.Exists(mapFolder))
            Directory.Delete(mapFolder, true);
        if (Directory.Exists(workFolder))
            Directory.Delete(workFolder, true);
    }
}
```

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test /tmp/mapforge-logic-tests/LogicTests.csproj --filter "FullyQualifiedName~WarmUpReferenceIndexCachesIndexUntilWorkspaceWritesAdvance"`
Expected: FAIL (`WarmUpReferenceIndex` / `GetReferenceIndex` not found).

- [ ] **Step 3: Implement `WarmUpReferenceIndex`, `GetReferenceIndex`, and pass `references` in `CutOut` and `DeleteSelectedSpline`**

1. In `OmsiMapSession.cs`:
   - Add `private readonly object referenceLock = new object();`, `private OmsiReferenceIndex cachedReferenceIndex;`, `private int cachedReferenceWriteCount = -1;`, `private System.Threading.Tasks.Task referenceWarmupTask;`.
   - `WarmUpReferenceIndex()`: if `Workspace == null`, return. Capture `workspace` and `startWrites = workspace.WriteCount`; start `Task.Run` that builds `OmsiReferenceIndex.Build(workspace, GlobalConfigFileName, referenceCache)` under `referenceLock` and stores `(index, startWrites)` if `workspace.WriteCount == startWrites`.
   - `GetReferenceIndex()`: wait if `referenceWarmupTask` is running (only if it has not completed yet), check `lock (referenceLock)` if `cachedReferenceIndex != null && cachedReferenceWriteCount == workspace.WriteCount` → return `cachedReferenceIndex`; otherwise build via `OmsiReferenceIndex.Build(workspace, GlobalConfigFileName, referenceCache)`, cache `(index, workspace.WriteCount)`, and return it.
   - Update `BuildReferenceIndex()` to delegate to `GetReferenceIndex()`.
2. In `OmsiMapSessionJunctions.cs:117-170` (`CutOut`):
   - Pass the already-built `references` into `SplitSpline(..., references)` and refresh `references` only if a tile actually changed rather than unconditionally passing `null`.
3. In `EditorShellBootstrap.cs`:
   - Trigger `session?.WarmUpReferenceIndex();` right after `MapGroundRenderer.Loaded` fires (so warmup never competes with initial ground loading).
   - In `DeleteSelectedSpline()` (`L3042-3085`): obtain `var references = session.GetReferenceIndex();` before the loop. For a multi-delete where all IDs are checked against blockers up front (ignoring references from other splines *also* in the deletion set if they are spline neighbours), pass `references` to `DeleteSpline` (updating only changed tiles in `referenceCache` so `GetReferenceIndex()` takes <5 ms per remaining tile instead of full-map rebuild).

- [ ] **Step 4: Run `OmsiRoadTests` and verify PASS**

Run: `dotnet test /tmp/mapforge-logic-tests/LogicTests.csproj --filter "FullyQualifiedName~OmsiRoadTests"`
Expected: All tests PASS.

---

### Task 5: Local Incremental `KeepChains` & Conditional Scoped `ReshapeTerrain`

**Files:**
- Modify: `Assets/_Project/Scripts/OMSI/OmsiMapSessionSplines.cs:120-166, 231-395, 854-1048, 1374-1467`
- Test: `Assets/_Project/Tests/Editor/OmsiRoadTests.cs`

**Interfaces:**
- Produces on `OmsiSplineChange`: `public bool AffectsTerrain { get; internal set; }`
- Produces in `OmsiMapSessionSplines.cs`:
  - `private static ChainState ChainsFor(OmsiMapSummary summary, IEnumerable<int> seedSplineIds)` (walks only connected components reachable from `seedSplineIds`)
  - `private void KeepChains(OmsiMapSummary summary, OmsiSplineChange change, ChainState before, IEnumerable<int> seedSplineIds = null)`
  - `ReshapeTerrainAround` skips tiles outside a 2-tile bounding margin of `targets`.

- [ ] **Step 1: Write failing tests verifying non-aligned splines skip `ReshapeTerrain` and incremental `KeepChains` matches full-map offsets**

Add to `Assets/_Project/Tests/Editor/OmsiRoadTests.cs`:

```csharp
[Test]
public void CreateRoadWithoutAlignTerrainSkipsTerrainReshapeOnCreateUndoRedo()
{
    var mapFolder = CreateMinimalMapWithTerrain();
    var workFolder = Path.Combine(Path.GetTempPath(), "mapforge-noalign-" + Guid.NewGuid().ToString("N"));
    try
    {
        var session = OmsiMapSession.OpenWorkspace(Path.Combine(mapFolder, "global.cfg"), workFolder);
        var summary = session.Read();
        var plan = OmsiRoadPlanner.PlanStraight(new OmsiMapPoint(20, 20), new OmsiMapPoint(80, 20), 0.0, 0.0, 25.0);
        var change = session.CreateRoad(summary, plan, @"Splines\test.sli", null, null, alignTerrain: false);

        Assert.IsFalse(change.AffectsTerrain);
        Assert.IsEmpty(change.TerrainTiles);

        session.Undo(summary, change);
        Assert.IsEmpty(change.TerrainTiles);

        session.Redo(summary, change);
        Assert.IsEmpty(change.TerrainTiles);
    }
    finally
    {
        if (Directory.Exists(mapFolder))
            Directory.Delete(mapFolder, true);
        if (Directory.Exists(workFolder))
            Directory.Delete(workFolder, true);
    }
}
```

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test /tmp/mapforge-logic-tests/LogicTests.csproj --filter "FullyQualifiedName~CreateRoadWithoutAlignTerrainSkipsTerrainReshapeOnCreateUndoRedo"`
Expected: FAIL (`AffectsTerrain` does not exist).

- [ ] **Step 3: Implement `AffectsTerrain`, scoped `ReshapeTerrainAround`, and local `ChainsFor` / `KeepChains`**

In `Assets/_Project/Scripts/OMSI/OmsiMapSessionSplines.cs`:
1. Add `public bool AffectsTerrain { get; internal set; }` to `OmsiSplineChange`.
2. Set `change.AffectsTerrain`:
   - `CreateRoad`: `change.AffectsTerrain = alignTerrain;` and only call `if (alignTerrain) ReshapeTerrain(summary, change);`.
   - `DeleteSpline`: `change.AffectsTerrain = shaped;` and keep `if (shaped) ReshapeTerrain(summary, change);`.
   - `SplitSpline` / `UpdateSplines` / `SetTerrainAlignment`: set `change.AffectsTerrain = true` only when any modified spline aligns terrain before or after; call `ReshapeTerrain` only if `change.AffectsTerrain`.
   - `Undo` / `Redo` (`L871`, `L892`): guard `if (change.AffectsTerrain) ReshapeTerrain(summary, change);` (otherwise `change.TerrainTiles.Clear();`).
3. In `ReshapeTerrainAround` (`L976-1048`):
   - Compute `targets` FIRST (`L1008-1012`). If `targets.Count == 0`, return immediately!
   - Compute min/max tile coordinates `(minTileX, maxTileX, minTileY, maxTileY)` of `targets`.
   - In the spline collection loop (`L986-1004`), skip any tile with `tile.X < minTileX - 1 || tile.X > maxTileX + 1 || tile.Y < minTileY - 1 || tile.Y > maxTileY + 1` (since splines/junctions more than 1 tile outside `targets` cannot reach `targets` within `reach`).
4. In `ChainsFor` / `KeepChains` (`L1374-1467`):
   - Build a helper `CollectAffectedChainSplines(OmsiMapSummary summary, IEnumerable<int> seedIds)` that BFS-walks `PreviousId`, `NextId`, and reverse-neighbour links starting from `seedIds` (the created/deleted/modified spline IDs plus their immediate neighbours' IDs), returning the small set of `(tile, spline)` pairs in those connected chains (typically 1–20 splines instead of 2,500!).
   - In `ChainsFor` and `KeepChains`, when `seedIds != null`, only compute `ChainStartOf` for splines in that local set and only inspect `tile.SplineAttachments` on tiles holding those splines! (`StoreChainOffsets` passes `seedIds: null` to keep full-map behavior.)

- [ ] **Step 4: Run `OmsiRoadTests` and `OmsiAttachmentTests` and verify PASS**

Run: `dotnet test /tmp/mapforge-logic-tests/LogicTests.csproj --filter "FullyQualifiedName~OmsiRoadTests|FullyQualifiedName~OmsiAttachmentTests"`
Expected: All tests PASS.

---

### Task 6: Tile-Spatial `OmsiJunctionCatalog.Check` / `CheckForTiles` & Retained Async `roadPorts`

**Files:**
- Modify: `Assets/_Project/Scripts/OMSI/OmsiJunctions.cs:208-360`
- Modify: `Assets/_Project/Scripts/UI/EditorShellBootstrap.cs:3591-3592, 3624-3705`
- Test: `Assets/_Project/Tests/Editor/OmsiJunctionTests.cs`

**Interfaces:**
- Produces on `OmsiJunctionCatalog`:
  - Spatial-bucketed `Check(OmsiMapSummary summary, IEnumerable<OmsiJunctionPort> ports, OmsiJunctionTolerances tolerances = null, IEnumerable<OmsiJunctionPort> others = null)` (exact same signature, O(P + S) via tile buckets).
  - `public static List<OmsiJunctionPortCheck> UpdateChecksForTiles(OmsiMapSummary summary, IReadOnlyList<OmsiJunctionPort> allPorts, IReadOnlyList<OmsiJunctionPortCheck> existingChecks, IEnumerable<OmsiTileSummary> changedTiles, OmsiJunctionTolerances tolerances = null)`

- [ ] **Step 1: Write failing test verifying `UpdateChecksForTiles` matches full `Check` across multi-tile maps**

Add to `Assets/_Project/Tests/Editor/OmsiJunctionTests.cs`:

```csharp
[Test]
public void UpdateChecksForTilesMatchesFullCheckAfterSplineEdit()
{
    var mapFolder = CreateTwoTileJunctionMap();
    try
    {
        var source = new OmsiFolderSource(mapFolder);
        var summary = OmsiMapReader.Read(source, "global.cfg");
        var catalog = new OmsiJunctionCatalog(Path.GetDirectoryName(Path.GetDirectoryName(mapFolder)));
        var ports = catalog.AllPorts(summary);
        var initial = OmsiJunctionCatalog.Check(summary, ports);

        // Remove spline on tile (0,0) in summary and compare incremental update against full check.
        summary.Tiles[0].Splines.Clear();
        var updated = OmsiJunctionCatalog.UpdateChecksForTiles(summary, ports, initial, new[] { summary.Tiles[0] });
        var full = OmsiJunctionCatalog.Check(summary, ports);

        Assert.AreEqual(full.Count, updated.Count);
        for (var i = 0; i < full.Count; i++)
        {
            Assert.AreSame(full[i].Port, updated[i].Port);
            Assert.AreEqual(full[i].State, updated[i].State);
            Assert.AreEqual(full[i].Message, updated[i].Message);
        }
    }
    finally
    {
        if (Directory.Exists(mapFolder))
            Directory.Delete(mapFolder, true);
    }
}
```

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test /tmp/mapforge-logic-tests/LogicTests.csproj --filter "FullyQualifiedName~UpdateChecksForTilesMatchesFullCheckAfterSplineEdit"`
Expected: FAIL (`UpdateChecksForTiles` not defined).

- [ ] **Step 3: Bucket spline ends & partner ports by tile in `OmsiJunctions.cs` and retain/warm up `roadPorts` in `EditorShellBootstrap.cs`**

1. In `OmsiJunctions.cs`:
   - In `Check(...)`:
     - Bucket all `ends` into `Dictionary<long, List<KeyValuePair<OmsiSplineEnd, OmsiMapPoint>>>` by `TileKey((int)Math.Floor(pos.X / size), (int)Math.Floor(pos.Y / size))`.
     - Bucket `others ?? ports` into `Dictionary<long, List<OmsiJunctionPort>>` by the same tile key.
     - For each `port`, compute `(portTileX, portTileY)` and iterate ONLY buckets in `[portTileX - 1 .. portTileX + 1] × [portTileY - 1 .. portTileY + 1]` (using squared distance before `Math.Sqrt`).
   - Add `UpdateChecksForTiles(...)`:
     - If `existingChecks == null || existingChecks.Count != allPorts.Count`, delegate to `Check(summary, allPorts, tolerances)`.
     - Build a `HashSet<long>` of tile keys within 1 tile of any tile in `changedTiles`.
     - Collect only `dirtyIndices` whose port lies in that set, run `Check(summary, dirtyPorts, tolerances, allPorts)`, and copy results into a cloned list at `dirtyIndices`.
2. In `EditorShellBootstrap.cs`:
   - Do **not** set `roadPorts = null; roadPortChecks = null;` inside `EndRoadTool()` (`L3667-3668`) — only clear them when opening/closing a map or changing objects (when objects change, mark `roadPortsStale = true` and rebuild asynchronously).
   - Start background warmup of `roadPorts` via `Task.Run(() => catalog.AllPorts(summarySnapshot))` after `MapGroundRenderer.Loaded` (or on `BeginRoadTool()` if not yet ready), polling completion cleanly in `Update()` and refreshing junction markers when ready — zero main-thread `.sco` stall when clicking the Road tool!
   - In `RefreshSplineViews(tiles, terrainTiles)`: if `roadPorts != null`, call `roadPortChecks = OmsiJunctionCatalog.UpdateChecksForTiles(currentSummary, roadPorts, roadPortChecks, tiles); RefreshJunctionMarkers();` instead of full `UpdateRoadPorts()`.

- [ ] **Step 4: Run `OmsiJunctionTests` and verify PASS**

Run: `dotnet test /tmp/mapforge-logic-tests/LogicTests.csproj --filter "FullyQualifiedName~OmsiJunctionTests"`
Expected: All tests PASS.

---

### Task 7: Incremental Per-Tile Terrain Holes (`BuildForTiles`) & Async `MapGroundRenderer.RefreshTerrainHoles`

**Files:**
- Modify: `Assets/_Project/Scripts/OMSI/OmsiTerrainHoles.cs:200-260`
- Modify: `Assets/_Project/Scripts/World/MapGroundRenderer.cs:230-260, 360-460, 855-895, 1208-1231`
- Test: `Assets/_Project/Tests/Editor/OmsiTerrainHolesTests.cs`

**Interfaces:**
- Produces on `OmsiTerrainHoleCatalog`:
  - `public Dictionary<long, OmsiTerrainHoleMask> BuildForTiles(IEnumerable<OmsiHolePlacement> placements, IEnumerable<KeyValuePair<long, OmsiSplineRecord>> splines, OmsiSplineProfileCatalog profiles, ISet<long> targetTiles, double tileSize)`
- Produces on `MapGroundRenderer`:
  - `public void RefreshTerrainHoles(OmsiMapSummary summary, IEnumerable<OmsiTileSummary> changedTiles = null)`
  - `public void FlushPendingUpdates()` (waits synchronously for any active background hole/spline tasks and applies them on the main thread)

- [ ] **Step 1: Write failing test verifying `BuildForTiles` produces byte-identical masks to full `Build` for target tiles**

Add to `Assets/_Project/Tests/Editor/OmsiTerrainHolesTests.cs`:

```csharp
[Test]
public void BuildForTilesMatchesFullBuildByteForByteOnTargetTiles()
{
    var root = CreateHoleFixtureInstallation();
    try
    {
        var catalog = new OmsiTerrainHoleCatalog(root);
        var profiles = new OmsiSplineProfileCatalog(root);
        var available = new HashSet<long>
        {
            OmsiTerrainHoleCatalog.TileKey(0, 0),
            OmsiTerrainHoleCatalog.TileKey(1, 0),
            OmsiTerrainHoleCatalog.TileKey(5, 5)
        };
        var splines = new List<KeyValuePair<long, OmsiSplineRecord>>
        {
            new KeyValuePair<long, OmsiSplineRecord>(OmsiTerrainHoleCatalog.TileKey(0, 0), MakeAlignedSpline(1, 290, 150, 90, 25)),
            new KeyValuePair<long, OmsiSplineRecord>(OmsiTerrainHoleCatalog.TileKey(5, 5), MakeAlignedSpline(2, 100, 100, 0, 30))
        };
        var full = catalog.Build(Array.Empty<OmsiHolePlacement>(), splines, profiles, available, 300.0);

        var targets = new HashSet<long> { OmsiTerrainHoleCatalog.TileKey(0, 0), OmsiTerrainHoleCatalog.TileKey(1, 0) };
        var partial = catalog.BuildForTiles(Array.Empty<OmsiHolePlacement>(), splines, profiles, targets, 300.0);

        Assert.IsFalse(partial.ContainsKey(OmsiTerrainHoleCatalog.TileKey(5, 5)));
        foreach (var key in targets)
        {
            Assert.AreEqual(full.ContainsKey(key), partial.ContainsKey(key));
            if (full.TryGetValue(key, out var expected))
                CollectionAssert.AreEqual(expected.Pixels, partial[key].Pixels);
        }
    }
    finally
    {
        if (Directory.Exists(root))
            Directory.Delete(root, true);
    }
}
```

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test /tmp/mapforge-logic-tests/LogicTests.csproj --filter "FullyQualifiedName~BuildForTilesMatchesFullBuildByteForByteOnTargetTiles"`
Expected: FAIL (`BuildForTiles` not defined).

- [ ] **Step 3: Implement `BuildForTiles` and per-tile async `MapGroundRenderer.RefreshTerrainHoles`**

1. In `OmsiTerrainHoles.cs`:
   - Add `BuildForTiles(..., ISet<long> targetTiles, double tileSize)`:
     - Build `neighborhood = new HashSet<long>()` containing every `(tx + dx, ty + dy)` for `dx, dy ∈ [-1, 1]` around each key in `targetTiles`.
     - Filter `placements` to `neighborhood.Contains(TileKey(p.TileX, p.TileY))` and `splines` to `neighborhood.Contains(pair.Key)`.
     - Call the existing triangle rasterization + `Shrink` + aligned-spline pass using `targetTiles` as `availableTiles` so pixels are only allocated, rasterized, and shrunk for `targetTiles`!
2. In `MapGroundRenderer.cs`:
   - Replace single `holes.Signature` with `Dictionary<long, string> TileSignatures` (keyed by tile key, capturing objects & hole/aligned splines in that tile's 3×3 neighborhood).
   - Add background hole refresh state:
     ```csharp
     private Task<HoleRefreshResult> holeRefreshTask;
     private int holeRefreshGeneration;
     private HashSet<long> pendingHoleTiles;
     ```
   - In `RefreshTerrainHoles(OmsiMapSummary summary, IEnumerable<OmsiTileSummary> changedTiles = null)`:
     - Determine candidate tile keys: if `changedTiles != null`, expand each changed tile to its 3×3 neighborhood intersected with `holes.Tiles`; otherwise all `holes.Tiles`.
     - Compute per-tile signature for each candidate tile using only objects/splines in its 3×3 neighborhood (pre-indexed by tile key). Collect `dirtyTiles` whose signature changed.
     - If `dirtyTiles.Count == 0`, return immediately (sub-millisecond).
     - Update `holes.TileSignatures[key]` for `dirtyTiles`, increment `holeRefreshGeneration`, snapshot placements & splines in the 3×3 neighborhood of `dirtyTiles`, and start `holeRefreshTask = Task.Run(() => new HoleRefreshResult { Generation = gen, TargetTiles = dirtyTiles, Masks = holes.Catalog.BuildForTiles(...) })`.
   - In `Update()`: when `holeRefreshTask != null && holeRefreshTask.IsCompleted`, apply `ApplyHoles` only for `result.TargetTiles` if `result.Generation == holeRefreshGeneration`.
   - Add `public void FlushPendingUpdates()` that waits synchronously for `holeRefreshTask` (and `splineRefreshTask` from Task 8) and applies their results immediately on the main thread.

- [ ] **Step 4: Run `OmsiTerrainHolesTests` and verify PASS**

Run: `dotnet test /tmp/mapforge-logic-tests/LogicTests.csproj --filter "FullyQualifiedName~OmsiTerrainHolesTests"`
Expected: All tests PASS.

---

### Task 8: Cached & Async-Fallback `MapGroundRenderer.RefreshSplines`, Upload Budgeting & `FlushPendingUpdates`

**Files:**
- Modify: `Assets/_Project/Scripts/World/MapGroundRenderer.cs:319-340, 589-670, 855-895, 1125-1205, 1344-1399, 1845-1895`
- Modify: `Assets/_Project/Scripts/UI/EditorShellBootstrap.cs:2523, 3573-3622`
- Modify: `Assets/_Project/Scripts/UI/EditorShellBenchmark.cs` (wait on `groundRenderer.FlushPendingUpdates()` before capturing screenshots/timings)

**Interfaces:**
- Consumes: Shared `OmsiSplineProfileCatalog` from Task 3, `FlushPendingUpdates()` from Task 7.
- Produces:
  - `MapGroundRenderer.Load(..., OmsiSplineProfileCatalog sharedProfiles = null)`
  - Zero-disk-read fast path in `RefreshSplines(tiles)` when all profiles & materials are cached, with coalesced background fallback when any profile or texture is uncached.
  - Per-texture time budget check in `ContinueBuild()` during initial load.

- [ ] **Step 1: Add `sharedProfiles` parameter and skip redundant `ReadSplineTexture` in `MapGroundRenderer.cs`**

1. In `MapGroundRenderer.Load(...)`: accept optional `OmsiSplineProfileCatalog sharedProfiles = null`, assign `refreshProfiles = sharedProfiles ?? new OmsiSplineProfileCatalog(installationRoot)`, and pass `refreshProfiles` into `Read(...)` so `holes.Profiles` and `refreshProfiles` are the **exact same instance**!
2. Update `AddSplines(...)` signature to accept `ISet<string> existingMaterialKeys = null`:
   ```csharp
   if ((existingMaterialKeys == null || !existingMaterialKeys.Contains(key)) && !data.SplineTextures.ContainsKey(key))
       data.SplineTextures[key] = ReadSplineTexture(installationRoot, texture, data.Problems);
   ```
3. In `RefreshSplines(IEnumerable<OmsiTileSummary> tiles)`:
   - Check whether all splines in `tiles` have cached profiles (`refreshProfiles.TryGetCached(spline.AssetPath, out var profile)`) AND all textures of those profiles already exist in `splineMaterials`.
   - **Fast synchronous path (all cached)**: build `TileData` using `existingMaterialKeys: splineMaterials.Keys` (zero disk I/O, zero image decode!) and swap meshes immediately (~1–3 ms).
   - **Async fallback path (uncached profile or new spline texture)**: increment `splineRefreshGeneration`, snapshot `(tile, tile.Splines.ToArray())`, run `AddSplines` + `ReadSplineTexture` on `Task.Run(...)`, and in `Update()` swap only those tiles' spline meshes + materials when ready!
   - Update `FlushPendingUpdates()` to also complete and apply `splineRefreshTask`.
4. In `ContinueBuild()` (`L1344-1370`):
   - Track `(pendingTile, pendingBatch)` so if uploading a large spline texture in `BuildTile` exhausts `UploadBudgetMilliseconds`, remaining batches of that tile resume on the next frame instead of stalling 50–130 ms in one frame.
5. Wire `EditorShellBootstrap` to pass the shared `RoadProfiles()` catalog into `groundRenderer.Load(...)` and `session.SetSharedSplineProfiles(...)`, and call `groundRenderer?.FlushPendingUpdates()` right before headless `-screenshot` capture and benchmark probes.

- [ ] **Step 2: Verify compilation & EditMode tests**

Run: Unity EditMode tests (or compile check). Verify `MapGroundRenderer` builds cleanly with zero warnings.

---

### Task 9: Batched Refreshes (Undo/Redo & Multi-Step Placement), Incremental 2D/3D Canvas, Scoped Object Rows & Profiler Scopes

**Files:**
- Modify: `Assets/_Project/Scripts/Core/PerformanceProfiler.cs:9-130`
- Modify: `Assets/_Project/Scripts/UI/MapCanvasElement.cs:1265-1277, 3364-3400`
- Modify: `Assets/_Project/Scripts/World/MapObjectRendererPlacements.cs:189-230, 404-495`
- Modify: `Assets/_Project/Scripts/UI/EditorShellBootstrap.cs:3573-3622, 4190-4210, 5060-5230, 5789-5853, 7198-7340`
- Test: `Assets/_Project/Tests/Editor/PerformanceProfilerTests.cs`

**Interfaces:**
- Produces:
  - `ProfilerScopeId`: `SplinePlace`, `SplineRefreshCanvas`, `SplineRefreshMeshes`, `SplineRefreshHoles`, `SplineRefreshPorts`.
  - `MapCanvasElement.RefreshSplines(IReadOnlyList<OmsiTileSummary> changedTiles)` (incremental 2D polylines + 3D ribbons update for changed tiles only).
  - `MapObjectRenderer.RefreshPlacements(IReadOnlyList<OmsiTileSummary> changedSplineTiles = null)` (skips full-map `LayRows()` when no tile in `changedSplineTiles` has attachments or is linked to attachments).

- [ ] **Step 1: Add profiler scopes and update `PerformanceProfilerTests`**

Add `SplinePlace`, `SplineRefreshCanvas`, `SplineRefreshMeshes`, `SplineRefreshHoles`, `SplineRefreshPorts` to `ProfilerScopeId` and `ProfilerScopeMetadata.BuildInfos()` in `Assets/_Project/Scripts/Core/PerformanceProfiler.cs`.
Run: `dotnet test /tmp/mapforge-logic-tests/LogicTests.csproj --filter "FullyQualifiedName~PerformanceProfilerTests"`
Expected: PASS.

- [ ] **Step 2: Implement incremental `MapCanvasElement.RefreshSplines(IReadOnlyList<OmsiTileSummary> changedTiles)`**

In `Assets/_Project/Scripts/UI/MapCanvasElement.cs`:
- Keep existing parameterless `RefreshSplines()` for full resets, and add:
```csharp
public void RefreshSplines(IReadOnlyList<OmsiTileSummary> changedTiles)
{
    if (changedTiles == null || summary == null)
    {
        RefreshSplines();
        return;
    }
    var changedSet = new HashSet<OmsiTileSummary>(changedTiles);
    if (changedSet.Count == 0)
        return;

    for (var i = splines.Count - 1; i >= 0; i--)
    {
        if (!changedSet.Contains(splines[i].Tile))
            continue;
        splineByRecord.Remove(splines[i].Record);
        splines.RemoveAt(i);
    }
    foreach (var tile in changedSet)
        foreach (var spline in tile.Splines)
            AddSplinePath(tile, spline);

    if (splineRibbons != null)
    {
        splineRibbons.RemoveAll(entry => changedSet.Contains(entry.Tile));
        foreach (var tile in changedSet)
            foreach (var spline in tile.Splines)
                if (splineByRecord.TryGetValue(spline, out var path))
                    AddSplineRibbon(path);
    }
    MarkDirtyRepaint();
}
```
(Extract `AddSplineRibbon(SplinePath path)` from `SplineRibbons()` so both full and incremental ribbon builds share one helper.)

- [ ] **Step 3: Scope `MapObjectRendererPlacements` spline-row refresh**

In `Assets/_Project/Scripts/World/MapObjectRenderer.cs` & `MapObjectRendererPlacements.cs`:
- Add `public void RefreshPlacementsForSplineTiles(IReadOnlyList<OmsiTileSummary> changedTiles)`:
  - If `rowsByTile == null`, fall back to `RefreshPlacements()`.
  - Check whether any tile in `changedTiles` currently has `tile.SplineAttachments.Count > 0` OR exists in `rowsByTile` with `Count > 0` (or shares a spline neighbour in a tile with attachments).
  - If **none** do, return immediately without setting `recordsDirty = true` (zero row layout cost on ordinary road edits!).
  - Otherwise, call `RefreshPlacements()`.

- [ ] **Step 4: Batch `StepHistory` / `ApplyStep` and multi-step road placement in `EditorShellBootstrap.cs`**

1. In `StepHistory` (`L7198-7242`) and `ApplyStep` (`L7306-7335`):
   - Introduce a small private struct/class `SplineBatchRefresh` (`List<OmsiTileSummary> Tiles`, `List<OmsiTileSummary> TerrainTiles`, `HashSet<OmsiTileSummary> SeenTiles`, `HashSet<OmsiTileSummary> SeenTerrainTiles`, `bool HasChanges`).
   - Pass `SplineBatchRefresh` down through `ApplyStep` / `ApplyUnit`. Instead of calling `RefreshSplineViews(step.SplineChange)` at `L7330`, accumulate `step.SplineChange.Tiles` and `step.SplineChange.TerrainTiles` into the batch!
   - Right after `ApplyStep` finishes in `StepHistory`, if `splineBatch.HasChanges`, call `RefreshSplineViews(splineBatch.Tiles, splineBatch.TerrainTiles)` **once**.
   - Pass `bool splinesAlreadyRefreshed = splineBatch.HasChanges` into `RefreshAfterChange(touched, splinesAlreadyRefreshed)` so `RefreshAfterChange` skips duplicate `RefreshTerrainHoles` / `RefreshPlacements` / `mapCanvas.Refresh` when `touched.Count == 0` and only spline steps ran!
2. In `BuildRoadClick` (`L5068-5100`), `BuildCorner` (`L5119-5145`), `BuildParallels` (`L5173-5220`), and `InsertGeneratedJunction` (`L4158-4207`):
   - Collect all `OmsiSplineChange` tiles & terrain tiles across the cut / main road / parallel roads / junction steps and call `RefreshSplineViews(allChangedTiles, allChangedTerrainTiles)` **once** at the end of the click (keeping `using var placeScope = PerformanceProfiler.Active.Scope(ProfilerScopeId.SplinePlace)` around placement).
3. Inside `RefreshSplineViews(tiles, terrainTiles)` (`L3573-3622`):
   - Wrap sub-steps in `SplineRefreshCanvas`, `SplineRefreshMeshes`, `SplineRefreshHoles`, `SplineRefreshPorts`.
   - Call `mapCanvas?.RefreshSplines(tiles);` (incremental!).
   - Call `objectRenderer?.RefreshPlacementsForSplineTiles(tiles);` (scoped!).
   - Call `groundRenderer?.RefreshTerrainHoles(currentSummary, tiles);` (incremental per-tile async!).
   - Update only touched `roadPortChecks` via `OmsiJunctionCatalog.UpdateChecksForTiles(...)` instead of full `UpdateRoadPorts()`.

- [ ] **Step 5: Verify compilation & run EditMode tests**

Run EditMode tests (`PerformanceProfilerTests`, `StepGroupTests`, `OmsiRoadTests`).
Expected: All PASS.

---

### Task 10: Off-Main-Thread `RoadToolPanel` Previews (`OmsiPng` RGBA32) & Shared Profile Catalog

**Files:**
- Modify: `Assets/_Project/Scripts/OMSI/OmsiPng.cs:76-220`
- Modify: `Assets/_Project/Scripts/UI/RoadToolPanel.cs:658-702, 948-1141`
- Modify: `Assets/_Project/Scripts/UI/EditorShellBootstrap.cs:3759-3773`
- Test: `Assets/_Project/Tests/Editor/OmsiImageTests.cs`

**Interfaces:**
- Produces on `OmsiPng`:
  - `public static byte[] EncodeRgba32(int width, int height, byte[] rgbaTopDown)`
  - `public static bool TryDecodeRgba32(byte[] png, out int width, out int height, out byte[] rgbaTopDown)`
- Produces on `RoadToolPanel`:
  - `public void SetSharedProfiles(OmsiSplineProfileCatalog sharedCatalog)`
  - 100% off-main-thread preview cache read/decode/render/encode/write + capped 6 texture uploads per `TakePreviews()` tick.

- [ ] **Step 1: Write failing round-trip test for `OmsiPng.EncodeRgba32` / `TryDecodeRgba32`**

Add to `Assets/_Project/Tests/Editor/OmsiImageTests.cs`:

```csharp
[Test]
public void PngRgba32RoundTripsExactPixels()
{
    var pixels = new byte[4 * 3 * 4];
    for (var i = 0; i < pixels.Length; i++)
        pixels[i] = (byte)((i * 37 + 13) & 255);

    var png = OmsiPng.EncodeRgba32(4, 3, pixels);
    Assert.IsTrue(OmsiPng.TryDecodeRgba32(png, out var width, out var height, out var decoded));
    Assert.AreEqual(4, width);
    Assert.AreEqual(3, height);
    CollectionAssert.AreEqual(pixels, decoded);
}
```

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test /tmp/mapforge-logic-tests/LogicTests.csproj --filter "FullyQualifiedName~PngRgba32RoundTripsExactPixels"`
Expected: FAIL (`EncodeRgba32` / `TryDecodeRgba32` not found).

- [ ] **Step 3: Implement `OmsiPng.EncodeRgba32`/`TryDecodeRgba32` and refactor `RoadToolPanel` preview worker**

1. In `Assets/_Project/Scripts/OMSI/OmsiPng.cs`:
   - Add `EncodeRgba32(int width, int height, byte[] rgbaTopDown)` using PNG color type `6` (RGBA), bit depth `8`, filter `0` per row, reusing `WriteChunk` and `Compress` (zlib) already in `OmsiPng.cs`.
   - Add `TryDecodeRgba32(byte[] png, out int width, out int height, out byte[] rgbaTopDown)` handling color type `6` (8-bit RGBA, all 5 standard PNG scanline filters via existing `Unfilter` helper in `OmsiPng.cs`), returning `false` on corrupt or non-RGBA files.
2. In `Assets/_Project/Scripts/UI/RoadToolPanel.cs`:
   - Add `private const int MaxPreviewUploadsPerTick = 6;` and `private OmsiSplineProfileCatalog sharedProfiles;` + `public void SetSharedProfiles(OmsiSplineProfileCatalog catalog)`.
   - In `StartSorting()` and `DrawPreviews()`: reuse `sharedProfiles ?? new OmsiSplineProfileCatalog(root)` instead of re-parsing `.sli` files from scratch.
   - In `RequestPreview(string path)`: remove synchronous `LoadStoredPreview(path)` from main thread completely! Simply enqueue `path` onto `previewQueue` and start `previewWorker`.
   - In `DrawPreviews(string root)` (worker thread):
     1. Compute `cacheFile = PreviewFile(root, path, persistentDataPath)` (captured on main thread before spawning worker — never touch `Application.persistentDataPath` from a worker thread!).
     2. If `cacheFile != null && File.Exists(cacheFile)`, try `OmsiPng.TryDecodeRgba32(File.ReadAllBytes(cacheFile), out var w, out var h, out var cachedPixels)` (matching `PreviewWidth`/`PreviewHeight`). If hit, flip bottom-up into `flipped` bytes and enqueue into `previewsDone`!
     3. On cache miss, render via `OmsiSplineThumbnail.Render(...)`, encode & save PNG to `cacheFile` via `OmsiPng.EncodeRgba32` on the **worker thread**, flip bottom-up, and enqueue into `previewsDone`.
   - In `TakePreviews()` (main thread): dequeue at most `MaxPreviewUploadsPerTick` (6) items per 50–100 ms tick, create `Texture2D`, call `LoadRawTextureData(flipped)` + `Apply(false, true)`, and bind to `tileByPath[path]` — zero PNG encode/decode and zero file I/O on the main thread!
3. In `EditorShellBootstrap.cs:3759-3773` (`UpdateRoadProfiles`): pass `roadPanel.SetSharedProfiles(RoadProfiles());`.

- [ ] **Step 4: Run `OmsiImageTests` and verify PASS**

Run: `dotnet test /tmp/mapforge-logic-tests/LogicTests.csproj --filter "FullyQualifiedName~OmsiImageTests"`
Expected: All tests PASS.

---

## Phase 2: Pagination, Collapsible Side Folder Selector & Recent Items

### Task 11: `CatalogPagination` Pure Model & Unit Tests

**Files:**
- Create: `Assets/_Project/Scripts/Core/CatalogPagination.cs` (+ `.meta`)
- Create: `Assets/_Project/Tests/Editor/CatalogPaginationTests.cs` (+ `.meta`)

**Interfaces:**
- Produces in `OmsiMapEditor.Core`:
  - `public readonly struct CatalogPageState` (`TotalItems`, `PageSize`, `TotalPages`, `CurrentPage`, `StartIndex`, `Count`, `FirstItemNumber`, `LastItemNumber`)
  - `public readonly struct CatalogPageSlot` (`bool IsEllipsis`, `int PageNumber`, `static CatalogPageSlot Page(int number)`, `static CatalogPageSlot Ellipsis`)
  - `public static class CatalogPagination`:
    - `public static readonly int[] PageSizes = { 24, 48, 96 };`
    - `public const int DefaultPageSize = 48;`
    - `public static int NormalizePageSize(int requested)`
    - `public static CatalogPageState Compute(int totalItems, int requestedPage, int pageSize)`
    - `public static List<CatalogPageSlot> PageSlots(int currentPage, int totalPages)`

- [ ] **Step 1: Write failing unit tests in `Assets/_Project/Tests/Editor/CatalogPaginationTests.cs`**

```csharp
using System.Linq;
using NUnit.Framework;
using OmsiMapEditor.Core;

namespace OmsiMapEditor.Tests
{
    public sealed class CatalogPaginationTests
    {
        [Test]
        public void ComputeHandlesEmptyAndExactMultiplesAndClampsOutOfRangePages()
        {
            var empty = CatalogPagination.Compute(0, 3, 48);
            Assert.AreEqual(1, empty.TotalPages);
            Assert.AreEqual(1, empty.CurrentPage);
            Assert.AreEqual(0, empty.StartIndex);
            Assert.AreEqual(0, empty.Count);
            Assert.AreEqual(0, empty.FirstItemNumber);
            Assert.AreEqual(0, empty.LastItemNumber);

            var exact = CatalogPagination.Compute(96, 2, 48);
            Assert.AreEqual(2, exact.TotalPages);
            Assert.AreEqual(2, exact.CurrentPage);
            Assert.AreEqual(48, exact.StartIndex);
            Assert.AreEqual(48, exact.Count);
            Assert.AreEqual(49, exact.FirstItemNumber);
            Assert.AreEqual(96, exact.LastItemNumber);

            var clampedHigh = CatalogPagination.Compute(100, 99, 48);
            Assert.AreEqual(3, clampedHigh.TotalPages);
            Assert.AreEqual(3, clampedHigh.CurrentPage);
            Assert.AreEqual(96, clampedHigh.StartIndex);
            Assert.AreEqual(4, clampedHigh.Count);

            var clampedLow = CatalogPagination.Compute(100, 0, 48);
            Assert.AreEqual(1, clampedLow.CurrentPage);
        }

        [Test]
        public void PageSlotsProduceCompactEllipsesAtMostSevenSlots()
        {
            var small = CatalogPagination.PageSlots(2, 5);
            CollectionAssert.AreEqual(new[] { "1", "2", "3", "4", "5" }, small.Select(Format));

            var nearStart = CatalogPagination.PageSlots(2, 20);
            CollectionAssert.AreEqual(new[] { "1", "2", "3", "...", "20" }, nearStart.Select(Format));

            var middle = CatalogPagination.PageSlots(10, 20);
            CollectionAssert.AreEqual(new[] { "1", "...", "9", "10", "11", "...", "20" }, middle.Select(Format));
            Assert.LessOrEqual(middle.Count, 7);

            var nearEnd = CatalogPagination.PageSlots(19, 20);
            CollectionAssert.AreEqual(new[] { "1", "...", "18", "19", "20" }, nearEnd.Select(Format));
        }

        [Test]
        public void NormalizePageSizeSnapsUnknownValuesToDefault48()
        {
            Assert.AreEqual(24, CatalogPagination.NormalizePageSize(24));
            Assert.AreEqual(48, CatalogPagination.NormalizePageSize(48));
            Assert.AreEqual(96, CatalogPagination.NormalizePageSize(96));
            Assert.AreEqual(48, CatalogPagination.NormalizePageSize(120));
            Assert.AreEqual(48, CatalogPagination.NormalizePageSize(-1));
        }

        private static string Format(CatalogPageSlot slot)
        {
            return slot.IsEllipsis ? "..." : slot.PageNumber.ToString();
        }
    }
}
```

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test /tmp/mapforge-logic-tests/LogicTests.csproj --filter "FullyQualifiedName~CatalogPaginationTests"`
Expected: FAIL (`CatalogPagination` does not exist).

- [ ] **Step 3: Implement `Assets/_Project/Scripts/Core/CatalogPagination.cs`**

```csharp
using System;
using System.Collections.Generic;

namespace OmsiMapEditor.Core
{
    public readonly struct CatalogPageState
    {
        public CatalogPageState(int totalItems, int pageSize, int totalPages, int currentPage, int startIndex, int count)
        {
            TotalItems = totalItems;
            PageSize = pageSize;
            TotalPages = totalPages;
            CurrentPage = currentPage;
            StartIndex = startIndex;
            Count = count;
        }

        public int TotalItems { get; }
        public int PageSize { get; }
        public int TotalPages { get; }
        public int CurrentPage { get; }
        public int StartIndex { get; }
        public int Count { get; }
        public int FirstItemNumber => Count > 0 ? StartIndex + 1 : 0;
        public int LastItemNumber => Count > 0 ? StartIndex + Count : 0;
    }

    public readonly struct CatalogPageSlot
    {
        private CatalogPageSlot(bool isEllipsis, int pageNumber)
        {
            IsEllipsis = isEllipsis;
            PageNumber = pageNumber;
        }

        public bool IsEllipsis { get; }
        public int PageNumber { get; }

        public static CatalogPageSlot Ellipsis => new CatalogPageSlot(true, 0);

        public static CatalogPageSlot Page(int number)
        {
            return new CatalogPageSlot(false, number);
        }
    }

    public static class CatalogPagination
    {
        public static readonly int[] PageSizes = { 24, 48, 96 };
        public const int DefaultPageSize = 48;

        public static int NormalizePageSize(int requested)
        {
            foreach (var size in PageSizes)
                if (size == requested)
                    return size;
            return DefaultPageSize;
        }

        public static CatalogPageState Compute(int totalItems, int requestedPage, int pageSize)
        {
            var safeTotal = Math.Max(0, totalItems);
            var safeSize = Math.Max(1, pageSize);
            var totalPages = safeTotal == 0 ? 1 : (safeTotal + safeSize - 1) / safeSize;
            var currentPage = Math.Max(1, Math.Min(totalPages, requestedPage));
            var start = (currentPage - 1) * safeSize;
            var count = Math.Min(safeSize, Math.Max(0, safeTotal - start));
            return new CatalogPageState(safeTotal, safeSize, totalPages, currentPage, start, count);
        }

        public static List<CatalogPageSlot> PageSlots(int currentPage, int totalPages)
        {
            var result = new List<CatalogPageSlot>();
            if (totalPages <= 0)
                return result;
            var clamped = Math.Max(1, Math.Min(totalPages, currentPage));
            if (totalPages <= 7)
            {
                for (var page = 1; page <= totalPages; page++)
                    result.Add(CatalogPageSlot.Page(page));
                return result;
            }

            result.Add(CatalogPageSlot.Page(1));
            var windowStart = Math.Max(2, clamped - 1);
            var windowEnd = Math.Min(totalPages - 1, clamped + 1);
            if (windowStart > 2)
                result.Add(CatalogPageSlot.Ellipsis);
            for (var page = windowStart; page <= windowEnd; page++)
                result.Add(CatalogPageSlot.Page(page));
            if (windowEnd < totalPages - 1)
                result.Add(CatalogPageSlot.Ellipsis);
            result.Add(CatalogPageSlot.Page(totalPages));
            return result;
        }
    }
}
```
Create matching `.meta` files for both `.cs` files.

- [ ] **Step 4: Run `CatalogPaginationTests` and verify PASS**

Run: `dotnet test /tmp/mapforge-logic-tests/LogicTests.csproj --filter "FullyQualifiedName~CatalogPaginationTests"`
Expected: All tests PASS.

---

### Task 12: `CatalogFolderTree` Pure Model & Unit Tests

**Files:**
- Create: `Assets/_Project/Scripts/Core/CatalogFolderTree.cs` (+ `.meta`)
- Create: `Assets/_Project/Tests/Editor/CatalogFolderTreeTests.cs` (+ `.meta`)

**Interfaces:**
- Produces in `OmsiMapEditor.Core`:
  - `public sealed class CatalogFolderNode`: `Path`, `Name`, `Depth`, `ItemCount`, `IsBaseGame`, `IsMarkedDlc`, `IReadOnlyList<CatalogFolderNode> Children`, `bool HasChildren`
  - `public sealed class CatalogFolderTree`:
    - `public string RootFolder { get; }`
    - `public int TotalItemCount { get; }`
    - `public IReadOnlyList<CatalogFolderNode> Roots { get; }`
    - `public static CatalogFolderTree Build(string rootFolder, IEnumerable<string> assetPaths, Func<string, bool> isBaseGame = null, Func<string, bool> isMarkedDlc = null, string ensureSelectedFolder = null)`
    - `public List<CatalogFolderNode> FlattenVisible(IReadOnlyCollection<string> expandedPaths)`
    - `public static bool ContainsPath(string rootFolder, string selectedFolder, string assetPath)`
    - `public static string DisplayName(string folderPath)`

- [ ] **Step 1: Write failing unit tests in `Assets/_Project/Tests/Editor/CatalogFolderTreeTests.cs`**

```csharp
using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OmsiMapEditor.Core;

namespace OmsiMapEditor.Tests
{
    public sealed class CatalogFolderTreeTests
    {
        [Test]
        public void BuildComputesRecursiveCountsSortingAndVisibleFlattening()
        {
            var paths = new[]
            {
                @"Splines\Marcel\str_2spur.sli",
                @"Splines\Marcel\Sub\str_narrow.sli",
                @"Splines\AddonA\highway.sli",
                @"Splines\root_spline.sli"
            };

            var tree = CatalogFolderTree.Build("Splines", paths);
            Assert.AreEqual(4, tree.TotalItemCount);
            CollectionAssert.AreEqual(new[] { "AddonA", "Marcel" }, tree.Roots.Select(n => n.Name).ToArray());
            Assert.AreEqual(1, tree.Roots[0].ItemCount);
            Assert.AreEqual(2, tree.Roots[1].ItemCount);
            Assert.AreEqual(1, tree.Roots[1].Children.Count);
            Assert.AreEqual("Sub", tree.Roots[1].Children[0].Name);
            Assert.AreEqual(1, tree.Roots[1].Children[0].ItemCount);

            var collapsed = tree.FlattenVisible(Array.Empty<string>());
            CollectionAssert.AreEqual(new[] { "AddonA", "Marcel" }, collapsed.Select(n => n.Name).ToArray());

            var expanded = tree.FlattenVisible(new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"Splines\Marcel" });
            CollectionAssert.AreEqual(new[] { "AddonA", "Marcel", "Sub" }, expanded.Select(n => n.Name).ToArray());
            Assert.AreEqual(1, expanded[2].Depth);
        }

        [Test]
        public void ContainsPathMatchesSubtreeRecursivelyWithMixedSeparators()
        {
            Assert.IsTrue(CatalogFolderTree.ContainsPath("Sceneryobjects", null, @"Sceneryobjects\Buildings\house.sco"));
            Assert.IsTrue(CatalogFolderTree.ContainsPath("Sceneryobjects", "Sceneryobjects", @"Sceneryobjects\Buildings\house.sco"));
            Assert.IsTrue(CatalogFolderTree.ContainsPath("Sceneryobjects", @"Sceneryobjects\Buildings", @"Sceneryobjects/Buildings/Sub/house.sco"));
            Assert.IsFalse(CatalogFolderTree.ContainsPath("Sceneryobjects", @"Sceneryobjects\Build", @"Sceneryobjects\Buildings\house.sco"));
            Assert.IsFalse(CatalogFolderTree.ContainsPath("Sceneryobjects", @"Sceneryobjects\Trees", @"Sceneryobjects\Buildings\house.sco"));
        }

        [Test]
        public void EnsureSelectedFolderKeepsEmptySelectionVisible()
        {
            var tree = CatalogFolderTree.Build("Splines", new[] { @"Splines\A\road.sli" }, ensureSelectedFolder: @"Splines\B\Empty");
            CollectionAssert.AreEqual(new[] { "A", "B" }, tree.Roots.Select(n => n.Name).ToArray());
            Assert.AreEqual(0, tree.Roots[1].ItemCount);
            Assert.AreEqual("Empty", tree.Roots[1].Children[0].Name);
        }
    }
}
```

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test /tmp/mapforge-logic-tests/LogicTests.csproj --filter "FullyQualifiedName~CatalogFolderTreeTests"`
Expected: FAIL (`CatalogFolderTree` does not exist).

- [ ] **Step 3: Implement `Assets/_Project/Scripts/Core/CatalogFolderTree.cs`**

Implement `CatalogFolderNode` and `CatalogFolderTree`:
- Normalize path separators (`\` and `/` → `Path.DirectorySeparatorChar`).
- Strip `rootFolder + sep` prefix; walk each intermediate directory segment before the filename, incrementing `ItemCount` on every ancestor node (recursive counts!).
- Track `hasNonBaseGame` per node when `isBaseGame != null`, setting `IsBaseGame = !hasNonBaseGame && ItemCount > 0`, and `IsMarkedDlc = !IsBaseGame && isMarkedDlc != null && isMarkedDlc(node.Path)`.
- If `ensureSelectedFolder` is a non-root path under `rootFolder` not already present, insert 0-count nodes along its segments so an active filter never vanishes when switching tabs.
- Sort children at every level using `StringComparer.OrdinalIgnoreCase`.
- `FlattenVisible(expandedPaths)` performs DFS, descending into `node.Children` only when `expandedPaths` contains `node.Path` (case-insensitive).
- `ContainsPath(rootFolder, selectedFolder, assetPath)`: returns `true` if `selectedFolder` is null/empty or equals `rootFolder` (case-insensitive); otherwise checks normalized `assetPath.StartsWith(normalizedSelected + sep, StringComparison.OrdinalIgnoreCase)`.

- [ ] **Step 4: Run `CatalogFolderTreeTests` and verify PASS**

Run: `dotnet test /tmp/mapforge-logic-tests/LogicTests.csproj --filter "FullyQualifiedName~CatalogFolderTreeTests"`
Expected: All tests PASS.

---

### Task 13: `RecentAssetStore` Pure Model & Unit Tests

**Files:**
- Create: `Assets/_Project/Scripts/Core/RecentAssetStore.cs` (+ `.meta`)
- Create: `Assets/_Project/Tests/Editor/RecentAssetStoreTests.cs` (+ `.meta`)

**Interfaces:**
- Produces in `OmsiMapEditor.Core`:
  - `public sealed class RecentAssetStore`:
    - `public const int DefaultCapacity = 30;`
    - `public RecentAssetStore(int capacity = DefaultCapacity)`
    - `public IReadOnlyList<string> Items { get; }`
    - `public int Count { get; }`
    - `public bool Contains(string path)`
    - `public int IndexOf(string path)`
    - `public void Record(string path)`
    - `public void Load(string serialized)`
    - `public string Serialize()`

- [ ] **Step 1: Write failing unit tests in `Assets/_Project/Tests/Editor/RecentAssetStoreTests.cs`**

```csharp
using NUnit.Framework;
using OmsiMapEditor.Core;

namespace OmsiMapEditor.Tests
{
    public sealed class RecentAssetStoreTests
    {
        [Test]
        public void RecordMovesExistingToFrontDeduplicatesCaseInsensitivelyAndCapsAtCapacity()
        {
            var store = new RecentAssetStore(3);
            store.Record(@"Splines\a.sli");
            store.Record(@"Splines\b.sli");
            store.Record(@"Splines\c.sli");
            store.Record(@"splines\A.sli");

            CollectionAssert.AreEqual(new[] { @"splines\A.sli", @"Splines\c.sli", @"Splines\b.sli" }, store.Items);

            store.Record(@"Splines\d.sli");
            CollectionAssert.AreEqual(new[] { @"Splines\d.sli", @"splines\A.sli", @"Splines\c.sli" }, store.Items);
        }

        [Test]
        public void SerializeAndLoadRoundTripsOrderAndIgnoresBlankEntries()
        {
            var store = new RecentAssetStore(30);
            store.Record(@"Sceneryobjects\x.sco");
            store.Record(@"Sceneryobjects\y.sco");
            var saved = store.Serialize();

            var loaded = new RecentAssetStore(30);
            loaded.Load("\n" + saved + "\n  \n");
            CollectionAssert.AreEqual(new[] { @"Sceneryobjects\y.sco", @"Sceneryobjects\x.sco" }, loaded.Items);
        }
    }
}
```

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test /tmp/mapforge-logic-tests/LogicTests.csproj --filter "FullyQualifiedName~RecentAssetStoreTests"`
Expected: FAIL (`RecentAssetStore` does not exist).

- [ ] **Step 3: Implement `Assets/_Project/Scripts/Core/RecentAssetStore.cs`**

```csharp
using System;
using System.Collections.Generic;

namespace OmsiMapEditor.Core
{
    public sealed class RecentAssetStore
    {
        public const int DefaultCapacity = 30;

        private readonly int capacity;
        private readonly List<string> items = new List<string>();

        public RecentAssetStore(int capacity = DefaultCapacity)
        {
            this.capacity = Math.Max(1, capacity);
        }

        public IReadOnlyList<string> Items => items;

        public int Count => items.Count;

        public bool Contains(string path)
        {
            return IndexOf(path) >= 0;
        }

        public int IndexOf(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return -1;
            var trimmed = path.Trim();
            for (var index = 0; index < items.Count; index++)
                if (string.Equals(items[index], trimmed, StringComparison.OrdinalIgnoreCase))
                    return index;
            return -1;
        }

        public void Record(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return;
            var trimmed = path.Trim();
            var existing = IndexOf(trimmed);
            if (existing >= 0)
                items.RemoveAt(existing);
            items.Insert(0, trimmed);
            if (items.Count > capacity)
                items.RemoveRange(capacity, items.Count - capacity);
        }

        public void Load(string serialized)
        {
            items.Clear();
            if (string.IsNullOrEmpty(serialized))
                return;
            foreach (var raw in serialized.Split('\n'))
            {
                var trimmed = raw.Trim();
                if (trimmed.Length == 0 || IndexOf(trimmed) >= 0)
                    continue;
                items.Add(trimmed);
                if (items.Count >= capacity)
                    break;
            }
        }

        public string Serialize()
        {
            return string.Join("\n", items);
        }
    }
}
```

- [ ] **Step 4: Run `RecentAssetStoreTests` and verify PASS**

Run: `dotnet test /tmp/mapforge-logic-tests/LogicTests.csproj --filter "FullyQualifiedName~RecentAssetStoreTests"`
Expected: All tests PASS.

---

### Task 14: Shared Folder Sidebar & Pagination Bar Chrome in `ToolCatalog`, `LucideIcons` & `EditorShell.uss`

**Files:**
- Modify: `Assets/_Project/Scripts/UI/LucideIcons.cs` (add `"panel-left"` icon SVG path)
- Modify: `Assets/_Project/Scripts/UI/ToolCatalog.cs:13-218`
- Modify: `Assets/_Project/UI/Resources/EditorShell.uss:275-280, 623-675`

**Interfaces:**
- Consumes: `CatalogPagination`, `CatalogPageState`, `CatalogFolderTree`, `CatalogFolderNode` from `OmsiMapEditor.Core`.
- Produces on `ToolCatalog`:
  - Constructor: `ToolCatalog(string closeTooltipKey, Action close, string searchTooltipKey = null, bool scrollingTiles = true, bool withFolderSidebar = false, bool withPagination = false)`
  - Sidebar API:
    - `public bool SidebarOpen { get; }`
    - `public void SetSidebarOpen(bool open, bool forcedCompact = false)`
    - `public void RenderFolderTree(CatalogFolderTree tree, string selectedFolder, HashSet<string> expandedFolders, Action<string> onSelectFolder, Action<string> onToggleExpand, Action<CatalogFolderNode> onToggleDlcMark = null)`
    - `public void UpdateActiveFolderPill(string selectedFolder, string rootFolder, Action onClear)`
  - Pagination API:
    - `public int PageSize { get; }`
    - `public event Action<int> PageSelected;`
    - `public event Action<int> PageSizeChanged;`
    - `public void RenderPagination(CatalogPageState state)`
  - Persists `"Mapforge.PickerSidebarOpen"` (default `1`) and `"Mapforge.PickerPageSize"` (default `48`) in `PlayerPrefs`.

- [ ] **Step 1: Add `"panel-left"` icon to `LucideIcons.cs`**

In `Assets/_Project/Scripts/UI/LucideIcons.cs`, add:
```csharp
["panel-left"] = new[] { "M5 3h14a2 2 0 0 1 2 2v14a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2Z", "M9 3v18" },
```

- [ ] **Step 2: Extend `ToolCatalog.cs` with opt-in folder sidebar & pagination bar**

In `Assets/_Project/Scripts/UI/ToolCatalog.cs`:
1. When `withFolderSidebar` is `true`:
   - Add sidebar toggle button (`panel-left` icon, tooltip `catalog.folders.toggle` / `catalog.folders.toggle.tooltip`, class `picker-sidebar-toggle`) at the start of `header` before `Tabs`.
   - Add `.picker-folder-pill` button in `header` (shown only when `!SidebarOpen && !isRootFolder`), showing `CatalogFolderTree.DisplayName(selectedFolder)` + `x` icon, clicking invokes `onClear`.
   - Wrap body in `.picker-body` (`flex-direction: row; flex-grow: 1; min-height: 0;`):
     - Left: `.picker-sidebar` (`ScrollView`, vertical, `horizontalScrollerVisibility = Hidden`).
     - Right: `.picker-content` (`flex-direction: column; flex-grow: 1; min-width: 0; min-height: 0;`) holding `Tiles`, `Empty`, and (when `withPagination`) `.picker-pagination`.
   - Implement `RenderFolderTree(...)`:
     - First row: `"All folders"` (`Loc.T("catalog.folders.all")`, total count `tree.TotalItemCount`, selected when `selectedFolder == null || selectedFolder == tree.RootFolder`).
     - Visible rows from `tree.FlattenVisible(expandedFolders)`:
       - Left padding `4 + node.Depth * 12` px.
       - Chevron button (`chevron-down` when expanded, `chevron-right` when collapsed) if `node.HasChildren`, else a 14 px spacer.
       - Label `node.Name` (`.picker-folder-name`).
       - Count label `node.ItemCount` (`.picker-folder-count`).
       - Optional DLC mark button (`tag` icon, `.dlc-mark-button`, `.dlc-mark-on`) when `onToggleDlcMark != null && !node.IsBaseGame`.
       - Active row gets `.picker-folder-row-selected`.
2. When `withPagination` is `true`:
   - Build `.picker-pagination` footer row inside `.picker-content` below `Tiles`:
     - Previous button (`chevron-left`, tooltip `catalog.page.prev.tooltip`).
     - `.picker-page-slots` container populated on `RenderPagination(state)` from `CatalogPagination.PageSlots(state.CurrentPage, state.TotalPages)` (buttons `.picker-page-btn` with `.picker-page-active`, or `.picker-page-ellipsis` label `"…"`).
     - Next button (`chevron-right`, tooltip `catalog.page.next.tooltip`).
     - Compact jump input `TextField` (`.picker-page-input`, tooltip `catalog.page.jump.tooltip`, commits on Enter or Blur, clamps to `[1, TotalPages]`) + `Label` (`Loc.T("catalog.page.of", ("total", state.TotalPages))`).
     - Flex spacer + item range label (`Loc.T("catalog.page.range", ("from", state.FirstItemNumber), ("to", state.LastItemNumber), ("total", state.TotalItems))`, `.picker-page-range`).
     - Page-size buttons group (`.picker-page-sizes`) with buttons `24`, `48`, `96` (`.picker-page-size-btn`, active `.picker-page-active`, tooltip `catalog.page.size.tooltip`), saving to `PlayerPrefs` `"Mapforge.PickerPageSize"`.
   - Hide `.picker-pagination` when `state.TotalItems == 0`.
3. Add `RefreshChromeTexts()` on `ToolCatalog` so switching UI language refreshes static pagination/sidebar labels.

- [ ] **Step 3: Style new sidebar & pagination classes in `Assets/_Project/UI/Resources/EditorShell.uss`**

- Update `.picker-panel`: `width: 960px; min-width: 380px; max-width: 960px; height: 226px;` (keeping `flex-shrink: 1000` so `UiLayoutRulesTests` passes!).
- Add rules strictly using `--mf-color-*`, `--mf-space-*`, `--mf-radius-*`, `--mf-font-*` tokens for:
  - `.picker-body`, `.picker-sidebar`, `.picker-content`
  - `.picker-sidebar-toggle`, `.picker-sidebar-toggle-on`, `.picker-folder-pill`, `.picker-folder-pill-label`
  - `.picker-folder-row`, `.picker-folder-row:hover`, `.picker-folder-row-selected`, `.picker-folder-chevron`, `.picker-folder-spacer`, `.picker-folder-name`, `.picker-folder-count`
  - `.picker-pagination`, `.picker-page-slots`, `.picker-page-btn`, `.picker-page-btn:hover`, `.picker-page-active`, `.picker-page-ellipsis`, `.picker-page-input`, `.picker-page-of`, `.picker-page-range`, `.picker-page-sizes`, `.picker-page-size-btn`
- Note: Wait until Task 16 finishes removing old references before deleting `.picker-more`, `.panel-folder-bar`, `.panel-folder-label`, `.object-folder-preview`, `.object-folder-count` (done in Task 17 so `UnusedStyleClassTests` hits 0 cleanly).

- [ ] **Step 4: Compile check**

Verify `ToolCatalog.cs` and `LucideIcons.cs` compile cleanly.

---

### Task 15: Wire `ObjectLibraryPanel` to Side Folder Tree, Pagination Bar & `Recent` Tab

**Files:**
- Modify: `Assets/_Project/Scripts/UI/ObjectLibraryPanel.cs:20-909`
- Modify: `Assets/_Project/Scripts/UI/EditorShellBootstrap.cs` (call `objectsPanel?.RecordRecent(...)` on successful object & row placement)

**Interfaces:**
- Consumes: `ToolCatalog` sidebar/pagination APIs (Task 14), `CatalogPagination` (Task 11), `CatalogFolderTree` (Task 12), `RecentAssetStore` (Task 13).
- Produces on `ObjectLibraryPanel`:
  - `Tab.Recent` (`"clock"`, `"objects.tab.recent"`, `"objects.tab.recent.tooltip"`)
  - `public void RecordRecent(string path)` persisted under `PlayerPrefs` `"Mapforge.RecentObjects"`
  - Global recursive folder filtering via side folder tree with DLC folder marking on tree rows (removes inline `FolderTile` and `folderBar`).

- [ ] **Step 1: Refactor `ObjectLibraryPanel.cs`**

1. Update `private enum Tab { InMap, Recent, Favorites, Library, Category }`.
2. Add fields:
   ```csharp
   private const string RecentKey = "Mapforge.RecentObjects";
   private readonly RecentAssetStore recent = new RecentAssetStore();
   private readonly HashSet<string> expandedFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
   private int currentPage = 1;
   ```
3. Remove `folderBar`, `folderLabel`, `shownPages`, `PageSize`, `GoUp()`, `ListFolder()`, `FolderTile(...)`, `AddTiles(int from)`.
4. Construct `catalog = new ToolCatalog("objects.close.tooltip", () => CloseRequested?.Invoke(), "objects.search", scrollingTiles: true, withFolderSidebar: true, withPagination: true);`.
5. Add tabs in order: `InMap`, **`Recent`** (`"clock"`), `Favorites`, `Library`, then all `OmsiObjectCategory` tabs.
6. Subscribe to `catalog.PageSelected += page => { currentPage = page; BuildTiles(); tiles.scrollOffset = Vector2.zero; };` and `catalog.PageSizeChanged += _ => { currentPage = 1; BuildTiles(); tiles.scrollOffset = Vector2.zero; };`.
7. Load `recent.Load(PlayerPrefs.GetString(RecentKey, string.Empty));` in constructor; add:
   ```csharp
   public void RecordRecent(string path)
   {
       recent.Record(path);
       PlayerPrefs.SetString(RecentKey, recent.Serialize());
       PlayerPrefs.Save();
       if (tab == Tab.Recent && string.IsNullOrWhiteSpace(search.value))
           Refresh();
   }
   ```
8. Update `Refresh()`:
   - Build tab/search candidate list (applying `HideDlc` outside `InMap`, and search terms across `library ∪ used.Keys` when searching; `Tab.Recent` uses `recent.Items`).
   - Build `CatalogFolderTree.Build(RootFolder, candidates, IsBaseGame, IsMarkedFolder, ensureSelectedFolder: folder)` and call `catalog.RenderFolderTree(...)` + `catalog.UpdateActiveFolderPill(folder, RootFolder, () => SelectFolder(RootFolder))`.
   - Filter `candidates` with `CatalogFolderTree.ContainsPath(RootFolder, folder, candidate)`.
   - Sort: `InMap` most-used first; `Recent` preserves MRU order (`recent.Items` order); all others alphabetical by filename then path.
   - Populate `entries`, call `BuildTiles()` (slices `entries` with `CatalogPagination.Compute(entries.Count, currentPage, catalog.PageSize)`, renders only `state.StartIndex .. state.StartIndex + state.Count`, updates `currentPage = state.CurrentPage`, calls `catalog.RenderPagination(state)`), and call `UpdateInfo()`.
   - In `UpdateInfo()`: handle `tab == Tab.Recent && recent.Count == 0 ? "objects.empty.recent"`.
9. Reset `currentPage = 1` on tab switch, folder select, search change, `HideDlc` change, and page size change.
10. Update `ShowState(string tabName, string location, string searchText)` so `"recent"` works and `location` selects/expands the folder in the sidebar.
11. In `EditorShellBootstrap.cs`: call `objectsPanel?.RecordRecent(assetPath);` right after `session.PlaceObject(...)` succeeds and right after `session.PlaceAttachment(...)` succeeds.

- [ ] **Step 2: Compile check**

Verify `ObjectLibraryPanel.cs` and `EditorShellBootstrap.cs` compile cleanly.

---

### Task 16: Wire `RoadToolPanel` to Side Folder Tree, Pagination Bar, `Library` Tab & `Recent` Tab

**Files:**
- Modify: `Assets/_Project/Scripts/UI/RoadToolPanel.cs:20-905`
- Modify: `Assets/_Project/Scripts/UI/EditorShellBootstrap.cs` (call `roadPanel?.RecordRecent(roadPanel.Profile)` on successful `CreateRoad`)
- Modify: `Assets/_Project/Scripts/UI/EditorShellSplineVariants.cs` (call `roadPanel?.RecordRecent(roadPanel.Profile)` on successful `CreateRoadInVariant`)

**Interfaces:**
- Consumes: `ToolCatalog` sidebar/pagination APIs (Task 14), `CatalogPagination` (Task 11), `CatalogFolderTree` (Task 12), `RecentAssetStore` (Task 13).
- Produces on `RoadToolPanel`:
  - `Tab.Recent` (`"clock"`, `"roadtool.tab.recent"`, `"roadtool.tab.recent.tooltip"`)
  - `Tab.Library` (`"library"`, `"roadtool.tab.library"`, `"roadtool.tab.library.tooltip"`)
  - `public void RecordRecent(string path)` persisted under `PlayerPrefs` `"Mapforge.RecentSplines"`
  - Global recursive folder tree rooted at `"Splines"`, auto-collapsed when `Dock(pickerWidth < 520f)`.

- [ ] **Step 1: Refactor `RoadToolPanel.cs`**

1. Update `private enum Tab { InMap, Recent, Favorites, MyRoads, Library, Category }`.
2. Add fields:
   ```csharp
   private const string RecentKey = "Mapforge.RecentSplines";
   private const string RootFolder = "Splines";
   private readonly RecentAssetStore recent = new RecentAssetStore();
   private readonly HashSet<string> expandedFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
   private string folder = RootFolder;
   private int currentPage = 1;
   ```
3. Remove `shownPages`, `PageSize`, `AddTiles(int from)`.
4. Construct `catalog = new ToolCatalog("roadtool.close.tooltip", () => CloseRequested?.Invoke(), "roadtool.search", scrollingTiles: true, withFolderSidebar: true, withPagination: true);`.
5. Add tabs in order:
   - `InMap` (`"In map"`, `"map-pin"`, kept sorted most-used-in-map first!)
   - **`Recent`** (`"Recent"`, `"clock"`, `"roadtool.tab.recent"`, `"roadtool.tab.recent.tooltip"`)
   - `Favorites` (`"Favorites"`, `"star"`)
   - `MyRoads` (`"My roads"`, `"user"`)
   - **`Library`** (`"Library"`, `"library"`, `"roadtool.tab.library"`, `"roadtool.tab.library.tooltip"`)
   - All 8 `OmsiSplineCategory` tabs.
6. Subscribe to `catalog.PageSelected` and `catalog.PageSizeChanged` (rebuilds current page tiles, resets scroll to top, prunes off-page preview queue entries).
7. In `Dock(float? pickerWidth)` (`L283-289`): pass compact flag to `catalog.SetSidebarOpen(catalog.SidebarOpen, forcedCompact: pickerWidth.HasValue && pickerWidth.Value < 520f);`.
8. Load `recent.Load(PlayerPrefs.GetString(RecentKey, string.Empty));` in constructor; add:
   ```csharp
   public void RecordRecent(string path)
   {
       recent.Record(path);
       PlayerPrefs.SetString(RecentKey, recent.Serialize());
       PlayerPrefs.Save();
       if (tab == Tab.Recent && string.IsNullOrWhiteSpace(search.value))
           Refresh();
   }
   ```
9. Update `Refresh()`:
   - Collect tab/search candidates:
     - Search active: all `profiles` matching search (respecting `hideDlc` outside `InMap`).
     - `Tab.InMap`: `used.ContainsKey(path)` (ordered most-used first as in `profiles`).
     - `Tab.Recent`: `recent.Items` (respecting `hideDlc`, preserving MRU order!).
     - `Tab.Favorites`: `favorites.Contains(path)`.
     - `Tab.MyRoads`: `OmsiRoadTypeStore.IsMade(path)`.
     - `Tab.Library`: all `profiles` (sorted alphabetically by filename then path).
     - `Tab.Category`: `categories != null && categories.TryGetValue(path, out var each) && each == category`.
   - Build `CatalogFolderTree.Build(RootFolder, tabCandidates, ensureSelectedFolder: folder)` and call `catalog.RenderFolderTree(...)` + `catalog.UpdateActiveFolderPill(folder, RootFolder, () => SelectFolder(RootFolder))`.
   - Filter `tabCandidates` with `CatalogFolderTree.ContainsPath(RootFolder, folder, path)` into `shownProfiles`.
   - In `BuildTiles()`: slice `shownProfiles` with `CatalogPagination.Compute(shownProfiles.Count, currentPage, catalog.PageSize)`, render only that page's tiles, call `catalog.RenderPagination(state)`, prune off-page items from `previewQueue`, and schedule `RequestVisiblePreviews`.
   - Update empty-state text to handle `Tab.Recent` (`"roadtool.empty.recent"`) and `Tab.Library` (`"roadtool.empty.library"`).
10. Wire placement recording:
    - In `EditorShellBootstrap.cs` (`BuildRoadClick` after `session.CreateRoad(...)` succeeds and `BuildCorner` / `BuildRoadPart`): call `roadPanel?.RecordRecent(roadPanel.Profile);`.
    - In `EditorShellSplineVariants.cs` (after `session.CreateRoadInVariant(...)` succeeds): call `roadPanel?.RecordRecent(roadPanel.Profile);`.

- [ ] **Step 2: Compile check**

Verify `RoadToolPanel.cs`, `EditorShellBootstrap.cs`, and `EditorShellSplineVariants.cs` compile cleanly.

---

### Task 17: Localization Updates & Unused Key / CSS Cleanup Across All 8 Locales

**Files:**
- Modify: `locales/en-US/objects.json`, `locales/en-US/roadtool.json`
- Modify: `locales/{cs-CZ,de-DE,es-ES,fr-FR,it-IT,pl-PL,pt-PT}/objects.json` (remove obsolete keys & `@notes`, add/translate new keys where applicable)
- Modify: `locales/{cs-CZ,de-DE,es-ES,fr-FR,it-IT,pl-PL,pt-PT}/roadtool.json`
- Modify: `Assets/_Project/UI/Resources/EditorShell.uss` (remove any now-unused classes: `.picker-more`, `.panel-folder-bar`, `.panel-folder-label`, `.object-folder-preview`, `.object-folder-count` after verifying zero remaining references via grep)

**Interfaces:**
- Produces: 100% passing `Tools/LocaleCheck`, `LocalizationKeyUsageTests`, `UnusedStyleClassTests`, `UiLayoutRulesTests`, `UiTokenContrastTests`.

- [ ] **Step 1: Add new keys to `locales/en-US/objects.json` and `locales/en-US/roadtool.json`**

Add to `locales/en-US/objects.json`:
```json
"objects.tab.recent": "Recent",
"objects.tab.recent.tooltip": "Objects you placed most recently",
"objects.empty.recent": "Objects you place on the map show up here.",
"catalog.folders.toggle": "Folders",
"catalog.folders.toggle.tooltip": "Show or hide the folder list",
"catalog.folders.all": "All folders",
"catalog.folders.clear.tooltip": "Show all folders again",
"catalog.page.prev.tooltip": "Previous page",
"catalog.page.next.tooltip": "Next page",
"catalog.page.jump.tooltip": "Go to page number",
"catalog.page.of": "/ {total}",
"catalog.page.range": "{from}–{to} / {total}",
"catalog.page.size.tooltip": "Items shown per page"
```
Add to `locales/en-US/roadtool.json`:
```json
"roadtool.tab.recent": "Recent",
"roadtool.tab.recent.tooltip": "Splines you placed most recently",
"roadtool.tab.library": "Library",
"roadtool.tab.library.tooltip": "All spline profiles of the OMSI installation, by folder",
"roadtool.empty.recent": "Splines you place on the map show up here.",
"roadtool.empty.library": "No spline profiles found in the installation."
```

- [ ] **Step 2: Delete obsolete unused keys from ALL 8 languages**

Grep for `objects.more`, `objects.up.tooltip`, `objects.folder.tooltip`, `objects.folder.count` across `Assets/_Project/Scripts/` to confirm zero references, then remove those keys (and any `@` notes for them) from `locales/*/objects.json` across all 8 language folders (`cs-CZ`, `de-DE`, `en-US`, `es-ES`, `fr-FR`, `it-IT`, `pl-PL`, `pt-PT`). Also update `objects.info` usage (keep `("folders", 0)` or keep existing placeholder signature intact so no existing translation breaks!).

- [ ] **Step 3: Remove unused CSS classes from `EditorShell.uss`**

Run grep across `Assets/_Project/Scripts/` and `Assets/_Project/UI/Resources/EditorShell.uxml` for `picker-more`, `panel-folder-bar`, `panel-folder-label`, `object-folder-preview`, `object-folder-count`. Remove every class with zero remaining references from `Assets/_Project/UI/Resources/EditorShell.uss`.

- [ ] **Step 4: Run `LocaleCheck` and localization/UI-rule tests**

Run:
```bash
dotnet run --project Tools/LocaleCheck -- locales
```
And run EditMode tests `LocalizationKeyUsageTests`, `LocalizationTests`, `UnusedStyleClassTests`, `UiLayoutRulesTests`, `UiTokenContrastTests`.
Expected: 0 errors, 0 unused keys, 0 unused CSS classes, all PASS.

---

### Task 18: End-to-End Verification, Performance Benchmarks & Visual Checks

**Files:**
- Modify (if needed): `Documentation/Architecture.md`, `Documentation/Roadmap.md`, `Documentation/ProjectStatus.md`, `README.md` (per `CLAUDE.md` documentation rules, once verified)

- [ ] **Step 1: Run full EditMode test suite**

Run all tests in `Assets/_Project/Tests/Editor/` via Unity EditMode Test Runner.
Expected: 100% PASS (including all new Phase 1 & Phase 2 tests and all existing guard tests).

- [ ] **Step 2: Verify spline performance on Grundorf & Berlin-Spandau**

Run release/dev player or Unity profiler test scenarios covering:
1. Initial map load + entering Road tool (no multi-second `.sco` stall).
2. Placing a spline with *Fit terrain* ON and OFF (verify `SplinePlace` & `SplineRefresh*` scopes stay responsive; terrain holes update asynchronously with zero frame freeze).
3. Selecting & deleting single and multiple (10+) splines, then pressing Ctrl+Z / Ctrl+Y (verify single batched refresh, warm reference index, zero multi-second freeze).
4. Rapidly scrolling pages in `RoadToolPanel` (verify zero main-thread thumbnail I/O stutter).

- [ ] **Step 3: Visual UI checks for Objects & Splines pickers**

Capture and visually inspect screenshots of:
1. Objects picker: folder sidebar open with nested folders & counts, pagination bar (`1 …`), `Recent` tab populated after placing objects, sidebar collapsed with active-folder pill.
2. Splines picker: `In map` (most-used) tab, `Recent` tab populated after placing splines, `Library` tab with `Splines` folder tree, pagination bar switching between `24 / 48 / 96` and jumping directly to a page.
3. Docked compact mode (Road tool next to Road Builder): verify sidebar auto-collapses cleanly with zero overlap.
