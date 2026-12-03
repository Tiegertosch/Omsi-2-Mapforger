# Performance Profiler Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Build an in-app live performance profiler floating window (`Tools > Performance profiler...`, `F8`, `-profiler`) with snapshot/report export, `ProfilerRecorder` hardware/memory counters, per-subsystem instrumentation across `Editor.World` and `Editor.UI`, and recent frame-spike / discrete-action tracking.

**Architecture:** A pure-C# `PerformanceProfiler` session in `Editor.Core` (`IsEnabled == false` by default so closed-window overhead is a single boolean guard with zero allocations) collects per-frame metrics (`ProfilerFrameSample`), fixed-enum scope timings (`ProfilerScopeId`), and a capped discrete-event/spike log (`ProfilerEventEntry`). `Editor.World` (`MapGroundRenderer`, `MapObjectRenderer`) and `Editor.UI` (`EditorShellBootstrap`, `MapCanvasElement`, `EditorShellMapOpening`, `EditorShellPaths`) record lightweight scopes and discrete events into `PerformanceProfiler.Active`, while `ProfilerFrameDriver` (`[DefaultExecutionOrder(-10000)]`), `ProfilerWindow : FloatingWindowFrame`, `ProfilerSparklineElement`, and `EditorShellProfiler` manage `ProfilerRecorder` lifecycles, 4 Hz UI refreshes, and copy/save export.

**Tech Stack:** C# (Unity `6000.6.6f1`, URP `17.6.0`, UI Toolkit, `Unity.Profiling.ProfilerRecorder`, `UnityEngine.Profiling.Profiler`), NUnit (`Editor.Tests`), `LocaleCheck` (.NET CLI validator for `locales/`).

## Global Constraints

- C# formatting: 4 spaces, LF, Allman braces, block-scoped namespaces (`OmsiMapEditor.Core`, `.World`, `.UI`, `.Tests`), `PascalCase` for types/members, `camelCase` for locals/parameters.
- UI strings, code, comments, and identifiers in **English**; every new localization key must be present in `locales/en-US/` and all 7 sibling language folders (`cs-CZ`, `de-DE`, `es-ES`, `fr-FR`, `it-IT`, `pl-PL`, `pt-PT`) so `dotnet run --project Tools/LocaleCheck -- locales --strict` and `LocalizationKeyUsageTests` pass with zero errors/warnings.
- Unity `.meta` files must exist for every newly created `.cs` and `.json` asset when Unity imports, or deterministic `.meta` files must be kept in sync; check `PlayerAssetReview.txt` whenever `EditorShell.uxml` or `EditorShell.uss` changes.
- Respect assembly dependency boundaries: `Editor.Core` has **zero** dependencies on `Editor.OMSI`, `Editor.World`, `Editor.UI`, or `UnityEngine` (`PerformanceProfiler.cs` uses only `System`, `System.Collections.Generic`, `System.Diagnostics`, `System.Globalization`, `System.Text`); `Editor.World` references `Editor.Core` and `Editor.OMSI`; `Editor.UI` references `Editor.Core`, `Editor.OMSI`, `Editor.World`.
- All UI styling must live in `Assets/_Project/UI/Resources/EditorShell.uss` using existing `--mf-*` tokens (`UnusedStyleClassTests`, `UiTokenContrastTests`, `UiLayoutRulesTests`); never add unmarked inline size/margin/padding/flex assignments in `Scripts/UI/*.cs` (`DialogCodeRulesTests`, `InlineSizeCeiling == 0`).
- Every `.Q("name")` / `.Q<T>("name")` lookup in C# must correspond to an existing `name="..."` in `EditorShell.uxml` or a `name = "..."` assignment (`ElementNameLookupTests`).
- Do not commit or push unless explicitly requested (`CLAUDE.md`) — except task-local commits inside the isolated feature worktree if executing via subagent-driven-development on a feature branch.

---

### Task 1: Core `PerformanceProfiler` Session & Aggregation (`Editor.Core` + `Editor.Tests`)

**Files:**
- Create: `Assets/_Project/Scripts/Core/PerformanceProfiler.cs`
- Create: `Assets/_Project/Tests/Editor/PerformanceProfilerTests.cs`

