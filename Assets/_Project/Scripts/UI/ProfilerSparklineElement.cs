using System;
using System.Collections.Generic;
using OmsiMapEditor.Core;
using UnityEngine;
using UnityEngine.UIElements;

namespace OmsiMapEditor.UI
{
    /// <summary>
    /// Draws a rolling frame-time bar sparkline with 16.7 ms (60 FPS) and 33.3 ms (30 FPS) reference lines.
    /// </summary>
    internal sealed class ProfilerSparklineElement : VisualElement
    {
        private const double Target60FpsMs = 16.7;
        private const double Target30FpsMs = 33.3;
        private const double MinimumScaleMs = 35.0;
        private const int NominalWindowFrames = 240;

        private static readonly CustomStyleProperty<Color> SuccessColorProperty = new CustomStyleProperty<Color>("--sparkline-success");
        private static readonly CustomStyleProperty<Color> WarningColorProperty = new CustomStyleProperty<Color>("--sparkline-warning");
        private static readonly CustomStyleProperty<Color> ErrorColorProperty = new CustomStyleProperty<Color>("--sparkline-error");
        private static readonly CustomStyleProperty<Color> BorderSubtleColorProperty = new CustomStyleProperty<Color>("--sparkline-grid");
        private static readonly CustomStyleProperty<Color> TextMutedColorProperty = new CustomStyleProperty<Color>("--sparkline-muted");

        private readonly List<double> frameDurations = new List<double>(NominalWindowFrames);

        private Color successColor = new Color32(0x55, 0xB8, 0x87, 0xFF);
        private Color warningColor = new Color32(0xE6, 0xB4, 0x50, 0xFF);
        private Color errorColor = new Color32(0xEA, 0x76, 0x76, 0xFF);
        private Color borderSubtleColor = new Color32(0x2E, 0x36, 0x42, 0xFF);
        private Color textMutedColor = new Color32(0x90, 0x9C, 0xAA, 0xFF);

        public ProfilerSparklineElement()
        {
            AddToClassList("profiler-sparkline");
            pickingMode = PickingMode.Ignore;
            generateVisualContent += Draw;
            RegisterCallback<CustomStyleResolvedEvent>(OnCustomStyleResolved);
        }

        public void SetFrames(IReadOnlyList<ProfilerFrameSample> frames)
        {
            frameDurations.Clear();
            if (frames != null)
            {
                for (var i = 0; i < frames.Count; i++)
                    frameDurations.Add(frames[i].FrameMs);
            }

            MarkDirtyRepaint();
        }

        private void OnCustomStyleResolved(CustomStyleResolvedEvent evt)
        {
            if (evt.customStyle.TryGetValue(SuccessColorProperty, out var success))
                successColor = success;
            if (evt.customStyle.TryGetValue(WarningColorProperty, out var warning))
                warningColor = warning;
            if (evt.customStyle.TryGetValue(ErrorColorProperty, out var error))
                errorColor = error;
            if (evt.customStyle.TryGetValue(BorderSubtleColorProperty, out var borderSubtle))
                borderSubtleColor = borderSubtle;
            if (evt.customStyle.TryGetValue(TextMutedColorProperty, out var textMuted))
                textMutedColor = textMuted;

            MarkDirtyRepaint();
        }

        private void Draw(MeshGenerationContext context)
        {
            var width = contentRect.width;
            var height = contentRect.height;
            if (width < 2f || height < 2f)
                return;

            var maxSampleMs = 0.0;
            for (var i = 0; i < frameDurations.Count; i++)
            {
                if (frameDurations[i] > maxSampleMs)
                    maxSampleMs = frameDurations[i];
            }

            var maxScale = Math.Max(MinimumScaleMs, maxSampleMs);
            var painter = context.painter2D;

            // Baseline rule
            painter.lineWidth = 1f;
            painter.strokeColor = borderSubtleColor;
            painter.BeginPath();
            painter.MoveTo(new Vector2(0f, height - 0.5f));
            painter.LineTo(new Vector2(width, height - 0.5f));
            painter.Stroke();

            // Reference lines for 60 FPS (16.7 ms) and 30 FPS (33.3 ms)
            DrawDashedReference(painter, width, height, maxScale, Target60FpsMs, WithAlpha(textMutedColor, 0.55f));
            DrawDashedReference(painter, width, height, maxScale, Target30FpsMs, WithAlpha(warningColor, 0.65f));

            var count = frameDurations.Count;
            if (count == 0)
                return;

            var slotCount = Math.Max(NominalWindowFrames, count);
            var stepX = width / slotCount;
            var barWidth = Mathf.Max(1f, stepX - (stepX >= 2.5f ? 0.5f : 0f));
            var startX = width - count * stepX;

            for (var i = 0; i < count; i++)
            {
                var ms = frameDurations[i];
                var normalized = Mathf.Clamp01((float)(ms / maxScale));
                var barHeight = Mathf.Max(1f, normalized * (height - 1f));
                var x0 = startX + i * stepX;
                var x1 = Mathf.Min(width, x0 + barWidth);
                var yTop = height - barHeight;

                painter.fillColor = ms <= Target60FpsMs ? successColor : ms <= Target30FpsMs ? warningColor : errorColor;
                painter.BeginPath();
                painter.MoveTo(new Vector2(x0, height));
                painter.LineTo(new Vector2(x0, yTop));
                painter.LineTo(new Vector2(x1, yTop));
                painter.LineTo(new Vector2(x1, height));
                painter.ClosePath();
                painter.Fill();
            }
        }

        private static void DrawDashedReference(Painter2D painter, float width, float height, double maxScale, double targetMs, Color color)
        {
            var y = Mathf.Clamp(height * (1f - (float)(targetMs / maxScale)), 0.5f, height - 1.5f);
            painter.lineWidth = 1f;
            painter.strokeColor = color;
            const float dashLength = 4f;
            const float gapLength = 3f;
            for (var x = 0f; x < width; x += dashLength + gapLength)
            {
                var xEnd = Mathf.Min(width, x + dashLength);
                painter.BeginPath();
                painter.MoveTo(new Vector2(x, y));
                painter.LineTo(new Vector2(xEnd, y));
                painter.Stroke();
            }
        }

        private static Color WithAlpha(Color color, float alpha)
        {
            return new Color(color.r, color.g, color.b, alpha);
        }
    }
}
