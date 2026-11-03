using System;
using System.Numerics;
using SkiaSharp;
using Vst3.Editor;

namespace Plugin.SineSynth;

/// <summary>
/// Example custom editor: one hand-drawn level knob. Also doubles as the drawing-surface showcase
/// for Vst3.Editor — gradient fills, arcs, procedural paths, clipping, layers and transforms.
/// </summary>
public sealed class SineSynthEditor : EditorView
{
    private const int LevelIndex = 0;
    private const uint LevelId = 0;
    private const float KnobRadius = 54.0f;
    private const float RingRadius = KnobRadius + 14.0f;
    private const float BadgeWidth = 140.0f;
    private const float BadgeHeight = 96.0f;

    private bool _dragging;
    private float _centerX;
    private float _centerY;

    public override void OnRender(UiCanvas ui)
    {
        float width = ui.Width;
        float height = ui.Height;

        ui.Rect(0, 0, width, height, new UiColor(22, 22, 26));

        // Shadow first, then the card itself with a top-lit gradient.
        ui.Shadow(16, 16, width - 32, height - 32, 10, 0, 10, 14, new UiColor(0, 0, 0, 230));
        ui.RoundRect(
            16,
            16,
            width - 32,
            height - 32,
            10,
            UiGradient.Vertical(16, 16, width - 32, height - 32, new UiColor(42, 42, 50), new UiColor(24, 24, 30)));
        ui.RectOutline(16, 16, width - 32, height - 32, new UiColor(70, 70, 84), 2, 10);

        ui.Text(36, 32, "SineSynth", new UiColor(238, 238, 242), 24);
        ui.Text(36, 64, "16-voice sine", new UiColor(132, 132, 144), 14);

        _centerX = width * 0.5f;
        _centerY = height * 0.54f;

        double level = Parameters.GetNormalized(LevelIndex);
        float sweepDegrees = (float)level * 270.0f;
        float angleDegrees = -135.0f + sweepDegrees;

        // Blur layer: a solid disc becomes a soft glow once the group is composited. Drawn before
        // the ring so the track keeps its contrast.
        ui.PushLayer(0.32f, 10.0f);
        ui.Circle(_centerX, _centerY, KnobRadius + 8.0f, new UiColor(0, 190, 255, 220));
        ui.PopLayer();

        // Ring: a dim track and the current value, both drawn as stroked arcs (-225 is 135 degrees
        // measured clockwise from +x, i.e. the lower left of the dial).
        ui.Arc(_centerX, _centerY, RingRadius, -225.0f, 270.0f, new UiColor(46, 46, 56), 6.0f, roundCaps: true);

        ui.Arc(_centerX, _centerY, RingRadius, -225.0f, sweepDegrees, new UiColor(0, 200, 255), 6.0f, roundCaps: true);

        // Body: radial gradient offset towards the top left, so the cap reads as a lit dome.
        ui.Circle(
            _centerX,
            _centerY,
            KnobRadius,
            UiGradient.Radial(
                _centerX - KnobRadius * 0.35f,
                _centerY - KnobRadius * 0.4f,
                KnobRadius * 1.25f,
                new UiColor(78, 78, 92),
                new UiColor(20, 20, 26)));
        ui.Circle(_centerX, _centerY, KnobRadius, new UiColor(92, 92, 108), filled: false);

        // Transform stack: rotate the pointer instead of pre-computing both end points.
        ui.Save();
        ui.Translate(_centerX, _centerY);
        ui.Rotate(angleDegrees);
        ui.PathOutline(
            path =>
            {
                path.MoveTo(12.0f, 0.0f);
                path.LineTo(KnobRadius - 8.0f, 0.0f);
            },
            new UiColor(0, 210, 255),
            5.0f,
            roundCaps: true);
        ui.Restore();

        string value = (level * 100.0).ToString("0") + "%";
        Vector2 size = ui.MeasureText(value, 20);
        ui.Text(_centerX - size.X / 2, _centerY + KnobRadius + 18, value, new UiColor(220, 220, 228), 20);

        DrawWaveBadge(ui);

        ui.Text(36, height - 40, "drag the knob or use the wheel", new UiColor(110, 110, 122), 13);
    }

    public override void OnPointerDown(in UiPointerEvent e)
    {
        if (e.Button != UiMouseButton.Left)
            return;

        float dx = e.X - _centerX;
        float dy = e.Y - _centerY;
        float reach = KnobRadius + 12;
        if (dx * dx + dy * dy > reach * reach)
            return;

        _dragging = true;
        BeginEdit(LevelId);
        SetFromY(e.Y);
    }

    public override void OnPointerMove(in UiPointerEvent e)
    {
        if (_dragging)
            SetFromY(e.Y);
    }

    public override void OnPointerUp(in UiPointerEvent e)
    {
        if (!_dragging)
            return;

        _dragging = false;
        EndEdit(LevelId);
    }

    public override void OnWheel(in UiWheelEvent e)
    {
        double level = Parameters.GetNormalized(LevelIndex) + e.Delta * 0.02;
        SetParameter(LevelId, Math.Clamp(level, 0.0, 1.0));
    }

    private void SetFromY(float y)
    {
        float top = _centerY - KnobRadius;
        float value = 1.0f - (y - top) / (KnobRadius * 2.0f);
        SetParameter(LevelId, Math.Clamp(value, 0.0f, 1.0f));
    }

    /// <summary>Decorative sine panel: a clipped, procedurally built path.</summary>
    private static void DrawWaveBadge(UiCanvas ui)
    {
        float left = ui.Width - 48.0f - BadgeWidth;
        float top = 116.0f;

        ui.PushClip(
            path => path.AddRoundRect(new SKRect(left, top, left + BadgeWidth, top + BadgeHeight), 8.0f, 8.0f),
            antialias: true);

        ui.Rect(
            left,
            top,
            BadgeWidth,
            BadgeHeight,
            UiGradient.Vertical(left, top, BadgeWidth, BadgeHeight, new UiColor(18, 18, 22), new UiColor(28, 28, 34)));

        // The wave starts and ends outside the clip, so the rounded corners crop it.
        ui.PathOutline(
            path =>
            {
                const int Steps = 96;
                float start = left - 8.0f;
                float span = BadgeWidth + 16.0f;
                float midY = top + BadgeHeight * 0.5f;

                for (int i = 0; i <= Steps; i++)
                {
                    float t = i / (float)Steps;
                    float x = start + span * t;
                    float y = midY + MathF.Sin(t * MathF.PI * 4.0f) * (BadgeHeight * 0.3f);

                    if (i == 0)
                        path.MoveTo(x, y);
                    else
                        path.LineTo(x, y);
                }
            },
            new UiColor(0, 200, 255, 200),
            2.0f,
            roundCaps: true);

        ui.PopClip();
        ui.RectOutline(left, top, BadgeWidth, BadgeHeight, new UiColor(64, 64, 76), 1.0f, 8.0f);
    }
}