**Interfaces:**
- Produces in `OmsiMapEditor.Core`:
  - `public enum ProfilerScopeId` (`GroundUpdate`, `GroundContours`, `GroundMeshBuild`, `GroundMaskUpload`, `ObjectsUpdate`, `ObjectsPlacements`, `ObjectsLateUpdate`, `ObjectsVisibility`, `ObjectsGather`, `ObjectsDrawInstanced`, `ShellLateUpdate`, `ShellInspectorFollow`, `ShellCameraSync`, `ShellVisibilitySync`, `CanvasRedraw`, `CanvasTiles2D`, `CanvasSplines2D`, `CanvasPaths2D`, `CanvasRoutes2D`, `CanvasMarkers3D`, `CanvasPaths3D`, `CanvasTraffic3D`, `CanvasSignalRoutes`, `Count`)
  - `public readonly struct ProfilerScopeInfo` (`Id`, `DisplayName`, `Parent`)
  - `public static class ProfilerScopeMetadata` (`GetInfo(ProfilerScopeId id)`)
  - `public readonly struct ProfilerFrameSample` (`FrameMs`, `MainThreadMs`, `RenderThreadMs`, `GcAllocKb`, `GcCollections`, `DrawCalls`, `Batches`, `Triangles`, `CanvasRedraws`, `ScopeMs(ProfilerScopeId)`, `ScopeCalls(ProfilerScopeId)`)
  - `public readonly struct ProfilerScopeStats` (`Scope`, `AvgMs`, `P95Ms`, `MaxMs`, `LastMs`, `AvgCallsPerFrame`)
  - `public readonly struct ProfilerEventEntry` (`TimestampSeconds`, `Name`, `DurationMs`, `Detail`, `IsFrameSpike`)
  - `public readonly struct ProfilerSummarySnapshot` (`SampleCount`, `AvgFrameMs`, `P95FrameMs`, `MaxFrameMs`, `AvgFps`, `AvgMainThreadMs`, `AvgRenderThreadMs`, `AvgGcAllocKb`, `TotalGcCollections`, `LastDrawCalls`, `LastBatches`, `LastTriangles`, `AvgCanvasRedrawsPerSecond`)
  - `public sealed class PerformanceProfiler`:
    - `public static readonly PerformanceProfiler Active`
    - `public const double DefaultSpikeThresholdMs = 33.3;`
    - `public PerformanceProfiler(int frameCapacity = 240, int eventCapacity = 50, double spikeThresholdMs = DefaultSpikeThresholdMs)`
    - `public bool IsEnabled { get; }`
    - `public bool IsPaused { get; }`
    - `public int SampleCount { get; }`
    - `public int EventCount { get; }`
    - `public double SpikeThresholdMs { get; }`
    - `public void SetEnabled(bool enabled)`
    - `public void SetPaused(bool paused)`
    - `public void Clear()`
    - `public ScopeToken Scope(ProfilerScopeId id)`
    - `public void BeginFrame()`
    - `public void EndFrame(double frameMs, double mainThreadMs, double renderThreadMs, double gcAllocKb, int gcCollections, long drawCalls, long batches, long triangles, double timestampSeconds = -1.0)`
    - `public void RecordEvent(string name, double durationMs, string detail = null, double timestampSeconds = -1.0)`
    - `public int CopyFrames(List<ProfilerFrameSample> destination)`
    - `public ProfilerSummarySnapshot ComputeSummary()`
    - `public int ComputeScopeStats(List<ProfilerScopeStats> destination)`
    - `public int CopyEvents(List<ProfilerEventEntry> destination)`
    - `public string BuildReport(string headerInfo, string memoryInfo)`

- [ ] **Step 1: Write the failing unit tests**

Create `Assets/_Project/Tests/Editor/PerformanceProfilerTests.cs`:

