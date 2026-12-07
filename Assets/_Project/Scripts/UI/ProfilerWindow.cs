using System;
using System.Collections.Generic;
using System.Globalization;
using OmsiMapEditor.Core;
using OmsiMapEditor.Core.Localization;
using UnityEngine;
using UnityEngine.UIElements;

namespace OmsiMapEditor.UI
{
    /// <summary>
    /// Floating live performance profiler window displaying frame sparkline, summary metrics,
    /// hierarchical subsystem timings, and recent frame spikes or editor events.
    /// </summary>
    internal sealed class ProfilerWindow : FloatingWindowFrame
    {
        private const int EventPoolCapacity = 50;
        private const int FrameCapacity = 240;

        private sealed class ScopeRow
        {
            public VisualElement Root;
            public Label Name;
            public Label Avg;
            public Label P95;
            public Label Max;
            public Label Last;
            public Label Calls;
        }

        private sealed class EventRow
        {
            public VisualElement Root;
            public Label Time;
            public Label Name;
            public Label Duration;
            public Label Detail;
        }

        private readonly Button pauseButton;
        private readonly IconElement pauseIcon;
        private readonly Label pauseLabel;
        private readonly Label fpsBadge;

        private readonly Label frameValue;
        private readonly Label threadsValue;
        private readonly Label canvasValue;
        private readonly Label renderValue;
        private readonly Label gcValue;
        private readonly Label memoryValue;

        private readonly ProfilerSparklineElement sparkline;
        private readonly Label sparklineWindowLabel;

        private readonly ScopeRow[] scopeRows;
        private readonly EventRow[] eventRows;

        private readonly List<ProfilerFrameSample> framesBuffer = new List<ProfilerFrameSample>(FrameCapacity);
        private readonly List<ProfilerScopeStats> scopeStatsBuffer = new List<ProfilerScopeStats>((int)ProfilerScopeId.Count);
        private readonly List<ProfilerEventEntry> eventsBuffer = new List<ProfilerEventEntry>(EventPoolCapacity);
        private readonly bool[] scopeRenderedFlags = new bool[(int)ProfilerScopeId.Count];

        private bool isPaused;
        private PerformanceProfiler lastProfiler;
        private string lastMonoUsedMb = "-";
        private string lastUnityUsedMb = "-";

