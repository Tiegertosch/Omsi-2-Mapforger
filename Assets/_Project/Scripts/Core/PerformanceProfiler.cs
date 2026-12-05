using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace OmsiMapEditor.Core
{
    public enum ProfilerScopeId
    {
        GroundUpdate,
        GroundContours,
        GroundMeshBuild,
        GroundMaskUpload,
        ObjectsUpdate,
        ObjectsPlacements,
        ObjectsLateUpdate,
        ObjectsVisibility,
        ObjectsGather,
        ObjectsDrawInstanced,
        ShellLateUpdate,
        ShellInspectorFollow,
        ShellCameraSync,
        ShellVisibilitySync,
        CanvasRedraw,
        CanvasTiles2D,
        CanvasSplines2D,
        CanvasPaths2D,
        CanvasRoutes2D,
        CanvasMarkers3D,
        CanvasPaths3D,
        CanvasTraffic3D,
        CanvasSignalRoutes,
        ObjectsBuildKind,
        ObjectsTextureDds,
        ObjectsTextureImage,
        ObjectsTextureEncoded,
        ObjectsTextureCompress,
        ObjectsMaterialReorder,
        ObjectsModelFlags,
        ObjectsPreviewUpdate,
        ShellToolUpdate,
        ShellAerialUpdate,
        ShellToolPreview,
        ShellLayoutUpdate,
        SplineDelete,
        SplineDeleteEdit,
        SplineDeleteRefresh,
        SplinePlace,
        SplineRefreshCanvas,
        SplineRefreshMeshes,
        SplineRefreshHoles,
        SplineRefreshPorts,
        ObjectsTexturePrepared,
        CanvasOutlines,
        CanvasObjects,
        CanvasTileAdders,
        CanvasObjectsByTile,
        CanvasSplineRibbons,
        TerrainRefresh,
        PreviewCacheRead,
        Count
    }

    public readonly struct ProfilerScopeInfo
    {
        public ProfilerScopeId Id { get; }
        public string DisplayName { get; }
        public ProfilerScopeId? Parent { get; }

        public ProfilerScopeInfo(ProfilerScopeId id, string displayName, ProfilerScopeId? parent)
        {
            Id = id;
            DisplayName = displayName;
            Parent = parent;
        }
    }

    public static class ProfilerScopeMetadata
    {
        private static readonly ProfilerScopeInfo[] Infos = BuildInfos();

        public static ProfilerScopeInfo GetInfo(ProfilerScopeId id)
        {
            var index = (int)id;
            if (index >= 0 && index < Infos.Length)
                return Infos[index];

            return new ProfilerScopeInfo(id, id.ToString(), null);
        }

        private static ProfilerScopeInfo[] BuildInfos()
        {
            var infos = new ProfilerScopeInfo[(int)ProfilerScopeId.Count];
            Set(infos, ProfilerScopeId.GroundUpdate, "Ground Update", null);
            Set(infos, ProfilerScopeId.GroundContours, "Ground Contours", ProfilerScopeId.GroundUpdate);
            Set(infos, ProfilerScopeId.GroundMeshBuild, "Ground Mesh Build", ProfilerScopeId.GroundUpdate);
            Set(infos, ProfilerScopeId.GroundMaskUpload, "Ground Mask Upload", ProfilerScopeId.GroundUpdate);

            Set(infos, ProfilerScopeId.ObjectsUpdate, "Objects Update", null);
            Set(infos, ProfilerScopeId.ObjectsPlacements, "Objects Placements", ProfilerScopeId.ObjectsUpdate);
            Set(infos, ProfilerScopeId.ObjectsBuildKind, "Object Model Builds", ProfilerScopeId.ObjectsUpdate);
            Set(infos, ProfilerScopeId.ObjectsTextureDds, "DDS Upload", ProfilerScopeId.ObjectsBuildKind);
            Set(infos, ProfilerScopeId.ObjectsTextureImage, "Decoded Image Upload", ProfilerScopeId.ObjectsBuildKind);
            Set(infos, ProfilerScopeId.ObjectsTextureEncoded, "PNG/JPEG Decode and Upload", ProfilerScopeId.ObjectsBuildKind);
            Set(infos, ProfilerScopeId.ObjectsTexturePrepared, "Worker-Decoded Texture Upload", ProfilerScopeId.ObjectsBuildKind);
            Set(infos, ProfilerScopeId.ObjectsTextureCompress, "Runtime Texture Compression", ProfilerScopeId.ObjectsBuildKind);
            Set(infos, ProfilerScopeId.ObjectsMaterialReorder, "Object Material Reorder", ProfilerScopeId.ObjectsUpdate);
            Set(infos, ProfilerScopeId.ObjectsModelFlags, "Object Model Flags", ProfilerScopeId.ObjectsUpdate);
            Set(infos, ProfilerScopeId.ObjectsPreviewUpdate, "Object Preview Update", ProfilerScopeId.ObjectsUpdate);

            Set(infos, ProfilerScopeId.ObjectsLateUpdate, "Objects Late Update", null);
            Set(infos, ProfilerScopeId.ObjectsVisibility, "Objects Visibility", ProfilerScopeId.ObjectsLateUpdate);
            Set(infos, ProfilerScopeId.ObjectsGather, "Objects Gather", ProfilerScopeId.ObjectsLateUpdate);
            Set(infos, ProfilerScopeId.ObjectsDrawInstanced, "Objects Draw Instanced", ProfilerScopeId.ObjectsLateUpdate);

            Set(infos, ProfilerScopeId.ShellLateUpdate, "Shell Late Update", null);
            Set(infos, ProfilerScopeId.ShellInspectorFollow, "Shell Inspector Follow", ProfilerScopeId.ShellLateUpdate);
            Set(infos, ProfilerScopeId.ShellCameraSync, "Shell Camera Sync", ProfilerScopeId.ShellLateUpdate);
            Set(infos, ProfilerScopeId.ShellVisibilitySync, "Shell Visibility Sync", ProfilerScopeId.ShellLateUpdate);
            Set(infos, ProfilerScopeId.ShellToolUpdate, "Shell Tools and Rollback", ProfilerScopeId.ShellLateUpdate);
            Set(infos, ProfilerScopeId.ShellAerialUpdate, "Shell Aerial Update", ProfilerScopeId.ShellLateUpdate);
            Set(infos, ProfilerScopeId.ShellToolPreview, "Shell Signal and Terrain", ProfilerScopeId.ShellLateUpdate);
            Set(infos, ProfilerScopeId.ShellLayoutUpdate, "Shell Map Layout", ProfilerScopeId.ShellLateUpdate);

            Set(infos, ProfilerScopeId.SplineDelete, "Spline Delete", null);
            Set(infos, ProfilerScopeId.SplineDeleteEdit, "Spline Delete Edits", ProfilerScopeId.SplineDelete);
            Set(infos, ProfilerScopeId.SplineDeleteRefresh, "Spline Delete View Refresh", ProfilerScopeId.SplineDelete);
            Set(infos, ProfilerScopeId.SplinePlace, "Spline Place", null);
            Set(infos, ProfilerScopeId.SplineRefreshCanvas, "Spline Refresh Canvas", null);
            Set(infos, ProfilerScopeId.SplineRefreshMeshes, "Spline Refresh Meshes", null);
            Set(infos, ProfilerScopeId.SplineRefreshHoles, "Spline Refresh Holes", null);
            Set(infos, ProfilerScopeId.SplineRefreshPorts, "Spline Refresh Ports", null);

            Set(infos, ProfilerScopeId.CanvasRedraw, "Canvas Redraw", null);
            Set(infos, ProfilerScopeId.CanvasTiles2D, "Canvas Tiles 2D", ProfilerScopeId.CanvasRedraw);
            Set(infos, ProfilerScopeId.CanvasSplines2D, "Canvas Splines 2D", ProfilerScopeId.CanvasRedraw);
            Set(infos, ProfilerScopeId.CanvasPaths2D, "Canvas Paths 2D", ProfilerScopeId.CanvasRedraw);
            Set(infos, ProfilerScopeId.CanvasRoutes2D, "Canvas Routes 2D", ProfilerScopeId.CanvasRedraw);
            Set(infos, ProfilerScopeId.CanvasMarkers3D, "Canvas Markers 3D", ProfilerScopeId.CanvasRedraw);
            Set(infos, ProfilerScopeId.CanvasPaths3D, "Canvas Paths 3D", ProfilerScopeId.CanvasRedraw);
            Set(infos, ProfilerScopeId.CanvasTraffic3D, "Canvas Traffic 3D", ProfilerScopeId.CanvasRedraw);
            Set(infos, ProfilerScopeId.CanvasSignalRoutes, "Canvas Signal Routes", ProfilerScopeId.CanvasRedraw);
            Set(infos, ProfilerScopeId.CanvasOutlines, "Canvas Outlines", ProfilerScopeId.CanvasRedraw);
            Set(infos, ProfilerScopeId.CanvasObjects, "Canvas Objects", ProfilerScopeId.CanvasRedraw);
            Set(infos, ProfilerScopeId.CanvasTileAdders, "Canvas Tile Adders", ProfilerScopeId.CanvasRedraw);
            Set(infos, ProfilerScopeId.CanvasObjectsByTile, "Canvas Objects By Tile", null);
            Set(infos, ProfilerScopeId.CanvasSplineRibbons, "Canvas Spline Ribbons", null);
            Set(infos, ProfilerScopeId.TerrainRefresh, "Terrain Refresh", null);
            Set(infos, ProfilerScopeId.PreviewCacheRead, "Preview Cache Read", ProfilerScopeId.ObjectsPreviewUpdate);
            return infos;
        }

        private static void Set(
            ProfilerScopeInfo[] infos,
            ProfilerScopeId id,
            string displayName,
            ProfilerScopeId? parent)
        {
            infos[(int)id] = new ProfilerScopeInfo(id, displayName, parent);
        }
    }

    public readonly struct ProfilerFrameSample
    {
        private readonly double[] scopeMs;
        private readonly int[] scopeCalls;

        public double FrameMs { get; }
        public double MainThreadMs { get; }
        public double RenderThreadMs { get; }
        public double GcAllocKb { get; }
        public int GcCollections { get; }
        public long DrawCalls { get; }
        public long Batches { get; }
        public long Triangles { get; }
        public int CanvasRedraws { get; }

        internal ProfilerFrameSample(
            double frameMs,
            double mainThreadMs,
            double renderThreadMs,
            double gcAllocKb,
            int gcCollections,
            long drawCalls,
            long batches,
            long triangles,
            int canvasRedraws,
            double[] scopeMs,
            int[] scopeCalls)
        {
            FrameMs = frameMs;
            MainThreadMs = mainThreadMs;
            RenderThreadMs = renderThreadMs;
            GcAllocKb = gcAllocKb;
            GcCollections = gcCollections;
            DrawCalls = drawCalls;
            Batches = batches;
            Triangles = triangles;
            CanvasRedraws = canvasRedraws;
            this.scopeMs = scopeMs;
            this.scopeCalls = scopeCalls;
        }

        public double ScopeMs(ProfilerScopeId scope)
        {
            var index = (int)scope;
            if (scopeMs == null || index < 0 || index >= scopeMs.Length)
                return 0.0;

            return scopeMs[index];
        }

        public int ScopeCalls(ProfilerScopeId scope)
        {
            var index = (int)scope;
            if (scopeCalls == null || index < 0 || index >= scopeCalls.Length)
                return 0;

            return scopeCalls[index];
        }
    }

    public readonly struct ProfilerScopeStats
    {
        public ProfilerScopeId Scope { get; }
        public double AvgMs { get; }
        public double P95Ms { get; }
        public double MaxMs { get; }
        public double LastMs { get; }
        public double AvgCallsPerFrame { get; }

        public ProfilerScopeStats(
            ProfilerScopeId scope,
            double avgMs,
            double p95Ms,
            double maxMs,
            double lastMs,
            double avgCallsPerFrame)
        {
            Scope = scope;
            AvgMs = avgMs;
            P95Ms = p95Ms;
            MaxMs = maxMs;
            LastMs = lastMs;
            AvgCallsPerFrame = avgCallsPerFrame;
        }
    }

    public readonly struct ProfilerEventEntry
    {
        public double TimestampSeconds { get; }
        public string Name { get; }
        public double DurationMs { get; }
        public string Detail { get; }
        public bool IsFrameSpike { get; }

        public ProfilerEventEntry(
            double timestampSeconds,
            string name,
            double durationMs,
            string detail,
            bool isFrameSpike)
        {
            TimestampSeconds = timestampSeconds;
            Name = name;
            DurationMs = durationMs;
            Detail = detail;
            IsFrameSpike = isFrameSpike;
        }
    }

    public readonly struct ProfilerSummarySnapshot
    {
        public int SampleCount { get; }
        public double AvgFrameMs { get; }
        public double P95FrameMs { get; }
        public double MaxFrameMs { get; }
        public double AvgFps { get; }
        public double AvgMainThreadMs { get; }
        public double AvgRenderThreadMs { get; }
        public double AvgGcAllocKb { get; }
        public int TotalGcCollections { get; }
        public long LastDrawCalls { get; }
        public long LastBatches { get; }
        public long LastTriangles { get; }
        public double AvgCanvasRedrawsPerSecond { get; }

        public ProfilerSummarySnapshot(
            int sampleCount,
            double avgFrameMs,
            double p95FrameMs,
            double maxFrameMs,
            double avgFps,
            double avgMainThreadMs,
            double avgRenderThreadMs,
            double avgGcAllocKb,
            int totalGcCollections,
            long lastDrawCalls,
            long lastBatches,
            long lastTriangles,
            double avgCanvasRedrawsPerSecond)
        {
            SampleCount = sampleCount;
            AvgFrameMs = avgFrameMs;
            P95FrameMs = p95FrameMs;
            MaxFrameMs = maxFrameMs;
            AvgFps = avgFps;
            AvgMainThreadMs = avgMainThreadMs;
            AvgRenderThreadMs = avgRenderThreadMs;
            AvgGcAllocKb = avgGcAllocKb;
            TotalGcCollections = totalGcCollections;
            LastDrawCalls = lastDrawCalls;
            LastBatches = lastBatches;
            LastTriangles = lastTriangles;
            AvgCanvasRedrawsPerSecond = avgCanvasRedrawsPerSecond;
        }
    }

    /// <summary>
    /// Low-overhead rolling frame/scope profiler and discrete event ring buffer for editor diagnostics.
    /// </summary>
    public sealed class PerformanceProfiler
    {
        public static readonly PerformanceProfiler Active = new PerformanceProfiler();
        public const double DefaultSpikeThresholdMs = 33.3;

        private const int ScopeCount = (int)ProfilerScopeId.Count;
        private const int SlowFramesInReport = 5;

        private sealed class FrameSlot
        {
            public double TimestampSeconds;
            public double FrameMs;
            public double MainThreadMs;
            public double RenderThreadMs;
            public double GcAllocKb;
            public int GcCollections;
            public long DrawCalls;
            public long Batches;
            public long Triangles;
            public int CanvasRedraws;
            public readonly double[] ScopeMs = new double[ScopeCount];
            public readonly int[] ScopeCalls = new int[ScopeCount];
        }

        public readonly struct ScopeToken : IDisposable
        {
            private readonly PerformanceProfiler profiler;
            private readonly ProfilerScopeId id;
            private readonly long startTimestamp;

            internal ScopeToken(PerformanceProfiler profiler, ProfilerScopeId id, long startTimestamp)
            {
                this.profiler = profiler;
                this.id = id;
                this.startTimestamp = startTimestamp;
            }

            public void Dispose()
            {
                if (profiler == null)
                    return;

                var elapsedTicks = Stopwatch.GetTimestamp() - startTimestamp;
                var elapsedMs = elapsedTicks * 1000.0 / Stopwatch.Frequency;
                profiler.RecordScopeSample(id, elapsedMs);
            }
        }

        private readonly FrameSlot[] frameSlots;
        private readonly int frameCapacity;
        private int frameHead;
        private int frameCount;

        private readonly ProfilerEventEntry[] eventEntries;
        private readonly int eventCapacity;
        private readonly object eventLock = new object();
        private int eventHead;
        private int eventCount;

        private readonly double[] currentScopeMs = new double[ScopeCount];
        private readonly int[] currentScopeCalls = new int[ScopeCount];

        private readonly double[] scratchSortBuffer;
        private readonly List<ProfilerScopeStats> scratchReportScopes = new List<ProfilerScopeStats>(ScopeCount);
        private readonly List<ProfilerEventEntry> scratchReportEvents;
        private readonly bool[] scratchPrintedScopes = new bool[ScopeCount];

        private readonly Stopwatch sessionStopwatch = new Stopwatch();
        private volatile bool isEnabled;
        private volatile bool isPaused;

        public bool IsEnabled { get { return isEnabled; } }
        public bool IsPaused { get { return isPaused; } }
        public int SampleCount { get { return frameCount; } }

        public int EventCount
        {
            get
            {
                lock (eventLock)
                {
                    return eventCount;
                }
            }
        }

        public double SpikeThresholdMs { get; }

        public PerformanceProfiler(
            int frameCapacity = 240,
            int eventCapacity = 50,
            double spikeThresholdMs = DefaultSpikeThresholdMs)
        {
            if (frameCapacity <= 0)
                throw new ArgumentOutOfRangeException(nameof(frameCapacity));
            if (eventCapacity <= 0)
                throw new ArgumentOutOfRangeException(nameof(eventCapacity));

            this.frameCapacity = frameCapacity;
            this.eventCapacity = eventCapacity;
            SpikeThresholdMs = spikeThresholdMs > 0.0 ? spikeThresholdMs : DefaultSpikeThresholdMs;

            frameSlots = new FrameSlot[frameCapacity];
            for (var i = 0; i < frameCapacity; i++)
                frameSlots[i] = new FrameSlot();

            eventEntries = new ProfilerEventEntry[eventCapacity];
            scratchSortBuffer = new double[frameCapacity];
            scratchReportEvents = new List<ProfilerEventEntry>(eventCapacity);
        }

        public void SetEnabled(bool enabled)
        {
            if (isEnabled == enabled)
                return;

            isEnabled = enabled;
            ClearCurrentAccumulators();
            lock (eventLock)
            {
                if (enabled)
                    sessionStopwatch.Restart();
                else
                    sessionStopwatch.Stop();
            }
        }

        public void SetPaused(bool paused)
        {
            if (isPaused == paused)
                return;

            isPaused = paused;
            if (paused)
                ClearCurrentAccumulators();
        }

        public void Clear()
        {
            frameHead = 0;
            frameCount = 0;
            ClearCurrentAccumulators();

            lock (eventLock)
            {
                eventHead = 0;
                eventCount = 0;
                if (isEnabled)
                    sessionStopwatch.Restart();
                else
                    sessionStopwatch.Reset();
            }
        }

        public ScopeToken Scope(ProfilerScopeId id)
        {
            if (!IsEnabled || IsPaused || id < 0 || id >= ProfilerScopeId.Count)
                return default;

            return new ScopeToken(this, id, Stopwatch.GetTimestamp());
        }

        public void RecordScopeSample(ProfilerScopeId id, double milliseconds)
        {
            if (!IsEnabled || IsPaused || id < 0 || id >= ProfilerScopeId.Count)
                return;

            var sanitizedMs = SanitizeNonNegative(milliseconds);
            var index = (int)id;
            currentScopeMs[index] += sanitizedMs;
            currentScopeCalls[index]++;
        }

        public void BeginFrame()
        {
            if (!IsEnabled || IsPaused)
                return;

            ClearCurrentAccumulators();
        }

        public void EndFrame(
            double frameMs,
            double mainThreadMs,
            double renderThreadMs,
            double gcAllocKb,
            int gcCollections,
            long drawCalls,
            long batches,
            long triangles,
            double timestampSeconds = -1.0)
        {
            if (!IsEnabled || IsPaused)
                return;

            var safeFrameMs = SanitizeNonNegative(frameMs);
            var slot = frameSlots[frameHead];
            slot.TimestampSeconds = timestampSeconds >= 0.0 ? timestampSeconds : sessionStopwatch.Elapsed.TotalSeconds;
            slot.FrameMs = safeFrameMs;
            slot.MainThreadMs = SanitizeNonNegative(mainThreadMs);
            slot.RenderThreadMs = SanitizeNonNegative(renderThreadMs);
            slot.GcAllocKb = SanitizeNonNegative(gcAllocKb);
            slot.GcCollections = gcCollections > 0 ? gcCollections : 0;
            slot.DrawCalls = drawCalls > 0 ? drawCalls : 0;
            slot.Batches = batches > 0 ? batches : 0;
            slot.Triangles = triangles > 0 ? triangles : 0;
            slot.CanvasRedraws = currentScopeCalls[(int)ProfilerScopeId.CanvasRedraw];

            Array.Copy(currentScopeMs, slot.ScopeMs, ScopeCount);
            Array.Copy(currentScopeCalls, slot.ScopeCalls, ScopeCount);

            frameHead = (frameHead + 1) % frameCapacity;
            if (frameCount < frameCapacity)
                frameCount++;

            ClearCurrentAccumulators();

            if (safeFrameMs > SpikeThresholdMs)
            {
                var detail = string.Format(
                    CultureInfo.InvariantCulture,
                    "Frame {0:F1} ms (threshold {1:F1} ms)",
                    safeFrameMs,
                    SpikeThresholdMs);
                AppendEventLocked("FrameSpike", safeFrameMs, detail, slot.TimestampSeconds, isFrameSpike: true);
            }
        }

        public void RecordEvent(
            string name,
            double durationMs,
            string detail = null,
            double timestampSeconds = -1.0)
        {
            if (!IsEnabled || IsPaused)
                return;

            var eventName = string.IsNullOrEmpty(name) ? "Event" : name;
            AppendEventLocked(
                eventName,
                SanitizeNonNegative(durationMs),
                detail ?? string.Empty,
                timestampSeconds,
                isFrameSpike: false);
        }

        public int CopyFrames(List<ProfilerFrameSample> destination)
        {
            if (destination == null)
                throw new ArgumentNullException(nameof(destination));

            destination.Clear();
            if (frameCount == 0)
                return 0;

            var start = GetOldestFrameIndex();
            for (var i = 0; i < frameCount; i++)
            {
                var slot = frameSlots[(start + i) % frameCapacity];
                destination.Add(new ProfilerFrameSample(
                    slot.FrameMs,
                    slot.MainThreadMs,
                    slot.RenderThreadMs,
                    slot.GcAllocKb,
                    slot.GcCollections,
                    slot.DrawCalls,
                    slot.Batches,
                    slot.Triangles,
                    slot.CanvasRedraws,
                    slot.ScopeMs,
                    slot.ScopeCalls));
            }

            return frameCount;
        }

        public ProfilerSummarySnapshot ComputeSummary()
        {
            if (frameCount == 0)
                return default;

            var start = GetOldestFrameIndex();
            var totalFrameMs = 0.0;
            var totalMainMs = 0.0;
            var totalRenderMs = 0.0;
            var totalGcKb = 0.0;
            var totalGcCollections = 0;
            var totalCanvasRedraws = 0;
            var maxFrameMs = 0.0;

            for (var i = 0; i < frameCount; i++)
            {
                var slot = frameSlots[(start + i) % frameCapacity];
                totalFrameMs += slot.FrameMs;
                totalMainMs += slot.MainThreadMs;
                totalRenderMs += slot.RenderThreadMs;
                totalGcKb += slot.GcAllocKb;
                totalGcCollections += slot.GcCollections;
                totalCanvasRedraws += slot.CanvasRedraws;
                if (slot.FrameMs > maxFrameMs)
                    maxFrameMs = slot.FrameMs;
                scratchSortBuffer[i] = slot.FrameMs;
            }

            var p95FrameMs = ComputeP95FromScratch(frameCount);
            var avgFrameMs = totalFrameMs / frameCount;
            var avgFps = avgFrameMs > 0.0 ? 1000.0 / avgFrameMs : 0.0;
            var redrawsPerSec = totalFrameMs > 0.0 ? (totalCanvasRedraws / totalFrameMs) * 1000.0 : 0.0;
            var newest = frameSlots[(frameHead - 1 + frameCapacity) % frameCapacity];

            return new ProfilerSummarySnapshot(
                sampleCount: frameCount,
                avgFrameMs: avgFrameMs,
                p95FrameMs: p95FrameMs,
                maxFrameMs: maxFrameMs,
                avgFps: avgFps,
                avgMainThreadMs: totalMainMs / frameCount,
                avgRenderThreadMs: totalRenderMs / frameCount,
                avgGcAllocKb: totalGcKb / frameCount,
                totalGcCollections: totalGcCollections,
                lastDrawCalls: newest.DrawCalls,
                lastBatches: newest.Batches,
                lastTriangles: newest.Triangles,
                avgCanvasRedrawsPerSecond: redrawsPerSec);
        }

        public int ComputeScopeStats(List<ProfilerScopeStats> destination)
        {
            if (destination == null)
                throw new ArgumentNullException(nameof(destination));

            destination.Clear();
            if (frameCount == 0)
                return 0;

            var start = GetOldestFrameIndex();
            var newestSlot = frameSlots[(frameHead - 1 + frameCapacity) % frameCapacity];

            for (var scopeIndex = 0; scopeIndex < ScopeCount; scopeIndex++)
            {
                var totalMs = 0.0;
                var totalCalls = 0;
                var maxMs = 0.0;

                for (var i = 0; i < frameCount; i++)
                {
                    var slot = frameSlots[(start + i) % frameCapacity];
                    var ms = slot.ScopeMs[scopeIndex];
                    totalMs += ms;
                    totalCalls += slot.ScopeCalls[scopeIndex];
                    if (ms > maxMs)
                        maxMs = ms;
                    scratchSortBuffer[i] = ms;
                }

                if (totalCalls == 0 && totalMs <= 0.0)
                    continue;

                var p95Ms = ComputeP95FromScratch(frameCount);
                destination.Add(new ProfilerScopeStats(
                    (ProfilerScopeId)scopeIndex,
                    avgMs: totalMs / frameCount,
                    p95Ms: p95Ms,
                    maxMs: maxMs,
                    lastMs: newestSlot.ScopeMs[scopeIndex],
                    avgCallsPerFrame: (double)totalCalls / frameCount));
            }

            destination.Sort(CompareScopeStatsDescending);
            return destination.Count;
        }

        public int CopyEvents(List<ProfilerEventEntry> destination)
        {
            if (destination == null)
                throw new ArgumentNullException(nameof(destination));

            destination.Clear();
            lock (eventLock)
            {
                if (eventCount == 0)
                    return 0;

                var start = (eventHead - eventCount + eventCapacity) % eventCapacity;
                for (var i = 0; i < eventCount; i++)
                    destination.Add(eventEntries[(start + i) % eventCapacity]);

                return eventCount;
            }
        }

        public string BuildReport(string headerInfo, string memoryInfo)
        {
            var sb = new StringBuilder(1024);
            var culture = CultureInfo.InvariantCulture;

            sb.AppendLine("=== Performance Profiler Report ===");
            if (!string.IsNullOrWhiteSpace(headerInfo))
                sb.AppendLine(headerInfo);
            if (!string.IsNullOrWhiteSpace(memoryInfo))
                sb.AppendLine(memoryInfo);

            sb.AppendLine();
            sb.AppendLine("--- Summary ---");
            var summary = ComputeSummary();
            if (summary.SampleCount == 0)
            {
                sb.AppendLine("Samples: 0 (no frame samples recorded)");
            }
            else
            {
                sb.AppendFormat(
                    culture,
                    "Samples: {0} | Avg FPS: {1:F1} | Frame Avg/P95/Max: {2:F2} / {3:F2} / {4:F2} ms\n",
                    summary.SampleCount,
                    summary.AvgFps,
                    summary.AvgFrameMs,
                    summary.P95FrameMs,
                    summary.MaxFrameMs);
                sb.AppendFormat(
                    culture,
                    "Main Thread Avg: {0:F2} ms | Render Thread Avg: {1:F2} ms\n",
                    summary.AvgMainThreadMs,
                    summary.AvgRenderThreadMs);
                sb.AppendFormat(
                    culture,
                    "GC Alloc Avg: {0:F1} KB/frame | GC Runs: {1}\n",
                    summary.AvgGcAllocKb,
                    summary.TotalGcCollections);
                sb.AppendFormat(
                    culture,
                    "Last Draw Calls: {0} | Batches: {1} | Triangles: {2} | Canvas Redraws/s: {3:F1}\n",
                    summary.LastDrawCalls,
                    summary.LastBatches,
                    summary.LastTriangles,
                    summary.AvgCanvasRedrawsPerSecond);
            }

            sb.AppendLine();
            sb.AppendLine("--- Scopes ---");
            ComputeScopeStats(scratchReportScopes);
            if (scratchReportScopes.Count == 0)
            {
                sb.AppendLine("(none)");
            }
            else
            {
                Array.Clear(scratchPrintedScopes, 0, ScopeCount);
                sb.AppendLine("Scope                               Avg (ms)   P95 (ms)   Max (ms)  Last (ms)  Calls/f");

                for (var i = 0; i < scratchReportScopes.Count; i++)
                {
                    var stat = scratchReportScopes[i];
                    var info = ProfilerScopeMetadata.GetInfo(stat.Scope);
                    if (info.Parent.HasValue)
                        continue;

                    AppendScopeTree(sb, culture, info.DisplayName, stat, 0);
                }

                for (var i = 0; i < scratchReportScopes.Count; i++)
                {
                    var stat = scratchReportScopes[i];
                    if (scratchPrintedScopes[(int)stat.Scope])
                        continue;

                    var info = ProfilerScopeMetadata.GetInfo(stat.Scope);
                    var label = info.Parent.HasValue
                        ? string.Format(culture, "{0} ({1})", info.DisplayName, ProfilerScopeMetadata.GetInfo(info.Parent.Value).DisplayName)
                        : info.DisplayName;
                    AppendScopeTree(sb, culture, label, stat, 0);
                }
            }

            AppendSlowFrames(sb, culture);

            sb.AppendLine();
            sb.AppendLine("--- Recent Spikes & Events ---");
            CopyEvents(scratchReportEvents);
            if (scratchReportEvents.Count == 0)
            {
                sb.AppendLine("(none)");
            }
            else
            {
                for (var i = 0; i < scratchReportEvents.Count; i++)
                {
                    var evt = scratchReportEvents[i];
                    var tag = evt.IsFrameSpike ? "SPIKE" : "EVENT";
                    if (string.IsNullOrEmpty(evt.Detail))
                    {
                        sb.AppendFormat(
                            culture,
                            "[{0:F2}s] [{1}] {2}: {3:F2} ms\n",
                            evt.TimestampSeconds,
                            tag,
                            evt.Name,
                            evt.DurationMs);
                    }
                    else
                    {
                        sb.AppendFormat(
                            culture,
                            "[{0:F2}s] [{1}] {2}: {3:F2} ms ({4})\n",
                            evt.TimestampSeconds,
                            tag,
                            evt.Name,
                            evt.DurationMs,
                            evt.Detail);
                    }
                }
            }

            return sb.ToString();
        }

        private void AppendScopeTree(StringBuilder sb, CultureInfo culture, string label, ProfilerScopeStats stat, int depth)
        {
            AppendScopeLine(sb, culture, new string(' ', depth * 2) + label, stat);
            scratchPrintedScopes[(int)stat.Scope] = true;
            foreach (var child in scratchReportScopes)
            {
                var info = ProfilerScopeMetadata.GetInfo(child.Scope);
                if (info.Parent == stat.Scope)
                    AppendScopeTree(sb, culture, info.DisplayName, child, depth + 1);
            }
        }

        private void AppendSlowFrames(StringBuilder sb, CultureInfo culture)
        {
            var slow = new List<FrameSlot>();
            var oldest = GetOldestFrameIndex();
            for (var i = 0; i < frameCount; i++)
            {
                var frame = frameSlots[(oldest + i) % frameCapacity];
                if (frame.FrameMs > SpikeThresholdMs)
                    slow.Add(frame);
            }
            if (slow.Count == 0)
                return;

            slow.Sort((left, right) => right.FrameMs.CompareTo(left.FrameMs));
            sb.AppendLine();
            sb.AppendLine("--- Slowest Frames in Sample Window ---");
            sb.AppendLine("Scope times are inclusive wall time. GC runs count collections observed in the frame interval.");
            for (var i = 0; i < Math.Min(slow.Count, SlowFramesInReport); i++)
            {
                var frame = slow[i];
                sb.AppendFormat(culture, "[{0:F2}s] {1:F2} ms | GC runs: {2}", frame.TimestampSeconds, frame.FrameMs, frame.GcCollections);
                var minimumMs = Math.Max(1.0, frame.FrameMs / 10.0);
                for (var scope = 0; scope < ScopeCount; scope++)
                {
                    if (frame.ScopeMs[scope] >= minimumMs)
                        sb.AppendFormat(culture, " | {0} {1:F2} ms", ProfilerScopeMetadata.GetInfo((ProfilerScopeId)scope).DisplayName, frame.ScopeMs[scope]);
                }
                sb.AppendLine();
            }
        }

        private void ClearCurrentAccumulators()
        {
            Array.Clear(currentScopeMs, 0, ScopeCount);
            Array.Clear(currentScopeCalls, 0, ScopeCount);
        }

        private int GetOldestFrameIndex()
        {
            return (frameHead - frameCount + frameCapacity) % frameCapacity;
        }

        private double ComputeP95FromScratch(int count)
        {
            Array.Sort(scratchSortBuffer, 0, count);
            var index = (int)Math.Ceiling(0.95 * count) - 1;
            if (index < 0)
                index = 0;
            else if (index >= count)
                index = count - 1;
            return scratchSortBuffer[index];
        }

        private void AppendEventLocked(
            string name,
            double durationMs,
            string detail,
            double timestampSeconds,
            bool isFrameSpike)
        {
            lock (eventLock)
            {
                var ts = timestampSeconds >= 0.0
                    ? timestampSeconds
                    : sessionStopwatch.Elapsed.TotalSeconds;

                eventEntries[eventHead] = new ProfilerEventEntry(
                    ts,
                    name,
                    durationMs,
                    detail,
                    isFrameSpike);

                eventHead = (eventHead + 1) % eventCapacity;
                if (eventCount < eventCapacity)
                    eventCount++;
            }
        }

        private static double SanitizeNonNegative(double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value) || value < 0.0)
                return 0.0;

            return value;
        }

        private static int CompareScopeStatsDescending(ProfilerScopeStats left, ProfilerScopeStats right)
        {
            var cmp = right.AvgMs.CompareTo(left.AvgMs);
            if (cmp != 0)
                return cmp;

            return ((int)left.Scope).CompareTo((int)right.Scope);
        }

        private static void AppendScopeLine(
            StringBuilder sb,
            CultureInfo culture,
            string label,
            ProfilerScopeStats stat)
        {
            sb.AppendFormat(
                culture,
                "{0,-34} {1,9:F2} {2,10:F2} {3,10:F2} {4,10:F2} {5,8:F2}\n",
                label,
                stat.AvgMs,
                stat.P95Ms,
                stat.MaxMs,
                stat.LastMs,
                stat.AvgCallsPerFrame);
        }
    }
}