```csharp
using System;
using System.Collections.Generic;
using System.Threading;
using NUnit.Framework;
using OmsiMapEditor.Core;

namespace OmsiMapEditor.Tests
{
    public sealed class PerformanceProfilerTests
    {
        [Test]
        public void DisabledProfilerRecordsNothingAndScopeIsNoOp()
        {
            var profiler = new PerformanceProfiler(16, 8);
            Assert.IsFalse(profiler.IsEnabled);

            profiler.BeginFrame();
            using (profiler.Scope(ProfilerScopeId.GroundUpdate))
            {
                Thread.SpinWait(500);
            }
            profiler.EndFrame(20.0, 18.0, 4.0, 128.0, 0, 100, 50, 10000, 1.0);
            profiler.RecordEvent("OpenMap", 250.0, "Grundorf", 1.0);

            Assert.AreEqual(0, profiler.SampleCount);
            Assert.AreEqual(0, profiler.EventCount);

            var stats = new List<ProfilerScopeStats>();
            Assert.AreEqual(0, profiler.ComputeScopeStats(stats));
            Assert.AreEqual(0, stats.Count);
        }

        [Test]
        public void RingBufferRollsOverAndComputesSummaryAndPercentiles()
        {
            var profiler = new PerformanceProfiler(4, 8, spikeThresholdMs: 30.0);
            profiler.SetEnabled(true);

            // Push 6 frames into capacity 4: oldest two (10, 20) drop out; remaining are 30, 40, 50, 60.
            for (var i = 1; i <= 6; i++)
            {
                profiler.BeginFrame();
                profiler.RecordScopeDurationForTesting(ProfilerScopeId.ObjectsLateUpdate, i * 2.0);
                profiler.RecordScopeDurationForTesting(ProfilerScopeId.ObjectsDrawInstanced, i * 1.5);
                if (i % 2 == 0)
                    profiler.RecordScopeDurationForTesting(ProfilerScopeId.CanvasRedraw, 3.0);
                profiler.EndFrame(i * 10.0, i * 8.0, i * 3.0, i * 10.0, i == 5 ? 2 : 0, 100 + i, 50 + i, 1000 * i, i);
            }

            Assert.AreEqual(4, profiler.SampleCount);
            var frames = new List<ProfilerFrameSample>();
            profiler.CopyFrames(frames);
            Assert.AreEqual(4, frames.Count);
            Assert.AreEqual(30.0, frames[0].FrameMs, 1e-6);
            Assert.AreEqual(60.0, frames[3].FrameMs, 1e-6);

            var summary = profiler.ComputeSummary();
            Assert.AreEqual(4, summary.SampleCount);
            Assert.AreEqual(45.0, summary.AvgFrameMs, 1e-6);
            Assert.AreEqual(60.0, summary.MaxFrameMs, 1e-6);
            Assert.AreEqual(60.0, summary.P95FrameMs, 1e-6);
            Assert.AreEqual(1000.0 / 45.0, summary.AvgFps, 1e-3);
            Assert.AreEqual(2, summary.TotalGcCollections);
            Assert.AreEqual(106, summary.LastDrawCalls);
            Assert.AreEqual(56, summary.LastBatches);
            Assert.AreEqual(6000, summary.LastTriangles);

            var stats = new List<ProfilerScopeStats>();
            profiler.ComputeScopeStats(stats);
            Assert.GreaterOrEqual(stats.Count, 3);
            // Sorted by AvgMs descending: ObjectsLateUpdate (9.0) > ObjectsDrawInstanced (6.75) > CanvasRedraw (1.5).
            Assert.AreEqual(ProfilerScopeId.ObjectsLateUpdate, stats[0].Scope);
            Assert.AreEqual(9.0, stats[0].AvgMs, 1e-6);
            Assert.AreEqual(12.0, stats[0].MaxMs, 1e-6);
            Assert.AreEqual(12.0, stats[0].LastMs, 1e-6);
            Assert.AreEqual(1.0, stats[0].AvgCallsPerFrame, 1e-6);
        }

        [Test]
        public void PausePreventsNewSamplesAndClearResetsState()
        {
            var profiler = new PerformanceProfiler(8, 8);
            profiler.SetEnabled(true);
            profiler.BeginFrame();
            profiler.RecordScopeDurationForTesting(ProfilerScopeId.ShellLateUpdate, 4.0);
            profiler.EndFrame(12.0, 10.0, 2.0, 16.0, 0, 10, 5, 100, 1.0);
            profiler.RecordEvent("RefreshAfterChange", 22.0, null, 1.0);

            profiler.SetPaused(true);
            profiler.BeginFrame();
            using (profiler.Scope(ProfilerScopeId.ShellLateUpdate))
            {
                Thread.SpinWait(500);
            }
            profiler.EndFrame(99.0, 90.0, 5.0, 512.0, 1, 20, 10, 200, 2.0);
            profiler.RecordEvent("OpenMap", 500.0, "Spandau", 2.0);

            Assert.AreEqual(1, profiler.SampleCount);
            Assert.AreEqual(1, profiler.EventCount);

            profiler.Clear();
            Assert.AreEqual(0, profiler.SampleCount);
            Assert.AreEqual(0, profiler.EventCount);
        }

        [Test]
        public void SpikeFramesAndDiscreteEventsRespectEventCapNewestLast()
        {
            var profiler = new PerformanceProfiler(16, 3, spikeThresholdMs: 33.3);
            profiler.SetEnabled(true);

            profiler.BeginFrame();
            profiler.EndFrame(10.0, 8.0, 2.0, 0.0, 0, 0, 0, 0, 1.0); // not a spike
            profiler.BeginFrame();
            profiler.EndFrame(42.5, 40.0, 5.0, 64.0, 1, 0, 0, 0, 2.0); // spike #1
            profiler.RecordEvent("Pick3D", 14.2, "hit", 3.0);
            profiler.RecordEvent("RoutesRebuild", 85.0, "12 lines", 4.0);
            profiler.BeginFrame();
            profiler.EndFrame(55.0, 50.0, 4.0, 0.0, 0, 0, 0, 0, 5.0); // spike #2 -> evicts spike #1

            var events = new List<ProfilerEventEntry>();
            profiler.CopyEvents(events);
            Assert.AreEqual(3, events.Count);
            Assert.AreEqual("Pick3D", events[0].Name);
            Assert.IsFalse(events[0].IsFrameSpike);
            Assert.AreEqual("RoutesRebuild", events[1].Name);
            Assert.IsTrue(events[2].IsFrameSpike);
            Assert.AreEqual(55.0, events[2].DurationMs, 1e-6);
        }

        [Test]
        public void BuildReportFormatsHeaderSummaryScopesAndEvents()
        {
            var profiler = new PerformanceProfiler(8, 8, spikeThresholdMs: 33.3);
            profiler.SetEnabled(true);
            profiler.BeginFrame();
            profiler.RecordScopeDurationForTesting(ProfilerScopeId.CanvasRedraw, 18.4);
            profiler.RecordScopeDurationForTesting(ProfilerScopeId.CanvasPaths2D, 11.2);
            profiler.EndFrame(25.0, 22.0, 3.0, 48.0, 0, 320, 180, 45000, 12.5);
            profiler.RecordEvent("RefreshAfterChange", 41.7, "tile 0,-1", 13.0);

            var report = profiler.BuildReport("Map: Grundorf (19 tiles)", "Memory: 120 MB mono, 450 MB Unity");
            StringAssert.Contains("Map: Grundorf (19 tiles)", report);
            StringAssert.Contains("Memory: 120 MB mono, 450 MB Unity", report);
            StringAssert.Contains("CanvasRedraw", report);
            StringAssert.Contains("CanvasPaths2D", report);
            StringAssert.Contains("RefreshAfterChange", report);
            StringAssert.Contains("tile 0,-1", report);
        }
    }
}
```

- [ ] **Step 2: Run test to verify it fails**

Run standalone compiler / Unity EditMode check on `PerformanceProfilerTests.cs`:
Expected: FAIL (`PerformanceProfiler`, `ProfilerScopeId`, etc. do not exist yet).

- [ ] **Step 3: Write `Assets/_Project/Scripts/Core/PerformanceProfiler.cs`**

Create `Assets/_Project/Scripts/Core/PerformanceProfiler.cs` with:
- `ProfilerScopeId` enum (all 23 scopes + `Count`)
- `ProfilerScopeInfo` & `ProfilerScopeMetadata` (static metadata array mapping every `ProfilerScopeId` to its display name and optional `ProfilerScopeId? Parent` — e.g. `GroundContours` -> `GroundUpdate`, `ObjectsVisibility` -> `ObjectsLateUpdate`, `CanvasTiles2D` -> `CanvasRedraw`, etc.)
- `ProfilerFrameSample`, `ProfilerScopeStats`, `ProfilerEventEntry`, `ProfilerSummarySnapshot`
- `PerformanceProfiler` with:
  - Fixed-size circular buffer (`ProfilerFrameSample[] frames`) where each slot pre-allocates its `double[] scopeMs` and `int[] scopeCalls` of length `(int)ProfilerScopeId.Count` so steady-state frame recording makes **zero heap allocations**.
  - Active frame accumulators (`double[] currentScopeMs`, `int[] currentScopeCalls`), committed in `EndFrame(...)` and reset in `BeginFrame()`.
  - `Scope(ProfilerScopeId id)` returning `ScopeToken` (`readonly struct : IDisposable`) that records `Stopwatch.GetTimestamp()` only when `profiler != null && profiler.IsEnabled && !profiler.IsPaused`.
  - `internal void RecordScopeDurationForTesting(ProfilerScopeId id, double ms)` (visible to `Editor.Tests` via `[assembly: InternalsVisibleTo("Editor.Tests")]` or `public` helper `RecordScopeSample(ProfilerScopeId id, double ms)` — wait: check `Editor.Core` `AssemblyInfo.cs` or make `RecordScopeSample(ProfilerScopeId id, double ms)` `internal` with `InternalsVisibleTo` or `public`! Making `RecordScopeSample(ProfilerScopeId id, double ms)` `public` is clean and useful for scopes measured with `Stopwatch` too).
  - Dedicated `private readonly object eventLock = new object();` protecting `events` ring buffer (`RecordEvent`, `CopyEvents`, `Clear`, `EventCount`).
  - `ComputeScopeStats(List<ProfilerScopeStats> destination)` sorting active scopes by `AvgMs` descending (and `BuildReport` formatting parent/child relationships cleanly).

