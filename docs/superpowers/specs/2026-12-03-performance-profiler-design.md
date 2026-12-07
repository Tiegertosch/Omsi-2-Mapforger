# Performance Profiler Design

**Date:** 2026-12-03
**Status:** Approved

## Goal

Add an in-app live performance profiler window (`Tools > Performance profiler...`, `F8`, or `-profiler`) with snapshot/report export to diagnose runtime frame-time bottlenecks, GC spikes, and slow discrete editor actions in OMSI MapWorks.

## Scope & Requirements

- **Activation & Overhead:**
  - Recording starts only when the profiler window is opened (`IsEnabled == true`) and stops immediately when closed (`IsEnabled == false`), disposing Unity `ProfilerRecorder` instances so there is zero runtime measurement overhead while closed.
  - Opened via **Tools > Performance profiler...**, the **`F8`** shortcut (outside text inputs and modal dialogs), or the **`-profiler`** command-line flag.
  - Registered in `OverlayRegistry` as a non-modal floating window (`modal: false`) so `Esc` closes it cleanly while keeping 2D/3D map navigation and editing interactive.
- **Metrics & Instrumentation:**
  - **Unity Counters (`ProfilerRecorder` + `Profiler`):**
    - `Main Thread` ms, `Render Thread` ms (`ProfilerCategory.Internal`).
    - `GC Allocated In Frame` KB/frame (`ProfilerCategory.Memory`) and `GC.CollectionCount(0..2)` delta.
    - `Draw Calls Count`, `Batches Count`, `Triangles Count` (`ProfilerCategory.Render`, guarded by `.Valid` so unsupported counters render `-`).
    - Memory snapshot: Mono used / heap MB (`Profiler.GetMonoUsedSizeLong()`, `Profiler.GetMonoHeapSizeLong()`) and Unity allocated / reserved MB (`Profiler.GetTotalAllocatedMemoryLong()`, `Profiler.GetTotalReservedMemoryLong()`).
  - **MapWorks Per-Frame Scopes (`Editor.World` & `Editor.UI`):**
    - `MapGroundRenderer.Update`: `GroundUpdate` (`GroundContours`, `GroundMeshBuild`, `GroundMaskUpload`).
    - `MapObjectRenderer.Update` & `LateUpdate`: `ObjectsUpdate`, `ObjectsPlacements` (`UpdatePlacements`), `ObjectsLateUpdate` (`ObjectsVisibility`, `ObjectsGather`, `ObjectsDrawInstanced`).
    - `EditorShellBootstrap.LateUpdate`: `ShellLateUpdate` (`ShellInspectorFollow`, `ShellCameraSync`, `ShellVisibilitySync`).
    - `MapCanvasElement.Draw`: `CanvasRedraw` (plus canvas redraws/second) broken down into `CanvasTiles2D`, `CanvasSplines2D`, `CanvasPaths2D`, `CanvasRoutes2D`, `CanvasMarkers3D`, `CanvasPaths3D`, `CanvasTraffic3D`, `CanvasSignalRoutes`.
  - **Discrete Heavy Actions & Spikes:**
    - Ring buffer of the 50 most recent entries, recording any frame whose total duration exceeds `33.3 ms` plus one-off/async-completion events (`OpenMap`, `RefreshAfterChange`, `BuildReferenceIndex`, `Pick3D`, `RoutesRebuild`, `PathsRebuild`) with timestamp, duration in ms, and brief context.
- **UI & Export (`ProfilerWindow : FloatingWindowFrame`):**
  - Built on `FloatingWindowFrame` (draggable, resizable, collapsible, clamped above the bottom bar via `EditorShellBottomBar`, remembers position across toggles, Lucide `activity` icon) and styled exclusively with `--mf-*` USS tokens in `EditorShell.uss`.
  - **Top control strip:** `Pause` / `Resume` and `Clear`.
  - **FloatingWindowFrame footer:** `StatusLabel` (`Recording · N frames` / `Paused · N frames`), `DiscardButton` (`Copy report`), and `ApplyButton` (`Save report...` via `WindowsFileDialog.SaveFile`, which handles both Windows and Linux Zenity).
  - **Summary strip:** FPS, Frame ms (`avg / p95 / max`), Main Thread ms, Render Thread ms, Canvas redraws/s, Draw Calls / Batches / Triangles, GC Alloc KB/frame + GC runs, Managed / Unity memory MB.
  - **Frame-time sparkline:** `Painter2D` bar element over the buffered frames, color-coded by budget (`< 16.7 ms` normal/green, `16.7–33.3 ms` warning/yellow, `> 33.3 ms` spike/red).
  - **Subsystem breakdown (`ScrollView`):** parent scopes sorted by `avg ms` descending with indented sub-scopes underneath (`Scope | Avg ms | P95 ms | Max ms | Last ms | Calls/f`), making inclusive vs. child timings unambiguous.
  - **Recent spikes & actions (`ScrollView`):** newest-first list of frame spikes (`> 33.3 ms`) and discrete actions.
  - **Throttled UI refresh (4 Hz / `0.25 s`):** prevents UI Toolkit text/layout churn from skewing frame times; pausing freezes display and stops adding new samples/events until resumed, while keeping `ProfilerRecorder`s ready for instant resume.
  - **Report export:** plain-text report with app/system/map header, summary metrics, memory, sorted subsystem table, and recent spikes/actions, shared by both `Copy report` (`GUIUtility.systemCopyBuffer`) and `Save report...`.