        public ProfilerWindow(
            Action close,
            Action togglePause,
            Action clear,
            Action copyReport,
            Action saveReport)
            : base(new FloatingWindowOptions
            {
                Icon = "activity",
                TitleKey = "profiler.title",
                CollapseTooltipKey = "profiler.collapse.tooltip",
                ExpandTooltipKey = "profiler.expand.tooltip",
                CloseTooltipKey = "profiler.close.tooltip",
                ResizeTooltipKey = "profiler.resize.tooltip",
                DefaultSize = new Vector2(640f, 560f),
                LeastSize = new Vector2(440f, 360f)
            }, close)
        {
            AddToClassList("profiler-frame");
            focusable = true;
            tabIndex = -1;

            // Top control strip
            var controls = new VisualElement();
            controls.AddToClassList("profiler-controls");

            pauseButton = new Button(togglePause);
            pauseButton.AddToClassList("map-control-button");
            pauseButton.AddToClassList("profiler-control-button");
            pauseIcon = new IconElement("pause");
            pauseButton.Add(pauseIcon);
            pauseLabel = LocBindings.NewLabel("profiler.pause");
            pauseLabel.pickingMode = PickingMode.Ignore;
            pauseButton.Add(pauseLabel);
            controls.Add(pauseButton);

            var clearButton = new Button(clear);
            clearButton.AddToClassList("map-control-button");
            clearButton.AddToClassList("profiler-control-button");
            clearButton.Add(new IconElement("trash-2"));
            var clearLabel = LocBindings.NewLabel("profiler.clear");
            clearLabel.pickingMode = PickingMode.Ignore;
            clearButton.Add(clearLabel);
            controls.Add(clearButton);

            fpsBadge = new Label();
            fpsBadge.AddToClassList("profiler-fps-badge");
            controls.Add(fpsBadge);
            Content.Add(controls);

            // Summary grid (6 compact stat tiles)
            var summaryGrid = new VisualElement();
            summaryGrid.AddToClassList("profiler-summary");
            frameValue = AddStatTile(summaryGrid, "profiler.stat.frame");
            threadsValue = AddStatTile(summaryGrid, "profiler.stat.threads");
            canvasValue = AddStatTile(summaryGrid, "profiler.stat.canvas");
            renderValue = AddStatTile(summaryGrid, "profiler.stat.render");
            gcValue = AddStatTile(summaryGrid, "profiler.stat.gc");
            memoryValue = AddStatTile(summaryGrid, "profiler.stat.memory");
            Content.Add(summaryGrid);

            // Sparkline box
            var sparklineBox = new VisualElement();
            sparklineBox.AddToClassList("profiler-sparkline-box");
            sparkline = new ProfilerSparklineElement();
            sparklineBox.Add(sparkline);

            var legendRow = new VisualElement();
            legendRow.AddToClassList("profiler-sparkline-legend");
            var legendLeft = LocBindings.NewLabel("profiler.sparkline.legend");
            legendRow.Add(legendLeft);
            sparklineWindowLabel = new Label();
            legendRow.Add(sparklineWindowLabel);
            sparklineBox.Add(legendRow);
            Content.Add(sparklineBox);

            // Subsystems section
            var scopesHeader = LocBindings.NewLabel("profiler.scopes.title");
            scopesHeader.AddToClassList("profiler-section-title");
            Content.Add(scopesHeader);

            var tableHead = new VisualElement();
            tableHead.AddToClassList("profiler-table-head");
            var colScope = LocBindings.NewLabel("profiler.col.scope");
            colScope.AddToClassList("profiler-col-name");
            var colAvg = LocBindings.NewLabel("profiler.col.avg");
            colAvg.AddToClassList("profiler-col-num");
            var colP95 = LocBindings.NewLabel("profiler.col.p95");
            colP95.AddToClassList("profiler-col-num");
            var colMax = LocBindings.NewLabel("profiler.col.max");
            colMax.AddToClassList("profiler-col-num");
            var colLast = LocBindings.NewLabel("profiler.col.last");
            colLast.AddToClassList("profiler-col-num");
            var colCalls = LocBindings.NewLabel("profiler.col.calls");
            colCalls.AddToClassList("profiler-col-num");
            tableHead.Add(colScope);
            tableHead.Add(colAvg);
            tableHead.Add(colP95);
            tableHead.Add(colMax);
            tableHead.Add(colLast);
            tableHead.Add(colCalls);
            Content.Add(tableHead);

            var scopesScroll = new ScrollView(ScrollViewMode.Vertical);
            scopesScroll.AddToClassList("profiler-scroll");
            scopesScroll.AddToClassList("profiler-scopes-scroll");
            scopeRows = new ScopeRow[(int)ProfilerScopeId.Count];
            for (var i = 0; i < scopeRows.Length; i++)
            {
                var row = CreateScopeRow();
                row.Root.style.display = DisplayStyle.None;
                scopeRows[i] = row;
                scopesScroll.Add(row.Root);
            }
            Content.Add(scopesScroll);

            // Recent spikes & actions section
            var eventsHeader = LocBindings.NewLabel("profiler.events.title");
            eventsHeader.AddToClassList("profiler-section-title");
            Content.Add(eventsHeader);

            var eventsScroll = new ScrollView(ScrollViewMode.Vertical);
            eventsScroll.AddToClassList("profiler-scroll");
            eventsScroll.AddToClassList("profiler-events-scroll");
            eventRows = new EventRow[EventPoolCapacity];
            for (var i = 0; i < eventRows.Length; i++)
            {
                var row = CreateEventRow();
                row.Root.style.display = DisplayStyle.None;
                eventRows[i] = row;
                eventsScroll.Add(row.Root);
            }
            Content.Add(eventsScroll);

            CompleteFrame();

            DiscardButton.RemoveFromClassList("dialog-primary");
            LocBindings.Text(DiscardButton, "profiler.copy");
            DiscardButton.clicked += copyReport;

            LocBindings.Text(ApplyButton, "profiler.save");
            ApplyButton.clicked += saveReport;

            RenderEmptyState();
        }