Let's inspect `Assets/_Project/Scripts/Core/` for any `AssemblyInfo.cs` during implementation; making `RecordScopeSample(ProfilerScopeId id, double milliseconds)` public avoids needing `InternalsVisibleTo`!

- [ ] **Step 4: Run tests to verify they pass**

Compile `Editor.Core` + `PerformanceProfilerTests.cs` against NUnit (or Unity EditMode) and verify all 5 tests in `PerformanceProfilerTests` PASS.

- [ ] **Step 5: Commit Task 1** (in the feature worktree)

```bash
git add Assets/_Project/Scripts/Core/PerformanceProfiler.cs Assets/_Project/Tests/Editor/PerformanceProfilerTests.cs
git commit -m "Add core PerformanceProfiler session and unit tests"
```

---

### Task 2: World Renderer Instrumentation (`Editor.World`)

**Files:**
- Modify: `Assets/_Project/Scripts/World/MapGroundRenderer.cs:852-910,1331-1390` (and `MapGroundRendererContours.cs:73-120` or call site in `Update`)
- Modify: `Assets/_Project/Scripts/World/MapObjectRenderer.cs:343-425`
- Modify: `Assets/_Project/Scripts/World/MapObjectRendererPlacements.cs:184-210,629-675`

**Interfaces:**
- Consumes from `OmsiMapEditor.Core`:
  - `PerformanceProfiler.Active.Scope(ProfilerScopeId)`

- [ ] **Step 1: Inspect exact method lines in `MapGroundRenderer.cs`, `MapObjectRenderer.cs`, and `MapObjectRendererPlacements.cs`**

Verify lines around `Update()`, `UpdateContours()`, `ContinueBuild()`, `UpdateMasks()`, `UpdatePlacements()`, `UpdateVisibility()`, `Gather()`, and `DrawKind()` loops before editing.

- [ ] **Step 2: Add `PerformanceProfiler.Active.Scope(...)` guards in `Editor.World`**

1. In `Assets/_Project/Scripts/World/MapGroundRenderer.cs`:
   - `using OmsiMapEditor.Core;` (already imported — verify).
   - Wrap `Update()` body in `using (PerformanceProfiler.Active.Scope(ProfilerScopeId.GroundUpdate))`.
   - Wrap `UpdateContours();` in `using (PerformanceProfiler.Active.Scope(ProfilerScopeId.GroundContours))`.
   - Wrap `ContinueBuild();` in `using (PerformanceProfiler.Active.Scope(ProfilerScopeId.GroundMeshBuild))`.
   - Wrap `UpdateMasks();` in `using (PerformanceProfiler.Active.Scope(ProfilerScopeId.GroundMaskUpload))`.
2. In `Assets/_Project/Scripts/World/MapObjectRenderer.cs`:
   - Wrap `Update()` body in `using (PerformanceProfiler.Active.Scope(ProfilerScopeId.ObjectsUpdate))`.
   - Wrap `LateUpdate()` body (after early-return guard) in `using (PerformanceProfiler.Active.Scope(ProfilerScopeId.ObjectsLateUpdate))`.
   - Wrap `UpdateVisibility();` in `using (PerformanceProfiler.Active.Scope(ProfilerScopeId.ObjectsVisibility))`.
   - Around the `foreach (var kind in drawOrder)` loop:
     - Wrap `Gather(kind)` calls in `using (PerformanceProfiler.Active.Scope(ProfilerScopeId.ObjectsGather))` (inside `if (kind.Dirty)`).
     - Wrap `DrawKind(...)` calls (in `drawOrder` and previews) with `using (PerformanceProfiler.Active.Scope(ProfilerScopeId.ObjectsDrawInstanced))` — or wrap `Gather` inside `Gather(kind)` and `DrawKind` inside `DrawKind(...)`? Wait: if `drawOrder` has 800 kinds, wrapping *inside* `DrawKind` would call `Stopwatch.GetTimestamp()` 800 times per frame when profiling is open, whereas wrapping the `DrawKind` call inside `DrawKind` OR wrapping the whole `foreach (var kind in drawOrder)` loop? Wait: `Gather` only runs when `kind.Dirty` (rare, after edits/culling changes), so wrapping inside `Gather` is very rare. Wrapping `DrawKind` directly vs wrapping the draw loop: `DrawKind` is called ~50-800 times per frame (`~0.02 ms` total for 800 `Stopwatch.GetTimestamp()` calls when open, 0 when closed), AND cleanly isolates `ObjectsGather` vs `ObjectsDrawInstanced` even when both happen in the same loop! Let's wrap inside `Gather` (`ObjectsGather`) and inside `DrawKind` (`ObjectsDrawInstanced`).