- **Non-goals / YAGNI:**
  - No background recording when the profiler window is closed.
  - No persisted open-state preference across app restarts (`-profiler` covers startup launch).
  - No deep per-object or per-draw-call flamegraph tree; flat subsystem + sub-phase scopes are sufficient to isolate rendering vs. UI vs. scripting bottlenecks.

## Architecture

### 1. Core Session & Aggregation (`Editor.Core`)

- `Assets/_Project/Scripts/Core/PerformanceProfiler.cs`:
  - `ProfilerScopeId` enum listing all fixed scopes (`GroundUpdate`, `GroundContours`, `GroundMeshBuild`, `GroundMaskUpload`, `ObjectsUpdate`, `ObjectsPlacements`, `ObjectsLateUpdate`, `ObjectsVisibility`, `ObjectsGather`, `ObjectsDrawInstanced`, `ShellLateUpdate`, `ShellInspectorFollow`, `ShellCameraSync`, `ShellVisibilitySync`, `CanvasRedraw`, `CanvasTiles2D`, `CanvasSplines2D`, `CanvasPaths2D`, `CanvasRoutes2D`, `CanvasMarkers3D`, `CanvasPaths3D`, `CanvasTraffic3D`, `CanvasSignalRoutes`).
  - `ProfilerFrameSample` struct: frame ms, main thread ms, render thread ms, GC alloc KB, GC delta, draw calls, batches, triangles, canvas redraw count, plus fixed-length array of per-scope ms & call counts for that frame.
  - `ProfilerScopeStats` readonly struct: `Scope`, `AvgMs`, `P95Ms`, `MaxMs`, `LastMs`, `AvgCallsPerFrame`.
  - `ProfilerEventEntry` readonly struct: `TimestampSeconds`, `Name`, `DurationMs`, `Detail`, `IsFrameSpike`.
  - `PerformanceProfiler` class (with `public static readonly PerformanceProfiler Active = new PerformanceProfiler();` and `public PerformanceProfiler(int frameCapacity = 240, int eventCapacity = 50)` for isolated unit testing):
    - `IsEnabled`, `IsPaused`, `SampleCount`, `SpikeThresholdMs` (`33.3`).
    - `SetEnabled(bool enabled)`, `SetPaused(bool paused)`, `Clear()`.
    - `Scope(ProfilerScopeId id)` returning a `readonly struct ScopeToken : IDisposable` (no-op when `!IsEnabled || IsPaused`, uses `Stopwatch.GetTimestamp()`).
    - `BeginFrame()` / `EndFrame(double frameMs, double mainThreadMs, double renderThreadMs, double gcAllocKb, int gcCollections, long drawCalls, long batches, long triangles)` commits the accumulated per-frame scope timings into the ring buffer and appends a spike entry if `frameMs > 33.3`.
    - `RecordEvent(string name, double durationMs, string detail = null)` appends a discrete heavy action when enabled and unpaused (synchronized with a dedicated event lock so background-task completions can record safely without touching main-thread scope accumulators).
    - `CopyFrames(...)`, `ComputeScopeStats(...)` (sorted by `AvgMs` descending), `CopyEvents(...)`, and `BuildReport(...)`.

### 2. World & UI Instrumentation (`Editor.World`, `Editor.UI`)

- **`Editor.World` (`MapGroundRenderer.cs`, `MapObjectRenderer.cs`, `MapObjectRendererPlacements.cs`):**
  - Wrap `MapGroundRenderer.Update` and its `UpdateContours`, `ContinueBuild` (`GroundMeshBuild`), and `UpdateMasks` (`GroundMaskUpload`) calls with `PerformanceProfiler.Active.Scope(...)`.
  - Wrap `MapObjectRenderer.Update`, `UpdatePlacements`, `LateUpdate`, `UpdateVisibility`, `Gather`, and `DrawKind` loops with `PerformanceProfiler.Active.Scope(...)`.
