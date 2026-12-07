using System;
using System.Globalization;
using System.IO;
using System.Text;
using OmsiMapEditor.Core;
using OmsiMapEditor.Core.Localization;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Profiling;
using UnityEngine.UIElements;

namespace OmsiMapEditor.UI
{
    /// <summary>
    /// Early-execution MonoBehaviour driver that marks frame boundaries for the live performance profiler.
    /// </summary>
    [DefaultExecutionOrder(-10000)]
    internal sealed class ProfilerFrameDriver : MonoBehaviour
    {
        internal EditorShellBootstrap Owner;

        private void Update()
        {
            Owner?.OnProfilerFrameStart();
        }
    }

    /// <summary>
    /// Shell integration for the live performance profiler window, frame sampling, and report export.
    /// </summary>
    public sealed partial class EditorShellBootstrap
    {
        private const float ProfilerUiRefreshIntervalSeconds = 0.25f;

        private ProfilerWindow profilerWindow;
        private ProfilerFrameDriver profilerDriver;
        private bool profilerOpen;
        private bool profilerHasActiveFrame;
        private float profilerNextUiUpdateAt;
        private int profilerLastGcCount;

        private ProfilerRecorder profMainThread;
        private ProfilerRecorder profRenderThread;
        private ProfilerRecorder profGcAlloc;
        private ProfilerRecorder profDrawCalls;
        private ProfilerRecorder profBatches;
        private ProfilerRecorder profTriangles;

        private void InitializeProfiler(VisualElement root, VisualElement toolsMenu)
        {
            var profilerMenuItem = root.Q<Button>("profiler-menu-item");
            if (profilerMenuItem != null)
            {
                profilerMenuItem.clicked += () =>
                {
                    HidePopup(toolsMenu);
                    OpenProfiler();
                };
            }

            profilerWindow = new ProfilerWindow(
                CloseProfiler,
                ToggleProfilerPause,
                ClearProfiler,
                CopyProfilerReport,
                SaveProfilerReport);
            profilerWindow.BottomInset = BottomBarLayout.DistanceAbove(bottomBarHeight, BottomBarLayout.ToolGap);
            profilerWindow.style.display = DisplayStyle.None;

            var host = objectsPanelHost != null ? (objectsPanelHost.parent ?? objectsPanelHost) : workspaceElement;
            host?.Add(profilerWindow);
            RegisterOverlay(profilerWindow, false, CloseProfiler);

            profilerDriver = gameObject.AddComponent<ProfilerFrameDriver>();
            profilerDriver.Owner = this;
            profilerDriver.enabled = false;
        }

        private void ToggleProfiler()
        {
            if (profilerOpen)
                CloseProfiler();
            else
                OpenProfiler();
        }

        private void OpenProfiler()
        {
            if (profilerWindow == null)
                return;

            var wasClosed = !profilerOpen;
            var wasPaused = PerformanceProfiler.Active.IsPaused;
            if (wasClosed)
            {
                StartProfilerRecorders();
                profilerOpen = true;
            }

            if (wasClosed || wasPaused)
            {
                profilerHasActiveFrame = false;
                profilerLastGcCount = GC.CollectionCount(0);
                profilerNextUiUpdateAt = Time.unscaledTime + ProfilerUiRefreshIntervalSeconds;
            }

            PerformanceProfiler.Active.SetPaused(false);
            PerformanceProfiler.Active.SetEnabled(true);
            if (profilerDriver != null)
                profilerDriver.enabled = true;

            profilerWindow.style.display = DisplayStyle.Flex;
            profilerWindow.BringToFront();
            profilerWindow.SetPausedVisual(false);
            UpdateProfilerWindow();
        }

        private void CloseProfiler()
        {
            profilerOpen = false;
            profilerHasActiveFrame = false;
            if (profilerDriver != null)
                profilerDriver.enabled = false;

            PerformanceProfiler.Active.SetEnabled(false);
            DisposeProfilerRecorders();

            if (profilerWindow != null)
                profilerWindow.style.display = DisplayStyle.None;
        }

        private void ReleaseProfiler()
        {
            CloseProfiler();
        }

        internal void OnProfilerFrameStart()
        {
            if (!profilerOpen || PerformanceProfiler.Active.IsPaused)
            {
                profilerHasActiveFrame = false;
                return;
            }

            var committedFrame = false;
            if (profilerHasActiveFrame)
            {
                var frameMs = Time.unscaledDeltaTime * 1000.0;
                var mainThreadMs = profMainThread.Valid && profMainThread.LastValue > 0 ? profMainThread.LastValue / 1e6 : 0.0;
                var renderThreadMs = profRenderThread.Valid && profRenderThread.LastValue > 0 ? profRenderThread.LastValue / 1e6 : 0.0;
                var gcAllocKb = profGcAlloc.Valid && profGcAlloc.LastValue > 0 ? profGcAlloc.LastValue / 1024.0 : 0.0;
                var drawCalls = profDrawCalls.Valid && profDrawCalls.LastValue > 0 ? profDrawCalls.LastValue : 0L;
                var batches = profBatches.Valid && profBatches.LastValue > 0 ? profBatches.LastValue : 0L;
                var triangles = profTriangles.Valid && profTriangles.LastValue > 0 ? profTriangles.LastValue : 0L;

                var currentGcCount = GC.CollectionCount(0);
                var gcDelta = Math.Max(0, currentGcCount - profilerLastGcCount);
                profilerLastGcCount = currentGcCount;

                PerformanceProfiler.Active.EndFrame(
                    frameMs,
                    mainThreadMs,
                    renderThreadMs,
                    gcAllocKb,
                    gcDelta,
                    drawCalls,
                    batches,
                    triangles);
                committedFrame = true;
            }

            PerformanceProfiler.Active.BeginFrame();
            profilerHasActiveFrame = true;

            if ((committedFrame && PerformanceProfiler.Active.SampleCount == 1) || Time.unscaledTime >= profilerNextUiUpdateAt)
            {
                profilerNextUiUpdateAt = Time.unscaledTime + ProfilerUiRefreshIntervalSeconds;
                UpdateProfilerWindow();
            }
        }