3. In `Assets/_Project/Scripts/World/MapObjectRendererPlacements.cs`:
   - Wrap `UpdatePlacements()` body in `using (PerformanceProfiler.Active.Scope(ProfilerScopeId.ObjectsPlacements))`.

- [ ] **Step 3: Compile check (`Editor.World`)**

Verify `Editor.World` compiles cleanly with zero errors/warnings via Roslyn / dotnet / Unity batch compile.

- [ ] **Step 4: Commit Task 2**

```bash
git add Assets/_Project/Scripts/World/MapGroundRenderer.cs Assets/_Project/Scripts/World/MapObjectRenderer.cs Assets/_Project/Scripts/World/MapObjectRendererPlacements.cs
git commit -m "Instrument ground and object renderers for performance profiler"
```

---

### Task 3: UI Shell, Canvas & Discrete Action Instrumentation (`Editor.UI`)

**Files:**
- Modify: `Assets/_Project/Scripts/UI/EditorShellBootstrap.cs`
- Modify: `Assets/_Project/Scripts/UI/EditorShellMapOpening.cs`
- Modify: `Assets/_Project/Scripts/UI/EditorShellPaths.cs`
- Modify: `Assets/_Project/Scripts/UI/MapCanvasElement.cs`
- Modify: `Assets/_Project/Scripts/UI/MapCanvasTraffic.cs`
- Modify: `Assets/_Project/Scripts/UI/MapCanvasSignalRoutes.cs`

**Interfaces:**
- Consumes from `OmsiMapEditor.Core`:
  - `PerformanceProfiler.Active.Scope(ProfilerScopeId)`
  - `PerformanceProfiler.Active.RecordEvent(string name, double durationMs, string detail = null, double timestampSeconds = -1.0)`

- [ ] **Step 1: Inspect target methods in `EditorShellBootstrap.cs`, `EditorShellMapOpening.cs`, `EditorShellPaths.cs`, `MapCanvasElement.cs`, `MapCanvasTraffic.cs`, and `MapCanvasSignalRoutes.cs`**

Locate exact lines for:
- `EditorShellBootstrap.LateUpdate()` (`FollowInspectorWithCamera()`, camera sync, `SyncRendererVisibilityWindows()`)
- `EditorShellBootstrap.RefreshAfterChange(...)`, `StartRoutesBuild(...)`, and `session.BuildReferenceIndex()` calls
- `EditorShellMapOpening.cs` (`OpenMapInBackground` / `FinishOpening` timing)
- `EditorShellPaths.cs` (`StartPathsBuild` / `BuildPaths` completion timing)
- `MapCanvasElement.cs` (`Draw(MeshGenerationContext)`, `DrawTiles`, `DrawSplines`, `DrawPaths`, `DrawRoutes`, `DrawMarkers3D`, `DrawPaths3D`, `TryPick3D`, `TryPickSpline3D`)
- `MapCanvasTraffic.cs` (`DrawTrafficLabels3D`)
- `MapCanvasSignalRoutes.cs` (`DrawSignalRoutes`)

- [ ] **Step 2: Instrument `EditorShellBootstrap.cs`, `EditorShellMapOpening.cs`, and `EditorShellPaths.cs`**

1. In `EditorShellBootstrap.LateUpdate()`:
   - Wrap the method body in `using (PerformanceProfiler.Active.Scope(ProfilerScopeId.ShellLateUpdate))`.
   - Wrap `FollowInspectorWithCamera()` in `using (PerformanceProfiler.Active.Scope(ProfilerScopeId.ShellInspectorFollow))`.
   - Wrap `SetOrbitView` / `SetView` + `UpdateZoomLabel` block in `using (PerformanceProfiler.Active.Scope(ProfilerScopeId.ShellCameraSync))`.
   - Wrap `SyncRendererVisibilityWindows()` in `using (PerformanceProfiler.Active.Scope(ProfilerScopeId.ShellVisibilitySync))`.
2. Discrete events (only timed with `Stopwatch` or `Time.realtimeSinceStartupAsDouble` when `PerformanceProfiler.Active.IsEnabled` or lightweight timestamp):
   - In `EditorShellMapOpening.cs`: record `OpenMap` duration from `OpenMapInBackground` start to `ShowMap` completion with map name + tile count.
   - In `EditorShellBootstrap.RefreshAfterChange`: measure with `Stopwatch.GetTimestamp()` when `IsEnabled` and call `PerformanceProfiler.Active.RecordEvent("RefreshAfterChange", ms)`.
   - Around `session.BuildReferenceIndex()` calls in `EditorShellBootstrap.cs`: add a small private helper `BuildReferenceIndexProfiled()` that records `BuildReferenceIndex` when `IsEnabled` (DRY — avoids duplicating stopwatch code at 3 call sites!).
   - In `EditorShellBootstrap.StartRoutesBuild`: measure background + apply or worker duration and record `RoutesRebuild` when completed.
   - In `EditorShellPaths.cs`: measure `BuildPaths` and record `PathsRebuild` on completion.

- [ ] **Step 3: Instrument `MapCanvasElement.cs`, `MapCanvasTraffic.cs`, and `MapCanvasSignalRoutes.cs`**

1. In `MapCanvasElement.cs`:
   - In `Draw(MeshGenerationContext)` (both 2D and 3D branches): wrap the draw pass in `using (PerformanceProfiler.Active.Scope(ProfilerScopeId.CanvasRedraw))`.
   - Wrap `DrawTiles(...)` with `CanvasTiles2D`, `DrawSplines(...)` with `CanvasSplines2D`, `DrawPaths(...)` with `CanvasPaths2D`, `DrawRoutes(...)` with `CanvasRoutes2D`.
   - Wrap `DrawMarkers3D(...)` with `CanvasMarkers3D`, `DrawPaths3D(...)` with `CanvasPaths3D`.
   - In `TryPick3D(...)` (and `TryPickSpline3D(...)` / right-click pick): record `Pick3D` via `RecordEvent("Pick3D", LastObjectPickMilliseconds + LastSplinePickMilliseconds, ...)` when `PerformanceProfiler.Active.IsEnabled` and duration `>= 1.0 ms` (or whenever called on click, not hover — verify whether `TryPick3D` runs on hover or only click!). *Note: inspect whether `TryPick3D` is called on pointer-move hover or only click; if called on hover, only record discrete event on click or when `>= 5.0 ms` so it doesn't spam the 50-entry event log.*