        public void SetPausedVisual(bool paused)
        {
            isPaused = paused;
            pauseIcon.SetIcon(paused ? "play" : "pause");
            pauseButton.EnableInClassList("profiler-control-paused", paused);
            if (paused)
                LocBindings.Text(pauseLabel, "profiler.resume");
            else
                LocBindings.Text(pauseLabel, "profiler.pause");
            UpdateStatusText(lastProfiler != null ? lastProfiler.SampleCount : 0);
        }

        public void UpdateView(PerformanceProfiler profiler, string monoUsedMb, string unityUsedMb)
        {
            lastProfiler = profiler;
            lastMonoUsedMb = string.IsNullOrEmpty(monoUsedMb) ? Loc.T("profiler.stat.empty") : monoUsedMb;
            lastUnityUsedMb = string.IsNullOrEmpty(unityUsedMb) ? Loc.T("profiler.stat.empty") : unityUsedMb;

            if (profiler == null)
            {
                RenderEmptyState();
                return;
            }

            profiler.CopyFrames(framesBuffer);
            sparkline.SetFrames(framesBuffer);
            sparklineWindowLabel.text = Loc.T("profiler.sparkline.window", ("count", framesBuffer.Count));

            var summary = profiler.ComputeSummary();
            var culture = CultureInfo.InvariantCulture;

            if (summary.SampleCount == 0)
            {
                var empty = Loc.T("profiler.stat.empty");
                fpsBadge.text = Loc.T("profiler.fps.empty");
                frameValue.text = empty;
                threadsValue.text = empty;
                canvasValue.text = empty;
                renderValue.text = empty;
                gcValue.text = empty;
            }
            else
            {
                fpsBadge.text = Loc.T(
                    "profiler.fps.value",
                    ("fps", summary.AvgFps.ToString("F1", culture)),
                    ("ms", summary.AvgFrameMs.ToString("F1", culture)));
                frameValue.text = Loc.T(
                    "profiler.stat.frame.value",
                    ("avg", summary.AvgFrameMs.ToString("F1", culture)),
                    ("p95", summary.P95FrameMs.ToString("F1", culture)),
                    ("max", summary.MaxFrameMs.ToString("F1", culture)));
                threadsValue.text = Loc.T(
                    "profiler.stat.threads.value",
                    ("main", summary.AvgMainThreadMs.ToString("F1", culture)),
                    ("render", summary.AvgRenderThreadMs.ToString("F1", culture)));
                canvasValue.text = Loc.T(
                    "profiler.stat.canvas.value",
                    ("rate", summary.AvgCanvasRedrawsPerSecond.ToString("F1", culture)));
                renderValue.text = Loc.T(
                    "profiler.stat.render.value",
                    ("draws", FormatCompactCount(summary.LastDrawCalls, culture)),
                    ("batches", FormatCompactCount(summary.LastBatches, culture)),
                    ("tris", FormatCompactCount(summary.LastTriangles, culture)));
                gcValue.text = Loc.T(
                    "profiler.stat.gc.value",
                    ("kb", summary.AvgGcAllocKb.ToString("F1", culture)),
                    ("runs", summary.TotalGcCollections));
            }

            memoryValue.text = Loc.T(
                "profiler.stat.memory.value",
                ("mono", lastMonoUsedMb),
                ("unity", lastUnityUsedMb));

            UpdateScopeRows(profiler, culture);
            UpdateEventRows(profiler, culture);
            UpdateStatusText(summary.SampleCount);
        }

        public void RefreshTexts()
        {
            LocBindings.Refresh(this);
            SetPausedVisual(isPaused);
            if (lastProfiler != null)
                UpdateView(lastProfiler, lastMonoUsedMb, lastUnityUsedMb);
            else
                RenderEmptyState();
        }