        private void ToggleProfilerPause()
        {
            var paused = !PerformanceProfiler.Active.IsPaused;
            PerformanceProfiler.Active.SetPaused(paused);
            if (!paused)
            {
                profilerHasActiveFrame = false;
                profilerLastGcCount = GC.CollectionCount(0);
                profilerNextUiUpdateAt = Time.unscaledTime + ProfilerUiRefreshIntervalSeconds;
            }

            profilerWindow?.SetPausedVisual(paused);
            UpdateProfilerWindow();
        }

        private void ClearProfiler()
        {
            PerformanceProfiler.Active.Clear();
            profilerHasActiveFrame = false;
            profilerLastGcCount = GC.CollectionCount(0);
            profilerNextUiUpdateAt = Time.unscaledTime + ProfilerUiRefreshIntervalSeconds;
            UpdateProfilerWindow();
        }

        private void CopyProfilerReport()
        {
            GUIUtility.systemCopyBuffer = BuildProfilerReportText();
            SetStatusT("profiler.status.copied");
        }

        private void SaveProfilerReport()
        {
            var path = WindowsFileDialog.SaveFile(
                Loc.T("profiler.save.title"),
                WindowsFileDialog.TextFilter,
                "txt",
                "mapworks-profile.txt");
            if (string.IsNullOrEmpty(path))
                return;

            var text = BuildProfilerReportText();
            try
            {
                File.WriteAllText(path, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                SetStatusT("profiler.status.saved", ("path", path));
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
            {
                Debug.LogWarning("Profiler report could not be saved: " + exception.Message);
                SetStatusT("profiler.status.save_failed", ("reason", exception.Message));
            }
        }

        private void UpdateProfilerWindow()
        {
            if (profilerWindow == null)
                return;

            var monoUsed = FormatProfilerMegabytes(Profiler.GetMonoUsedSizeLong());
            var unityUsed = FormatProfilerMegabytes(Profiler.GetTotalAllocatedMemoryLong());
            profilerWindow.UpdateView(PerformanceProfiler.Active, monoUsed, unityUsed);
        }

        private string BuildProfilerReportText()
        {
            var header = new StringBuilder(256);
            header.Append("OMSI MapWorks ").Append(Application.version)
                .Append(Debug.isDebugBuild ? " (development build)" : " (release build)")
                .Append(", ").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture))
                .AppendLine();
            header.Append("CPU ").Append(SystemInfo.processorType)
                .Append(" (").Append(SystemInfo.processorCount).Append(" threads), ")
                .Append(SystemInfo.systemMemorySize).Append(" MB RAM, GPU ")
                .Append(SystemInfo.graphicsDeviceName).Append(" (")
                .Append(SystemInfo.graphicsMemorySize).Append(" MB, ")
                .Append(SystemInfo.graphicsDeviceType).Append(')')
                .AppendLine();
            header.Append("Screen ").Append(Screen.width).Append(" x ").Append(Screen.height);

            if (currentSummary != null)
            {
                var mapName = !string.IsNullOrWhiteSpace(currentProjectName) ? currentProjectName
                    : string.IsNullOrEmpty(currentSummary.FriendlyName) ? currentSummary.Name
                    : currentSummary.FriendlyName;
                var viewMode = mapCanvas != null && mapCanvas.ThreeDimensional ? "3D" : "2D";
                header.Append(", map ").Append(mapName)
                    .Append(" (").Append(currentSummary.Tiles.Count).Append(" tiles, ")
                    .Append(currentSummary.ObjectCount).Append(" objects, ")
                    .Append(currentSummary.SplineCount).Append(" splines, ")
                    .Append(CanEdit ? "project" : "read-only").Append(", ")
                    .Append(viewMode).Append(')');
            }
            else
            {
                header.Append(", no map loaded");
            }

            if (currentSummary != null && objectRenderer != null)
                header.AppendLine().Append(objectRenderer.DescribeObjectLoading());

            return PerformanceProfiler.Active.BuildReport(header.ToString(), BenchmarkMemory());
        }

        private void StartProfilerRecorders()
        {
            DisposeProfilerRecorders();
            profMainThread = ProfilerRecorder.StartNew(ProfilerCategory.Internal, "Main Thread", 1);
            profRenderThread = ProfilerRecorder.StartNew(ProfilerCategory.Internal, "Render Thread", 1);
            profGcAlloc = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Allocated In Frame", 1);
            profDrawCalls = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Draw Calls Count", 1);
            profBatches = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Batches Count", 1);
            profTriangles = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Triangles Count", 1);
        }

        private void DisposeProfilerRecorders()
        {
            DisposeRecorder(ref profMainThread);
            DisposeRecorder(ref profRenderThread);
            DisposeRecorder(ref profGcAlloc);
            DisposeRecorder(ref profDrawCalls);
            DisposeRecorder(ref profBatches);
            DisposeRecorder(ref profTriangles);
        }

        private static void DisposeRecorder(ref ProfilerRecorder recorder)
        {
            if (recorder.Valid)
                recorder.Dispose();
            recorder = default;
        }

        private static string FormatProfilerMegabytes(long bytes)
        {
            return bytes > 0
                ? (bytes / 1048576.0).ToString("0", CultureInfo.InvariantCulture) + " MB"
                : "n/a";
        }
    }
}