2. In `MapCanvasTraffic.cs`:
   - Wrap `DrawTrafficLabels3D(...)` with `CanvasTraffic3D`.
3. In `MapCanvasSignalRoutes.cs`:
   - Wrap `DrawSignalRoutes(...)` with `CanvasSignalRoutes`.

- [ ] **Step 4: Compile check (`Editor.UI`)**

Verify `Editor.UI` compiles cleanly.

- [ ] **Step 5: Commit Task 3**

```bash
git add Assets/_Project/Scripts/UI/EditorShellBootstrap.cs Assets/_Project/Scripts/UI/EditorShellMapOpening.cs Assets/_Project/Scripts/UI/EditorShellPaths.cs Assets/_Project/Scripts/UI/MapCanvasElement.cs Assets/_Project/Scripts/UI/MapCanvasTraffic.cs Assets/_Project/Scripts/UI/MapCanvasSignalRoutes.cs
git commit -m "Instrument UI shell, canvas redraws, and heavy actions"
```

---

### Task 4: Profiler Window, Sparkline, USS Styling, Localization & CLI Flag (`Editor.UI`, UXML/USS, Locales, Docs)

**Files:**
- Create: `Assets/_Project/Scripts/UI/ProfilerSparklineElement.cs`
- Create: `Assets/_Project/Scripts/UI/ProfilerWindow.cs`
- Create: `Assets/_Project/Scripts/UI/EditorShellProfiler.cs`
- Modify: `Assets/_Project/Scripts/UI/WindowsFileDialog.cs`
- Modify: `Assets/_Project/Scripts/UI/EditorShellBootstrap.cs`
- Modify: `Assets/_Project/Scripts/UI/EditorShellBottomBar.cs`
- Modify: `Assets/_Project/Scripts/UI/EditorShellLocalization.cs`
- Modify: `Assets/_Project/UI/Resources/EditorShell.uxml`
- Modify: `Assets/_Project/UI/Resources/EditorShell.uss`
- Modify: `locales/*/shell.json` (all 8 languages)
- Create: `locales/*/profiler.json` (all 8 languages)
- Modify: `Documentation/CommandLine.md`
- Modify: `Assets/_Project/Settings/PlayerAssetReview.txt` (if hashes change — update via Unity/build tool or verify)

**Interfaces:**
- Consumes from `OmsiMapEditor.Core`:
  - `PerformanceProfiler.Active`, `ProfilerScopeId`, `ProfilerScopeMetadata`, `ProfilerFrameSample`, `ProfilerScopeStats`, `ProfilerEventEntry`, `ProfilerSummarySnapshot`
- Produces in `OmsiMapEditor.UI`:
  - `internal sealed class ProfilerSparklineElement : VisualElement` (`SetFrames(IReadOnlyList<ProfilerFrameSample> frames)`, `MarkDirtyRepaint()`)
  - `internal sealed class ProfilerWindow : FloatingWindowFrame` (`UpdateView(PerformanceProfiler profiler, string memoryLine)`, `RefreshTexts()`, `SetPausedVisual(bool paused)`)
  - `internal sealed class ProfilerFrameDriver : MonoBehaviour` (`[DefaultExecutionOrder(-10000)]`)
  - `EditorShellBootstrap` partial methods (`InitializeProfiler`, `ToggleProfiler`, `OpenProfiler`, `CloseProfiler`)

- [ ] **Step 1: Add `TextFilter` to `WindowsFileDialog.cs`**

In `Assets/_Project/Scripts/UI/WindowsFileDialog.cs`, add:
```csharp
public static string TextFilter => Loc.T("filedialog.text") + "\0*.txt\0" + Loc.T("filedialog.all") + "\0*.*\0";
```
And add `"filedialog.text"` to all 8 `locales/*/filedialog.json` files (e.g., `"Text files (*.txt)"` in `en-US`).

- [ ] **Step 2: Create `ProfilerSparklineElement.cs`**

Create `Assets/_Project/Scripts/UI/ProfilerSparklineElement.cs`:
- Subclass `VisualElement` with USS class `"profiler-sparkline"`.
- Resolves `--mf-color-text-muted`, `--mf-color-success`, `--mf-color-warning`, `--mf-color-error`, `--mf-color-border-subtle` via `CustomStyleResolvedEvent` (no hardcoded raw hex colors in UI code when tokens exist; provide clean fallbacks).
- `generateVisualContent` draws:
  - Horizontal reference lines at `16.7 ms` (60 FPS) and `33.3 ms` (30 FPS), scaled to `max(35.0, maxVisibleFrameMs)` so normal frames fill cleanly and spikes remain legible.
  - One crisp vertical bar per buffered frame (`<= 240` bars), colored green (`< 16.7 ms`), yellow (`16.7–33.3 ms`), or red (`> 33.3 ms`).

- [ ] **Step 3: Create `ProfilerWindow.cs`**

Create `Assets/_Project/Scripts/UI/ProfilerWindow.cs : FloatingWindowFrame`:
- Uses `FloatingWindowOptions`:
  - `Icon = "activity"`
  - `TitleKey = "profiler.title"`
  - `CollapseTooltipKey = "profiler.collapse.tooltip"`
  - `ExpandTooltipKey = "profiler.expand.tooltip"`
  - `CloseTooltipKey = "profiler.close.tooltip"`
  - `ResizeTooltipKey = "profiler.resize.tooltip"`
  - `DefaultSize = new Vector2(640f, 560f)`
  - `LeastSize = new Vector2(440f, 360f)`