        private void RenderEmptyState()
        {
            var empty = Loc.T("profiler.stat.empty");
            sparkline.SetFrames(null);
            sparklineWindowLabel.text = Loc.T("profiler.sparkline.window", ("count", 0));
            fpsBadge.text = Loc.T("profiler.fps.empty");
            frameValue.text = empty;
            threadsValue.text = empty;
            canvasValue.text = empty;
            renderValue.text = empty;
            gcValue.text = empty;
            memoryValue.text = Loc.T("profiler.stat.memory.value", ("mono", lastMonoUsedMb), ("unity", lastUnityUsedMb));

            for (var i = 0; i < scopeRows.Length; i++)
                scopeRows[i].Root.style.display = DisplayStyle.None;
            for (var i = 0; i < eventRows.Length; i++)
                eventRows[i].Root.style.display = DisplayStyle.None;

            UpdateStatusText(0);
        }

        private void UpdateStatusText(int sampleCount)
        {
            if (StatusLabel == null)
                return;

            if (isPaused)
                StatusLabel.text = Loc.T("profiler.status.paused", ("count", sampleCount));
            else
                StatusLabel.text = Loc.T("profiler.status.recording", ("count", sampleCount));
        }

        private void UpdateScopeRows(PerformanceProfiler profiler, CultureInfo culture)
        {
            profiler.ComputeScopeStats(scopeStatsBuffer);
            Array.Clear(scopeRenderedFlags, 0, scopeRenderedFlags.Length);

            var rowIndex = 0;

            // Parent scopes sorted by AvgMs descending, followed immediately by their active children.
            for (var i = 0; i < scopeStatsBuffer.Count; i++)
            {
                var parentStat = scopeStatsBuffer[i];
                var parentInfo = ProfilerScopeMetadata.GetInfo(parentStat.Scope);
                if (parentInfo.Parent.HasValue)
                    continue;

                if (rowIndex < scopeRows.Length)
                {
                    AssignScopeRow(scopeRows[rowIndex++], parentInfo.DisplayName, false, parentStat, culture);
                    scopeRenderedFlags[(int)parentStat.Scope] = true;
                }

                for (var j = 0; j < scopeStatsBuffer.Count; j++)
                {
                    var childStat = scopeStatsBuffer[j];
                    var childInfo = ProfilerScopeMetadata.GetInfo(childStat.Scope);
                    if (childInfo.Parent != parentStat.Scope)
                        continue;

                    if (rowIndex < scopeRows.Length)
                    {
                        AssignScopeRow(scopeRows[rowIndex++], "  └ " + childInfo.DisplayName, true, childStat, culture);
                        scopeRenderedFlags[(int)childStat.Scope] = true;
                    }
                }
            }

            // Orphan child scopes whose parent had 0 samples still render cleanly.
            for (var i = 0; i < scopeStatsBuffer.Count; i++)
            {
                var stat = scopeStatsBuffer[i];
                if (scopeRenderedFlags[(int)stat.Scope] || rowIndex >= scopeRows.Length)
                    continue;

                var info = ProfilerScopeMetadata.GetInfo(stat.Scope);
                var displayName = info.Parent.HasValue
                    ? string.Format(culture, "{0} ({1})", info.DisplayName, ProfilerScopeMetadata.GetInfo(info.Parent.Value).DisplayName)
                    : info.DisplayName;
                AssignScopeRow(scopeRows[rowIndex++], displayName, false, stat, culture);
            }

            for (var i = rowIndex; i < scopeRows.Length; i++)
                scopeRows[i].Root.style.display = DisplayStyle.None;
        }

        private static void AssignScopeRow(
            ScopeRow row,
            string displayName,
            bool isChild,
            ProfilerScopeStats stat,
            CultureInfo culture)
        {
            row.Root.style.display = DisplayStyle.Flex;
            row.Root.EnableInClassList("profiler-row-child", isChild);
            row.Name.text = displayName;
            row.Avg.text = stat.AvgMs.ToString("F2", culture);
            row.P95.text = stat.P95Ms.ToString("F2", culture);
            row.Max.text = stat.MaxMs.ToString("F2", culture);
            row.Last.text = stat.LastMs.ToString("F2", culture);
            row.Calls.text = stat.AvgCallsPerFrame.ToString("F1", culture);
        }

