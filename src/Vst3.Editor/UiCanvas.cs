using System;
using System.Numerics;
using SkiaSharp;

namespace Vst3.Editor;

/// <summary>
/// Drawing surface handed to <see cref="EditorView.OnRender"/>. All coordinates and sizes are
/// logical (device-independent) units: the canvas carries the DPI/zoom transform, so authors never
/// deal with scaling themselves. Valid only inside <c>OnRender</c>.
/// </summary>
public readonly ref struct UiCanvas
{
    private readonly SKCanvas _canvas;
    private readonly UiPaints _paints;
    private readonly float _scale;

    internal UiCanvas(SKCanvas canvas, UiPaints paints, float width, float height, float scale)
    {
        _canvas = canvas;
        _paints = paints;
        Width = width;
        Height = height;
        _scale = scale > 0.0f ? scale : 1.0f;
    }

    /// <summary>Logical (unscaled) width.</summary>
    public float Width { get; }

    /// <summary>Logical (unscaled) height.</summary>
    public float Height { get; }

    /// <summary>Physical pixels per logical unit: DPI factor times host zoom.</summary>
    public float Scale => _scale;

    public void Rect(float x, float y, float width, float height, UiColor color)
    {
        _paints.Fill.Color = color.ToColor();
        _canvas.DrawRect(x, y, width, height, _paints.Fill);
    }

    public void RoundRect(float x, float y, float width, float height, float radius, UiColor color)
    {
        _paints.Fill.Color = color.ToColor();
        float r = MathF.Max(0.0f, radius);
        _canvas.DrawRoundRect(new SKRect(x, y, x + width, y + height), r, r, _paints.Fill);
    }

    public void RectOutline(
        float x,
        float y,
        float width,
        float height,
        UiColor color,
        float thickness = 1.0f,
        float radius = 0.0f)
    {
        _paints.Stroke.Color = color.ToColor();
        _paints.Stroke.StrokeWidth = thickness;

        var rect = new SKRect(x, y, x + width, y + height);
        float r = MathF.Max(0.0f, radius);
        if (r > 0.0f)
            _canvas.DrawRoundRect(rect, r, r, _paints.Stroke);
        else
            _canvas.DrawRect(rect, _paints.Stroke);
    }

    public void Circle(float centerX, float centerY, float radius, UiColor color, bool filled = true)
    {
        if (filled)
        {
            _paints.Fill.Color = color.ToColor();
            _canvas.DrawCircle(centerX, centerY, radius, _paints.Fill);
            return;
        }

        _paints.Stroke.Color = color.ToColor();
        _paints.Stroke.StrokeWidth = 1.0f;
        _canvas.DrawCircle(centerX, centerY, radius, _paints.Stroke);
    }

    public void Line(float x1, float y1, float x2, float y2, UiColor color, float thickness = 1.0f)
    {
        _paints.Stroke.Color = color.ToColor();
        _paints.Stroke.StrokeWidth = thickness;
        _canvas.DrawLine(x1, y1, x2, y2, _paints.Stroke);
    }

    /// <summary>
    /// Draws a soft drop shadow for a rounded rectangle and nothing else: call this before the
    /// shape itself. <paramref name="sigma"/> is the Gaussian sigma, roughly half the visual blur.
    /// </summary>
    public void Shadow(
        float x,
        float y,
        float width,
        float height,
        float radius,
        float offsetX,
        float offsetY,
        float sigma,
        UiColor color)
    {
        if (sigma <= 0.0f)
            return;

        using SKImageFilter filter = SKImageFilter.CreateDropShadowOnly(
            offsetX, offsetY, sigma, sigma, color.ToColor());
        using var paint = new SKPaint { ImageFilter = filter };

        _canvas.SaveLayer(paint);

        _paints.Fill.Color = SKColors.Black;
        float r = MathF.Max(0.0f, radius);

        // DropShadowOnly discards the source, so the fill colour never reaches the screen.
        _canvas.DrawRoundRect(new SKRect(x, y, x + width, y + height), r, r, _paints.Fill);

        _canvas.Restore();
    }

    /// <param name="size">Logical font size; 0 uses the configured editor font size.</param>
    /// <remarks><paramref name="y"/> is the top of the text box, not the baseline.</remarks>
    public void Text(float x, float y, string text, UiColor color, float size = 0.0f)
    {
        if (string.IsNullOrEmpty(text))
            return;

        SKFont font = _paints.Font(size > 0.0f ? size : EditorFont.PixelSize);
        _paints.TextPaint.Color = color.ToColor();
        _canvas.DrawText(text, x, y - font.Metrics.Ascent, font, _paints.TextPaint);
    }

    /// <returns>Logical size of the text, independent of the current scale.</returns>
    public Vector2 MeasureText(string text, float size = 0.0f)
    {
        if (string.IsNullOrEmpty(text))
            return Vector2.Zero;

        SKFont font = _paints.Font(size > 0.0f ? size : EditorFont.PixelSize);
        SKFontMetrics metrics = font.Metrics;
        return new Vector2(font.MeasureText(text), metrics.Descent - metrics.Ascent);
    }

    public void PushClip(float x, float y, float width, float height)
    {
        _canvas.Save();
        _canvas.ClipRect(new SKRect(x, y, x + width, y + height), SKClipOperation.Intersect, antialias: false);
    }

    public void PopClip() => _canvas.Restore();
}