- Body layout (styled via `.profiler-*` USS classes, **zero** unmarked inline sizes):
  1. Top controls row (`.profiler-controls`): `Pause` / `Resume` button (`pause` / `play` icon), `Clear` button (`trash-2` icon), and right-aligned current FPS / frame time badge.
  2. Summary grid (`.profiler-summary`): FPS + Frame (`avg / p95 / max ms`), Main / Render thread ms, Canvas redraws/s, Draw calls / Batches / Triangles, GC Alloc KB/f + GC runs, Mono / Unity memory MB.
  3. `ProfilerSparklineElement` inside a `.profiler-sparkline-box` with `16.7 ms` / `33.3 ms` legend caption.
  4. Section header + `ScrollView` (`.profiler-scopes-scroll`) with pre-allocated row pool (`ProfilerScopeId.Count` rows) showing `Scope | Avg ms | P95 ms | Max ms | Last ms | Calls/f`; parent scopes sorted by `AvgMs` descending with their child scopes indented beneath them (`  └ ...`).
  5. Section header + `ScrollView` (`.profiler-events-scroll`) with pre-allocated row pool (`50` rows) showing newest-first spikes (`> 33.3 ms`) and discrete heavy actions (`+00:12.4  RefreshAfterChange  41.7 ms  tile 0,-1`).
  6. Calls `CompleteFrame()` and wires `Footer`:
     - `StatusLabel` (`Recording · N frames` / `Paused · N frames`)
     - `DiscardButton` (`profiler.copy` — `Copy report`, removes `.dialog-primary`)
     - `ApplyButton` (`profiler.save` — `Save report...`)
- Exposes `RefreshTexts()` for live language switching without rebuilding elements.

- [ ] **Step 4: Create `EditorShellProfiler.cs` & wire into `EditorShellBootstrap.cs`, `EditorShellBottomBar.cs`, `EditorShellLocalization.cs`, `EditorShell.uxml`, `EditorShell.uss`**

1. `Assets/_Project/Scripts/UI/EditorShellProfiler.cs`:
   - `ProfilerFrameDriver : MonoBehaviour` with `[DefaultExecutionOrder(-10000)]`: calls `owner?.OnProfilerFrameStart()` in `Update()`.
   - `InitializeProfiler(VisualElement root, VisualElement toolsMenu)`:
     - Queries `"profiler-menu-item"`, connects click to `HidePopup(toolsMenu); OpenProfiler();`.
     - Instantiates `ProfilerWindow`, sets initial `BottomInset`, adds to `(objectsPanelHost.parent ?? objectsPanelHost)`, hides (`DisplayStyle.None`), and registers `RegisterOverlay(profilerWindow, false, CloseProfiler)`.
     - Creates `ProfilerFrameDriver` component (disabled until profiler opens).
   - `OpenProfiler()` / `CloseProfiler()` / `ToggleProfiler()`:
     - When opening: starts `ProfilerRecorder`s (`Main Thread`, `Render Thread`, `GC Allocated In Frame`, `Draw Calls Count`, `Batches Count`, `Triangles Count`), enables `PerformanceProfiler.Active.SetEnabled(true)`, sets `hasActiveFrame = false`, enables `ProfilerFrameDriver`, shows `profilerWindow`, brings to front, and schedules/updates 4 Hz UI refresh.
     - When closing: disables `ProfilerFrameDriver`, calls `PerformanceProfiler.Active.SetEnabled(false)`, disposes all `ProfilerRecorder`s, hides `profilerWindow`.
   - `OnProfilerFrameStart()`:
     - If `!profilerOpen`: return.
     - If `hasActiveFrame`: reads `Time.unscaledDeltaTime * 1000.0`, `ProfilerRecorder.LastValue`, `GC.CollectionCount(0)` delta, and calls `PerformanceProfiler.Active.EndFrame(...)`.
     - Calls `PerformanceProfiler.Active.BeginFrame()` and sets `hasActiveFrame = true`.
     - Every `0.25f` seconds (4 Hz): calls `profilerWindow.UpdateView(PerformanceProfiler.Active, BenchmarkMemory())`.
   - `CopyProfilerReport()` & `SaveProfilerReport()`:
     - Builds header (`OMSI MapWorks` version, CPU/GPU/RAM, active map name & tile/object/spline counts, 2D/3D mode, visibility radius) + `BenchmarkMemory()` and calls `PerformanceProfiler.Active.BuildReport(header, memory)`.
     - `CopyProfilerReport()` sets `GUIUtility.systemCopyBuffer` and updates status (`profiler.status.copied`).
     - `SaveProfilerReport()` calls `WindowsFileDialog.SaveFile(Loc.T("profiler.save.title"), WindowsFileDialog.TextFilter, "txt", "mapworks-profile.txt")` and writes UTF-8 (without BOM) with IO error handling + status feedback.
   - `OnDestroy` / release cleanup: disposes `ProfilerRecorder`s cleanly.
2. `Assets/_Project/Scripts/UI/EditorShellBootstrap.cs`:
   - Call `InitializeProfiler(root, toolsMenu);` during setup (right near `InitializeSatellite` / `InitializeBugReport`).
   - In `OnShortcut(KeyDownEvent evt)`: handle `KeyCode.F8` (when `!evt.ctrlKey && !evt.commandKey && !evt.altKey && !evt.shiftKey` — toggles `ToggleProfiler()` and `evt.StopPropagation()`).
   - In startup coroutine (around `-benchmark` / command line handling): if `Array.IndexOf(args, "-profiler") >= 0`, call `OpenProfiler();`.