- **`Editor.UI` (`EditorShellBootstrap.cs`, `MapCanvasElement.cs`, `EditorShellBenchmark.cs` / picking / rebuild paths):**
  - Wrap `EditorShellBootstrap.LateUpdate` and its sub-calls (`FollowInspectorWithCamera`, camera sync, `SyncRendererVisibilityWindows`), plus `MapCanvasElement.Draw` (`CanvasRedraw`) and its 2D/3D sub-methods.
  - Record discrete actions via `PerformanceProfiler.Active.RecordEvent(...)` on map open completion, `RefreshAfterChange`, `BuildReferenceIndex`, 3D picking, route rebuild, and path rebuild.

### 3. Profiler Controller & UI (`Editor.UI`)

- `Assets/_Project/Scripts/UI/ProfilerSparklineElement.cs`:
  - Lightweight `VisualElement` using `generateVisualContent` (`Painter2D`) to draw vertical bars for buffered frame times against `16.7 ms` (60 FPS) and `33.3 ms` (30 FPS) reference lines, using USS-resolved colors (`--mf-color-text-muted`, `--mf-color-accent`, `--mf-color-warning`, `--mf-color-danger`).
- `Assets/_Project/Scripts/UI/ProfilerWindow.cs`:
  - Subclass of `FloatingWindowFrame` with `DefaultSize = (640, 560)` and `LeastSize = (440, 360)`.
  - Builds the control strip, summary grid, `ProfilerSparklineElement`, scope table `ScrollView`, and spike/event `ScrollView` using USS classes in `EditorShell.uss` (no unmarked inline sizes).
  - Pre-allocates fixed row elements for scopes/events (or pools them) so 4 Hz refreshes avoid per-tick element allocation.
- `Assets/_Project/Scripts/UI/EditorShellProfiler.cs` (`partial class EditorShellBootstrap`) + `ProfilerFrameDriver` (`[DefaultExecutionOrder(-10000)]` `MonoBehaviour`):
  - Owns `ProfilerWindow`, `ProfilerRecorder` lifecycle (`Main Thread`, `Render Thread`, `GC Allocated In Frame`, `Draw Calls Count`, `Batches Count`, `Triangles Count`), frame boundary sampling (`EndFrame` / `BeginFrame` in `ProfilerFrameDriver.Update()` so all `Update`, `LateUpdate`, and UI Toolkit `generateVisualContent` scopes of frame N stay together before frame N+1 begins; the very first partial frame when opened mid-frame is skipped via `hasActiveFrame`), `Tools > Performance profiler...` menu item, `F8` toggle, `-profiler` CLI flag, and `Save report...` / `Copy report` actions (`WindowsFileDialog.SaveFile`).
  - Registers `ProfilerWindow` via `RegisterOverlay(profilerWindow, false, CloseProfiler)` so `Esc`, the header close button, `F8`, and the menu toggle all share `CloseProfiler()`, and updates `profilerWindow.BottomInset` from `EditorShellBottomBar.cs`.

### 4. Localization, Styling & Documentation

- **`EditorShell.uxml` & `EditorShell.uss`:**
  - Add `<ui:Button name="profiler-menu-item" text="Performance profiler..." class="menu-popup-item" />` to `tools-menu` (and bind localized label in `EditorShellProfiler.cs`).
  - Add `.profiler-*` classes using `--mf-*` tokens (`max-width: 100%`, `max-height: 100%` rules consistent with `UiLayoutRulesTests`).
  - Update `Assets/_Project/Settings/PlayerAssetReview.txt` if required by `OmsiContentBoundary`.
- **Locales (`locales/*/menus.json`, `locales/*/profiler.json`):**
  - Add all new keys across all 8 language folders (`en-US`, `de-DE`, `cs-CZ`, `es-ES`, `fr-FR`, `it-IT`, `pl-PL`, `pt-PT`) and validate with `dotnet run --project Tools/LocaleCheck -- locales --strict`.
- **Docs (`Documentation/CommandLine.md`):**
  - Document `-profiler`.

## Verification Strategy

1. **EditMode tests (`Assets/_Project/Tests/Editor/PerformanceProfilerTests.cs`):**
   - Verify disabled-by-default gate drops scopes/events with zero recorded samples.
   - Verify ring-buffer capacity, wrap-around, `avg`/`p95`/`max`/`last`, `AvgCallsPerFrame`, pause/resume, and clear.
   - Verify frame spikes (`> 33.3 ms`) and discrete event ring-buffer capping.
   - Verify `BuildReport` output format and zero-sample edge case.
2. **Existing test suites & validators:**
   - Run targeted/relevant EditMode tests (`PerformanceProfilerTests`, `UnusedStyleClassTests`, `LocalizationKeyUsageTests`, `ElementNameLookupTests`, `DialogCodeRulesTests`, `UiLayoutRulesTests`, `UiTokenContrastTests`).
   - Run `dotnet run --project Tools/LocaleCheck -- locales --strict`.
3. **Player verification:**
   - Build Linux player and launch with `-profiler` (and a map) to verify rendering, live telemetry updates, sparkline, and report export without console errors.