        private void UpdateEventRows(PerformanceProfiler profiler, CultureInfo culture)
        {
            profiler.CopyEvents(eventsBuffer);
            var rowIndex = 0;
            for (var i = eventsBuffer.Count - 1; i >= 0 && rowIndex < eventRows.Length; i--)
            {
                var evt = eventsBuffer[i];
                var row = eventRows[rowIndex++];
                row.Root.style.display = DisplayStyle.Flex;
                row.Root.EnableInClassList("profiler-row-spike", evt.IsFrameSpike);
                row.Time.text = FormatEventTimestamp(evt.TimestampSeconds, culture);
                row.Name.text = evt.Name;
                row.Duration.text = string.Format(culture, "{0:F1} ms", evt.DurationMs);
                row.Detail.text = evt.Detail ?? string.Empty;
            }

            for (var i = rowIndex; i < eventRows.Length; i++)
                eventRows[i].Root.style.display = DisplayStyle.None;
        }

        private static string FormatEventTimestamp(double timestampSeconds, CultureInfo culture)
        {
            var clamped = timestampSeconds > 0.0 ? timestampSeconds : 0.0;
            var totalTenths = (int)Math.Floor(clamped * 10.0);
            var tenths = totalTenths % 10;
            var totalSeconds = totalTenths / 10;
            var minutes = totalSeconds / 60;
            var seconds = totalSeconds % 60;
            return string.Format(culture, "+{0:00}:{1:00}.{2}", minutes, seconds, tenths);
        }

        private static string FormatCompactCount(long value, CultureInfo culture)
        {
            if (value >= 1000000L)
                return (value / 1000000.0).ToString("0.0", culture) + "M";
            if (value >= 10000L)
                return (value / 1000.0).ToString("0.0", culture) + "k";
            return value.ToString(culture);
        }

        private static Label AddStatTile(VisualElement grid, string labelKey)
        {
            var tile = new VisualElement();
            tile.AddToClassList("profiler-stat");
            var title = LocBindings.NewLabel(labelKey); // i18n:keys
            title.AddToClassList("profiler-stat-label");
            var value = new Label();
            value.AddToClassList("profiler-stat-value");
            tile.Add(title);
            tile.Add(value);
            grid.Add(tile);
            return value;
        }

        private static ScopeRow CreateScopeRow()
        {
            var root = new VisualElement();
            root.AddToClassList("profiler-row");

            var name = new Label();
            name.AddToClassList("profiler-col-name");
            var avg = new Label();
            avg.AddToClassList("profiler-col-num");
            var p95 = new Label();
            p95.AddToClassList("profiler-col-num");
            var max = new Label();
            max.AddToClassList("profiler-col-num");
            var last = new Label();
            last.AddToClassList("profiler-col-num");
            var calls = new Label();
            calls.AddToClassList("profiler-col-num");

            root.Add(name);
            root.Add(avg);
            root.Add(p95);
            root.Add(max);
            root.Add(last);
            root.Add(calls);

            return new ScopeRow
            {
                Root = root,
                Name = name,
                Avg = avg,
                P95 = p95,
                Max = max,
                Last = last,
                Calls = calls
            };
        }

        private static EventRow CreateEventRow()
        {
            var root = new VisualElement();
            root.AddToClassList("profiler-row");

            var time = new Label();
            time.AddToClassList("profiler-event-time");
            var name = new Label();
            name.AddToClassList("profiler-event-name");
            var duration = new Label();
            duration.AddToClassList("profiler-event-dur");
            var detail = new Label();
            detail.AddToClassList("profiler-event-detail");

            root.Add(time);
            root.Add(name);
            root.Add(duration);
            root.Add(detail);

            return new EventRow
            {
                Root = root,
                Time = time,
                Name = name,
                Duration = duration,
                Detail = detail
            };
        }
    }
}