3. `Assets/_Project/Scripts/UI/EditorShellBottomBar.cs`:
   - In `ApplyBottomBarHeight`: `if (profilerWindow != null) profilerWindow.BottomInset = toolBottom;`.
4. `Assets/_Project/Scripts/UI/EditorShellLocalization.cs`:
   - Add `("profiler-menu-item", "text", "menu.view.profiler")` and `("profiler-menu-item", "tooltip", "menu.view.profiler.tooltip")` to `UxmlTexts`.
   - Call `profilerWindow?.RefreshTexts();` in `OnLanguageChanged()`.
5. `Assets/_Project/UI/Resources/EditorShell.uxml`:
   - Under `tools-menu`, before the divider or after `road-builder-menu-item`:
     `<ui:Button name="profiler-menu-item" text="Performance profiler..." class="menu-popup-item" />`
6. `Assets/_Project/UI/Resources/EditorShell.uss`:
   - Add `.profiler-controls`, `.profiler-control-button`, `.profiler-fps-badge`, `.profiler-summary`, `.profiler-stat`, `.profiler-stat-label`, `.profiler-stat-value`, `.profiler-sparkline-box`, `.profiler-sparkline`, `.profiler-sparkline-legend`, `.profiler-section-title`, `.profiler-scroll`, `.profiler-table-head`, `.profiler-row`, `.profiler-row-child`, `.profiler-row-spike`, `.profiler-cell-name`, `.profiler-cell-num`, `.profiler-event-time`, `.profiler-event-detail` using `--mf-*` tokens only.

- [ ] **Step 5: Add localization keys across all 8 languages & update `Documentation/CommandLine.md`**

- Update `locales/*/shell.json` (`menu.view.profiler`, `menu.view.profiler.tooltip`) and `locales/*/filedialog.json` (`filedialog.text`) across `en-US`, `de-DE`, `cs-CZ`, `es-ES`, `fr-FR`, `it-IT`, `pl-PL`, `pt-PT`.
- Create `locales/*/profiler.json` across all 8 languages containing every `profiler.*` key used in `ProfilerWindow.cs` and `EditorShellProfiler.cs`.
- Document `-profiler` in `Documentation/CommandLine.md`.

- [ ] **Step 6: Verify `LocaleCheck --strict`, UI rule tests, and commit Task 4**

Run `dotnet run --project Tools/LocaleCheck -- locales --strict` (expect `0 error(s), 0 warning(s)`).
Commit Task 4 in the feature worktree.

---

### Task 5: End-to-End Verification (EditMode Suite, Player Build, Runtime Smoke Check)

**Files:**
- Modify (if needed): `Assets/_Project/Settings/PlayerAssetReview.txt` (via Unity `RecordReviewedPlayerAssets` or reviewed SHA-256 update for `EditorShell.uxml` / `EditorShell.uss`)

- [ ] **Step 1: Run `LocaleCheck` and EditMode tests**

1. Run `dotnet run --project Tools/LocaleCheck -- locales --strict`.
2. Run EditMode tests (`PerformanceProfilerTests`, `UnusedStyleClassTests`, `LocalizationKeyUsageTests`, `ElementNameLookupTests`, `DialogCodeRulesTests`, `UiLayoutRulesTests`, `UiTokenContrastTests`, `ShortcutMapTests`, `OverlayRegistryTests`) — both fast .NET/NUnit check and Unity batch-mode EditMode runner on a scratch copy (or directly if Unity is free).
3. Fix any rule failures (unused USS classes, missing locale keys, unmarked inline sizes, missing `.meta` files, `PlayerAssetReview.txt` hash mismatch).

- [ ] **Step 2: Build Linux Player & verify with `-profiler`**

1. Build Linux player via Unity batch mode (or `Tools/BuildLinuxRelease.sh` / `LinuxPlayerBuild.Build`) in the background and verify `OmsiContentBoundary` passes with zero unreviewed asset warnings.
2. Launch the built player with `-profiler` (and a test map / `-screenshot`), inspect the screenshot via `read_file` to verify the profiler window renders cleanly with live FPS/counters/sparkline/scopes, and check `Player.log` for zero exceptions or missing-key warnings.

---

## Self-Review Checklist

- **Spec coverage:**
  - Activation & zero overhead when closed: Task 1 (`IsEnabled` gate), Task 4 (`OpenProfiler` / `CloseProfiler`, `F8`, `Tools > Performance profiler...`, `-profiler`).
  - Unity `ProfilerRecorder` counters + Mono/Unity memory: Task 4 (`EditorShellProfiler.cs`).
  - `Editor.World` scopes (`MapGroundRenderer`, `MapObjectRenderer`): Task 2.
  - `Editor.UI` scopes & discrete actions (`EditorShellBootstrap`, `MapCanvasElement`, `EditorShellMapOpening`, `EditorShellPaths`, `MapCanvasTraffic`, `MapCanvasSignalRoutes`): Task 3.
  - UI layout (`FloatingWindowFrame` footer + top controls + summary + `Painter2D` sparkline + indented scope table + spikes/events list + 4 Hz refresh + Copy/Save export): Task 4.
  - 8-language localization, USS token rules, `CommandLine.md`, `PlayerAssetReview.txt`, unit tests, and player verification: Tasks 4 & 5.
- **Placeholders:** None — exact file paths, assembly boundaries, method signatures, and test expectations are specified.
- **Type consistency:** `PerformanceProfiler.Active`, `ProfilerScopeId`, `ProfilerScopeMetadata`, `ProfilerFrameSample`, `ProfilerScopeStats`, `ProfilerEventEntry`, `ProfilerSummarySnapshot`, `ProfilerSparklineElement`, `ProfilerWindow`, `ProfilerFrameDriver`, `WindowsFileDialog.TextFilter` match across all tasks.
