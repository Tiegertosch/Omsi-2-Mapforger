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
            var profiler = new PerformanceProfiler(frameCapacity: 16, eventCapacity: 8);
            Assert.IsFalse(profiler.IsEnabled);

            profiler.BeginFrame();
            using (profiler.Scope(ProfilerScopeId.GroundUpdate))
            {
                profiler.RecordScopeSample(ProfilerScopeId.GroundContours, 4.5);
            }
            profiler.RecordScopeSample(ProfilerScopeId.CanvasRedraw, 2.0);
            profiler.EndFrame(50.0, 40.0, 10.0, 12.0, 1, 120, 60, 5000, timestampSeconds: 1.0);
            profiler.RecordEvent("TileLoad", 25.0, "tile_0_0", timestampSeconds: 1.2);

            Assert.AreEqual(0, profiler.SampleCount);
            Assert.AreEqual(0, profiler.EventCount);

            var frames = new List<ProfilerFrameSample>();
            var events = new List<ProfilerEventEntry>();
            var scopes = new List<ProfilerScopeStats>();

            Assert.AreEqual(0, profiler.CopyFrames(frames));
            Assert.AreEqual(0, frames.Count);
            Assert.AreEqual(0, profiler.CopyEvents(events));
            Assert.AreEqual(0, events.Count);
            Assert.AreEqual(0, profiler.ComputeScopeStats(scopes));
            Assert.AreEqual(0, scopes.Count);
        }

        [Test]
        public void RingBufferRollsOverAndComputesSummaryAndPercentiles()
        {
            var profiler = new PerformanceProfiler(frameCapacity: 5, eventCapacity: 10, spikeThresholdMs: 100.0);
            profiler.SetEnabled(true);

            for (var i = 1; i <= 7; i++)
            {
                profiler.BeginFrame();
                profiler.RecordScopeSample(ProfilerScopeId.GroundUpdate, i * 2.0);
                profiler.RecordScopeSample(ProfilerScopeId.CanvasRedraw, i * 1.0);
                if (i == 7)
                    profiler.RecordScopeSample(ProfilerScopeId.CanvasRedraw, 3.0);

                profiler.EndFrame(
                    frameMs: i * 10.0,
                    mainThreadMs: i * 8.0,
                    renderThreadMs: i * 2.0,
                    gcAllocKb: i * 0.5,
                    gcCollections: i % 2,
                    drawCalls: i * 100L,
                    batches: i * 50L,
                    triangles: i * 1000L,
                    timestampSeconds: i);
            }

            Assert.AreEqual(5, profiler.SampleCount);

            var frames = new List<ProfilerFrameSample>();
            Assert.AreEqual(5, profiler.CopyFrames(frames));
            Assert.AreEqual(30.0, frames[0].FrameMs, 1e-6);
            Assert.AreEqual(70.0, frames[4].FrameMs, 1e-6);
            Assert.AreEqual(10.0, frames[4].ScopeMs(ProfilerScopeId.CanvasRedraw), 1e-6);
            Assert.AreEqual(2, frames[4].ScopeCalls(ProfilerScopeId.CanvasRedraw));
            Assert.AreEqual(2, frames[4].CanvasRedraws);

            var summary = profiler.ComputeSummary();
            Assert.AreEqual(5, summary.SampleCount);
            Assert.AreEqual(50.0, summary.AvgFrameMs, 1e-6);
            Assert.AreEqual(70.0, summary.MaxFrameMs, 1e-6);
            Assert.AreEqual(70.0, summary.P95FrameMs, 1e-6);
            Assert.AreEqual(20.0, summary.AvgFps, 1e-6);
            Assert.AreEqual(40.0, summary.AvgMainThreadMs, 1e-6);
            Assert.AreEqual(10.0, summary.AvgRenderThreadMs, 1e-6);
            Assert.AreEqual(2.5, summary.AvgGcAllocKb, 1e-6);
            Assert.AreEqual(3, summary.TotalGcCollections);
            Assert.AreEqual(700L, summary.LastDrawCalls);
            Assert.AreEqual(350L, summary.LastBatches);
            Assert.AreEqual(7000L, summary.LastTriangles);
            Assert.AreEqual(24.0, summary.AvgCanvasRedrawsPerSecond, 1e-6);

            var scopes = new List<ProfilerScopeStats>();
            Assert.AreEqual(2, profiler.ComputeScopeStats(scopes));
            Assert.AreEqual(ProfilerScopeId.GroundUpdate, scopes[0].Scope);
            Assert.AreEqual(10.0, scopes[0].AvgMs, 1e-6);
            Assert.AreEqual(14.0, scopes[0].P95Ms, 1e-6);
            Assert.AreEqual(14.0, scopes[0].MaxMs, 1e-6);
            Assert.AreEqual(14.0, scopes[0].LastMs, 1e-6);
            Assert.AreEqual(1.0, scopes[0].AvgCallsPerFrame, 1e-6);

            Assert.AreEqual(ProfilerScopeId.CanvasRedraw, scopes[1].Scope);
            Assert.AreEqual(5.6, scopes[1].AvgMs, 1e-6);
            Assert.AreEqual(10.0, scopes[1].P95Ms, 1e-6);
            Assert.AreEqual(10.0, scopes[1].MaxMs, 1e-6);
            Assert.AreEqual(10.0, scopes[1].LastMs, 1e-6);
            Assert.AreEqual(1.2, scopes[1].AvgCallsPerFrame, 1e-6);

            // Verify P95 separates from Max on a 20-sample window
            var p95Profiler = new PerformanceProfiler(frameCapacity: 20, eventCapacity: 4, spikeThresholdMs: 100.0);
            p95Profiler.SetEnabled(true);
            for (var i = 1; i <= 20; i++)
            {
                p95Profiler.BeginFrame();
                p95Profiler.RecordScopeSample(ProfilerScopeId.ObjectsUpdate, i);
                p95Profiler.EndFrame(i, i * 0.8, i * 0.2, 0.0, 0, 10, 5, 100, timestampSeconds: i);
            }

            var p95Summary = p95Profiler.ComputeSummary();
            Assert.AreEqual(19.0, p95Summary.P95FrameMs, 1e-6);
            Assert.AreEqual(20.0, p95Summary.MaxFrameMs, 1e-6);

            var p95Scopes = new List<ProfilerScopeStats>();
            p95Profiler.ComputeScopeStats(p95Scopes);
            Assert.AreEqual(19.0, p95Scopes[0].P95Ms, 1e-6);
            Assert.AreEqual(20.0, p95Scopes[0].MaxMs, 1e-6);
        }

        [Test]
        public void PausePreventsNewSamplesAndClearResetsState()
        {
            var profiler = new PerformanceProfiler(frameCapacity: 8, eventCapacity: 8, spikeThresholdMs: 30.0);
            profiler.SetEnabled(true);

            profiler.BeginFrame();
            profiler.RecordScopeSample(ProfilerScopeId.ShellLateUpdate, 3.0);
            profiler.EndFrame(16.0, 10.0, 6.0, 1.0, 0, 10, 5, 100, timestampSeconds: 1.0);
            profiler.RecordEvent("SavedMap", 12.0, "ok", timestampSeconds: 1.5);

            profiler.SetPaused(true);
            Assert.IsTrue(profiler.IsPaused);

            profiler.BeginFrame();
            using (profiler.Scope(ProfilerScopeId.GroundUpdate))
            {
                profiler.RecordScopeSample(ProfilerScopeId.GroundUpdate, 5.0);
            }
            profiler.EndFrame(45.0, 35.0, 10.0, 5.0, 1, 99, 44, 999, timestampSeconds: 2.0);
            profiler.RecordEvent("IgnoredEvent", 15.0, "paused", timestampSeconds: 2.5);

            Assert.AreEqual(1, profiler.SampleCount);
            Assert.AreEqual(1, profiler.EventCount);

            profiler.SetPaused(false);
            Assert.IsFalse(profiler.IsPaused);

            profiler.BeginFrame();
            profiler.EndFrame(20.0, 15.0, 5.0, 0.0, 0, 20, 10, 200, timestampSeconds: 3.0);
            Assert.AreEqual(2, profiler.SampleCount);

            profiler.Clear();
            Assert.AreEqual(0, profiler.SampleCount);
            Assert.AreEqual(0, profiler.EventCount);
            Assert.AreEqual(0, profiler.ComputeSummary().SampleCount);

            var frames = new List<ProfilerFrameSample>();
            var events = new List<ProfilerEventEntry>();
            var scopes = new List<ProfilerScopeStats>();
            Assert.AreEqual(0, profiler.CopyFrames(frames));
            Assert.AreEqual(0, profiler.CopyEvents(events));
            Assert.AreEqual(0, profiler.ComputeScopeStats(scopes));
        }

        [Test]
        public void SpikeFramesAndDiscreteEventsRespectEventCapNewestLast()
        {
            var profiler = new PerformanceProfiler(frameCapacity: 10, eventCapacity: 3, spikeThresholdMs: 33.3);
            profiler.SetEnabled(true);

            profiler.BeginFrame();
            profiler.EndFrame(16.0, 12.0, 4.0, 0.0, 0, 10, 5, 100, timestampSeconds: 1.0);
            Assert.AreEqual(0, profiler.EventCount);

            profiler.BeginFrame();
            profiler.EndFrame(40.0, 32.0, 8.0, 1.0, 0, 20, 10, 200, timestampSeconds: 2.0);

            profiler.RecordEvent("LoadTile", 12.5, "x=1,y=2", timestampSeconds: 3.0);

            profiler.BeginFrame();
            profiler.EndFrame(55.0, 44.0, 11.0, 2.0, 1, 30, 15, 300, timestampSeconds: 4.0);

            profiler.RecordEvent("RebuildMesh", 22.0, "chunk 4", timestampSeconds: 5.0);

            Assert.AreEqual(3, profiler.EventCount);

            var events = new List<ProfilerEventEntry>();
            Assert.AreEqual(3, profiler.CopyEvents(events));

            Assert.AreEqual("LoadTile", events[0].Name);
            Assert.IsFalse(events[0].IsFrameSpike);
            Assert.AreEqual(12.5, events[0].DurationMs, 1e-6);
            Assert.AreEqual("x=1,y=2", events[0].Detail);
            Assert.AreEqual(3.0, events[0].TimestampSeconds, 1e-6);

            Assert.AreEqual("FrameSpike", events[1].Name);
            Assert.IsTrue(events[1].IsFrameSpike);
            Assert.AreEqual(55.0, events[1].DurationMs, 1e-6);
            Assert.AreEqual(4.0, events[1].TimestampSeconds, 1e-6);

            Assert.AreEqual("RebuildMesh", events[2].Name);
            Assert.IsFalse(events[2].IsFrameSpike);
            Assert.AreEqual(22.0, events[2].DurationMs, 1e-6);
            Assert.AreEqual("chunk 4", events[2].Detail);
            Assert.AreEqual(5.0, events[2].TimestampSeconds, 1e-6);
        }

        [Test]
        public void BuildReportFormatsHeaderSummaryScopesAndEvents()
        {
            var profiler = new PerformanceProfiler(frameCapacity: 10, eventCapacity: 10, spikeThresholdMs: 33.3);
            profiler.SetEnabled(true);

            profiler.BeginFrame();
            profiler.RecordScopeSample(ProfilerScopeId.GroundUpdate, 8.5);
            profiler.RecordScopeSample(ProfilerScopeId.GroundContours, 3.2);
            profiler.RecordScopeSample(ProfilerScopeId.CanvasRedraw, 4.0);
            profiler.RecordScopeSample(ProfilerScopeId.CanvasTiles2D, 2.1);
            profiler.EndFrame(42.0, 34.0, 8.0, 16.5, 1, 250, 90, 12345, timestampSeconds: 1.5);

            profiler.RecordEvent("TextureUpload", 14.25, "atlas_0", timestampSeconds: 2.0);

            var report = profiler.BuildReport("Map: Grundorf | Unity 6000", "Managed Heap: 128 MB");

            StringAssert.Contains("Map: Grundorf | Unity 6000", report);
            StringAssert.Contains("Managed Heap: 128 MB", report);
            StringAssert.Contains("FPS", report);
            StringAssert.Contains("P95", report);
            StringAssert.Contains("250", report);
            StringAssert.Contains("12345", report);
            StringAssert.Contains(ProfilerScopeMetadata.GetInfo(ProfilerScopeId.GroundUpdate).DisplayName, report);
            StringAssert.Contains(ProfilerScopeMetadata.GetInfo(ProfilerScopeId.GroundContours).DisplayName, report);
            StringAssert.Contains(ProfilerScopeMetadata.GetInfo(ProfilerScopeId.CanvasTiles2D).DisplayName, report);
            StringAssert.Contains("FrameSpike", report);
            StringAssert.Contains("TextureUpload", report);
            StringAssert.Contains("atlas_0", report);
        }

        [Test]
        public void ReportCorrelatesSlowFramesWithTheirOwnGcAndScopes()
        {
            var profiler = new PerformanceProfiler(frameCapacity: 3, eventCapacity: 1);
            profiler.SetEnabled(true);
            profiler.RecordScopeSample(ProfilerScopeId.ObjectsUpdate, 50.0);
            profiler.EndFrame(55.0, 0, 0, 0, 2, 0, 0, 0, timestampSeconds: 1.0);
            profiler.RecordScopeSample(ProfilerScopeId.ShellLateUpdate, 35.0);
            profiler.EndFrame(40.0, 0, 0, 0, 0, 0, 0, 0, timestampSeconds: 2.0);
            profiler.EndFrame(15.0, 0, 0, 0, 1, 0, 0, 0, timestampSeconds: 3.0);

            var report = profiler.BuildReport(null, null);
            StringAssert.Contains("[1.00s] 55.00 ms | GC runs: 2 | Objects Update 50.00 ms", report);
            StringAssert.Contains("[2.00s] 40.00 ms | GC runs: 0 | Shell Late Update 35.00 ms", report);
            StringAssert.DoesNotContain("[3.00s] 15.00 ms", report);
        }

        [Test]
        public void EdgeCasesEndFrameWithoutBeginFrameAndEmptyProfiler()
        {
            var emptyProfiler = new PerformanceProfiler();
            var emptySummary = emptyProfiler.ComputeSummary();
            Assert.AreEqual(0, emptySummary.SampleCount);
            Assert.AreEqual(0.0, emptySummary.AvgFrameMs, 1e-6);
            Assert.AreEqual(0.0, emptySummary.AvgFps, 1e-6);
            Assert.AreEqual(0.0, emptySummary.AvgCanvasRedrawsPerSecond, 1e-6);

            var emptyReport = emptyProfiler.BuildReport("HeaderInfo", "MemoryInfo");
            StringAssert.Contains("HeaderInfo", emptyReport);
            StringAssert.Contains("MemoryInfo", emptyReport);
            StringAssert.Contains("0", emptyReport);

            var profiler = new PerformanceProfiler(frameCapacity: 4, eventCapacity: 4);
            profiler.SetEnabled(true);

            // EndFrame without prior BeginFrame
            profiler.EndFrame(10.0, 8.0, 2.0, 0.0, 0, 10, 5, 100, timestampSeconds: 0.5);
            Assert.AreEqual(1, profiler.SampleCount);

            // Scope timing and automatic reset after EndFrame even without BeginFrame
            using (profiler.Scope(ProfilerScopeId.ObjectsUpdate))
            {
                Thread.Sleep(1);
            }
            profiler.EndFrame(12.0, 9.0, 3.0, 0.0, 0, 12, 6, 120, timestampSeconds: 0.6);

            // Third frame with no scopes should have 0 ms for ObjectsUpdate
            profiler.EndFrame(10.0, 8.0, 2.0, 0.0, 0, 10, 5, 100, timestampSeconds: 0.7);

            var frames = new List<ProfilerFrameSample>();
            Assert.AreEqual(3, profiler.CopyFrames(frames));
            Assert.AreEqual(0, frames[0].CanvasRedraws);
            Assert.GreaterOrEqual(frames[1].ScopeMs(ProfilerScopeId.ObjectsUpdate), 0.0);
            Assert.AreEqual(1, frames[1].ScopeCalls(ProfilerScopeId.ObjectsUpdate));
            Assert.AreEqual(0.0, frames[2].ScopeMs(ProfilerScopeId.ObjectsUpdate), 1e-6);
            Assert.AreEqual(0, frames[2].ScopeCalls(ProfilerScopeId.ObjectsUpdate));

            // Metadata exists for every scope id
            for (var i = 0; i < (int)ProfilerScopeId.Count; i++)
            {
                var info = ProfilerScopeMetadata.GetInfo((ProfilerScopeId)i);
                Assert.AreEqual((ProfilerScopeId)i, info.Id);
                Assert.IsFalse(string.IsNullOrEmpty(info.DisplayName));
            }
        }

        [TestCase(ProfilerScopeId.CanvasOutlines, "Canvas Outlines", ProfilerScopeId.CanvasRedraw)]
        [TestCase(ProfilerScopeId.CanvasObjects, "Canvas Objects", ProfilerScopeId.CanvasRedraw)]
        [TestCase(ProfilerScopeId.CanvasTileAdders, "Canvas Tile Adders", ProfilerScopeId.CanvasRedraw)]
        [TestCase(ProfilerScopeId.CanvasObjectsByTile, "Canvas Objects By Tile", null)]
        [TestCase(ProfilerScopeId.CanvasSplineRibbons, "Canvas Spline Ribbons", null)]
        [TestCase(ProfilerScopeId.TerrainRefresh, "Terrain Refresh", null)]
        [TestCase(ProfilerScopeId.PreviewCacheRead, "Preview Cache Read", ProfilerScopeId.ObjectsPreviewUpdate)]
        public void OffloadedWorkScopesRecordCallsAndAppearInReports(
            ProfilerScopeId scope, string displayName, ProfilerScopeId? parent)
        {
            var info = ProfilerScopeMetadata.GetInfo(scope);
            Assert.AreEqual(scope, info.Id);
            Assert.AreEqual(displayName, info.DisplayName);
            Assert.AreEqual(parent, info.Parent);

            var profiler = new PerformanceProfiler(frameCapacity: 2, eventCapacity: 1);
            profiler.SetEnabled(true);
            using (profiler.Scope(scope))
            {
            }
            profiler.EndFrame(16.0, 0, 0, 0, 0, 0, 0, 0);

            var frames = new List<ProfilerFrameSample>();
            profiler.CopyFrames(frames);
            Assert.AreEqual(1, frames[0].ScopeCalls(scope));
            Assert.GreaterOrEqual(frames[0].ScopeMs(scope), 0.0);
            StringAssert.Contains(displayName, profiler.BuildReport(null, null));
        }

        [Test]
        public void OffloadedWorkScopesAppendWithoutRenumberingExistingScopes()
        {
            var appended = new[]
            {
                ProfilerScopeId.CanvasOutlines,
                ProfilerScopeId.CanvasObjects,
                ProfilerScopeId.CanvasTileAdders,
                ProfilerScopeId.CanvasObjectsByTile,
                ProfilerScopeId.CanvasSplineRibbons,
                ProfilerScopeId.TerrainRefresh,
                ProfilerScopeId.PreviewCacheRead
            };
            Assert.AreEqual(43, (int)ProfilerScopeId.ObjectsTexturePrepared);
            for (var index = 0; index < appended.Length; index++)
                Assert.AreEqual(44 + index, (int)appended[index]);
            Assert.AreEqual(51, (int)ProfilerScopeId.Count);
        }

        [Test]
        public void ConcurrentEventsInvalidScopesAndOrphanChildrenAreHandledSafely()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new PerformanceProfiler(frameCapacity: 0));
            Assert.Throws<ArgumentOutOfRangeException>(() => new PerformanceProfiler(eventCapacity: 0));

            var profiler = new PerformanceProfiler(frameCapacity: 8, eventCapacity: 10);
            Assert.Throws<ArgumentNullException>(() => profiler.CopyFrames(null));
            Assert.Throws<ArgumentNullException>(() => profiler.CopyEvents(null));
            Assert.Throws<ArgumentNullException>(() => profiler.ComputeScopeStats(null));

            profiler.SetEnabled(true);
            profiler.BeginFrame();
            using (profiler.Scope(ProfilerScopeId.Count))
            {
            }
            profiler.RecordScopeSample((ProfilerScopeId)(-1), 5.0);
            profiler.RecordScopeSample(ProfilerScopeId.GroundContours, 3.5);
            profiler.EndFrame(16.0, 12.0, 4.0, 0.0, 0, 10, 5, 100);

            var worker = new Thread(() =>
            {
                for (var i = 0; i < 25; i++)
                    profiler.RecordEvent("BgTask", 1.0 + i, "worker");
            });
            worker.Start();
            for (var i = 0; i < 25; i++)
                profiler.RecordEvent("MainTask", 2.0 + i, null);
            worker.Join();

            Assert.AreEqual(10, profiler.EventCount);
            var events = new List<ProfilerEventEntry>();
            Assert.AreEqual(10, profiler.CopyEvents(events));
            for (var i = 0; i < events.Count; i++)
                Assert.GreaterOrEqual(events[i].TimestampSeconds, 0.0);

            var report = profiler.BuildReport(null, null);
            StringAssert.Contains(ProfilerScopeMetadata.GetInfo(ProfilerScopeId.GroundContours).DisplayName, report);
        }
    }
}
