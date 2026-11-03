using System;
using System.Numerics;
using SkiaSharp;

namespace Vst3.Editor;

/// <summary>
/// Drawing surface handed to <see cref="EditorView.OnRender"/>. All coordinates and sizes are
/// logical (device-independent) units: the canvas carries the DPI/zoom transform, so authors never
/// deal with scaling themselves. Valid only inside <c>OnRender</c>.
/// </summary>
/// <remarks>
/// Clips, layers and transforms share one Skia save stack, so <see cref="PushClip(float, float, float, float)"/>,
/// <see cref="PushLayer"/> and <see cref="Save"/> can be unwound by any of the matching pop calls. The
/// renderer restores the stack by count after <c>OnRender</c>, so a forgotten pop costs one frame
/// rather than corrupting every later one.
/// </remarks>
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

    /// <summary>
    /// Escape hatch to the underlying Skia canvas, for effects the wrapper does not cover (blur,
    /// colour matrices, text blobs). The DPI transform is already applied; remember to save and
    /// restore around anything you change.
    /// </summary>
    public SKCanvas Native => _canvas;

    public void Rect(float x, float y, float width, float height, UiColor color) =>
        _canvas.DrawRect(x, y, width, height, _paints.SolidFill(color));

    public void Rect(float x, float y, float width, float height, UiGradient gradient) =>
        _canvas.DrawRect(x, y, width, height, _paints.GradientFill(gradient));

    public void RoundRect(float x, float y, float width, float height, float radius, UiColor color)
    {
        float r = MathF.Max(0.0f, radius);
        _canvas.DrawRoundRect(new SKRect(x, y, x + width, y + height), r, r, _paints.SolidFill(color));
    }

    public void RoundRect(float x, float y, float width, float height, float radius, UiGradient gradient)
    {
        float r = MathF.Max(0.0f, radius);
        _canvas.DrawRoundRect(new SKRect(x, y, x + width, y + height), r, r, _paints.GradientFill(gradient));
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
        SKPaint paint = _paints.SolidStroke(color, thickness);
        DrawRectOutline(new SKRect(x, y, x + width, y + height), radius, paint);
    }

    public void RectOutline(
        float x,
        float y,
        float width,
        float height,
        UiGradient gradient,
        float thickness = 1.0f,
        float radius = 0.0f)
    {
        SKPaint paint = _paints.GradientStroke(gradient, thickness);
        DrawRectOutline(new SKRect(x, y, x + width, y + height), radius, paint);
    }

    public void Circle(float centerX, float centerY, float radius, UiColor color, bool filled = true)
    {
        SKPaint paint = filled ? _paints.SolidFill(color) : _paints.SolidStroke(color, 1.0f);
        _canvas.DrawCircle(centerX, centerY, radius, paint);
    }

    public void Circle(float centerX, float centerY, float radius, UiGradient gradient)
    {
        _canvas.DrawCircle(centerX, centerY, radius, _paints.GradientFill(gradient));
    }

    public void Line(float x1, float y1, float x2, float y2, UiColor color, float thickness = 1.0f) =>
        _canvas.DrawLine(x1, y1, x2, y2, _paints.SolidStroke(color, thickness));

    /// <summary>
    /// Strokes a circular arc. Angles follow Skia: degrees clockwise from the positive x axis, so
    /// 180 to 360 sweeps the top half.
    /// </summary>
    public void Arc(
        float centerX,
        float centerY,
        float radius,
        float startDegrees,
        float sweepDegrees,
        UiColor color,
        float thickness = 1.0f,
        bool roundCaps = false)
    {
        if (radius <= 0.0f || MathF.Abs(sweepDegrees) < 0.01f)
            return;

        SKPath path = _paints.Path;
        var bounds = new SKRect(centerX - radius, centerY - radius, centerX + radius, centerY + radius);
        path.AddArc(bounds, startDegrees, sweepDegrees);

        SKPaint paint = _paints.SolidStroke(color, thickness);
        paint.StrokeCap = roundCaps ? SKStrokeCap.Round : SKStrokeCap.Butt;
        _canvas.DrawPath(path, paint);
    }

    /// <summary>Fills a path produced by <paramref name="build"/>. The path is recycled after the call.</summary>
    public void Path(Action<SKPath> build, UiColor color)
    {
        SKPath path = _paints.Path;
        build(path);
        _canvas.DrawPath(path, _paints.SolidFill(color));
    }

    public void Path(Action<SKPath> build, UiGradient gradient)
    {
        SKPath path = _paints.Path;
        build(path);
        _canvas.DrawPath(path, _paints.GradientFill(gradient));
    }

    /// <summary>Strokes a path produced by <paramref name="build"/>. The path is recycled after the call.</summary>
    public void PathOutline(
        Action<SKPath> build,
        UiColor color,
        float thickness = 1.0f,
        bool roundCaps = false)
    {
        SKPath path = _paints.Path;
        build(path);

        SKPaint paint = _paints.SolidStroke(color, thickness);
        paint.StrokeCap = roundCaps ? SKStrokeCap.Round : SKStrokeCap.Butt;
        _canvas.DrawPath(path, paint);
    }

    /// <summary>Draws an image into the given box, optionally rounded and faded.</summary>
    /// <param name="opacity">0 is invisible, 1 is fully opaque.</param>
    /// <param name="cornerRadius">Logical corner radius; 0 keeps the image rectangular.</param>
    public void Image(
        SKImage image,
        float x,
        float y,
        float width,
        float height,
        float opacity = 1.0f,
        float cornerRadius = 0.0f)
    {
        if (image is null || width <= 0.0f || height <= 0.0f)
            return;

        float alpha = Math.Clamp(opacity, 0.0f, 1.0f);
        if (alpha <= 0.0f)
            return;

        var destination = new SKRect(x, y, x + width, y + height);

        if (cornerRadius > 0.0f)
        {
            SKPath clip = _paints.Path;
            clip.AddRoundRect(destination, MathF.Min(cornerRadius, width * 0.5f), MathF.Min(cornerRadius, height * 0.5f));
            _canvas.Save();
            _canvas.ClipPath(clip, SKClipOperation.Intersect, antialias: true);
        }

        SKPaint paint = _paints.ImagePaint;
        paint.Color = SKColors.White.WithAlpha((byte)MathF.Round(alpha * 255.0f));
        _canvas.DrawImage(image, destination, UiPaints.Sampling, paint);

        if (cornerRadius > 0.0f)
            _canvas.Restore();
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

        float r = MathF.Max(0.0f, radius);
        SKPath path = _paints.Path;
        path.AddRoundRect(new SKRect(x, y, x + width, y + height), r, r);
        DrawShadow(path, offsetX, offsetY, sigma, color);
    }

    /// <summary>Drop shadow for an arbitrary path; draw the real shape afterwards.</summary>
    public void Shadow(Action<SKPath> build, float offsetX, float offsetY, float sigma, UiColor color)
    {
        if (sigma <= 0.0f)
            return;

        SKPath path = _paints.Path;
        build(path);
        DrawShadow(path, offsetX, offsetY, sigma, color);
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

    /// <summary>Clips to an arbitrary path; pair with <see cref="PopClip"/>.</summary>
    public void PushClip(Action<SKPath> build, bool antialias = true)
    {
        SKPath path = _paints.Path;
        build(path);
        _canvas.Save();
        _canvas.ClipPath(path, SKClipOperation.Intersect, antialias);
    }

    public void PopClip() => _canvas.Restore();

    /// <summary>
    /// Starts a transparency layer: everything drawn until <see cref="PopLayer"/> is composited as
    /// one group at <paramref name="opacity"/>, so overlapping shapes do not double up.
    /// </summary>
    /// <param name="blurSigma">
    /// Optional Gaussian blur applied to the whole group, roughly half the visual blur radius.
    /// The group is composited through an offscreen surface and a Gaussian pass.
    /// </param>
    public void PushLayer(float opacity = 1.0f, float blurSigma = 0.0f)
    {
        byte alpha = (byte)Math.Clamp(MathF.Round(Math.Clamp(opacity, 0.0f, 1.0f) * 255.0f), 0.0f, 255.0f);

        SKPaint paint = _paints.LayerPaint;
        paint.Color = SKColors.White.WithAlpha(alpha);

        // Skia copies the paint into the layer, so clearing it afterwards is unnecessary: the next
        // call always assigns either a cached filter or null.
        paint.ImageFilter = blurSigma > 0.0f ? _paints.Blur(blurSigma) : null;

        _canvas.SaveLayer(paint);
    }

    /// <summary>Convenience for a blur-only layer; equivalent to <c>PushLayer(1.0f, sigma)</c>.</summary>
    public void PushBlur(float sigma) => PushLayer(1.0f, sigma);

    public void PopLayer() => _canvas.Restore();

    /// <summary>Saves clip and transform state; pair with <see cref="Restore"/>.</summary>
    public void Save() => _canvas.Save();

    public void Restore() => _canvas.Restore();

    /// <summary>Offsets everything drawn afterwards, on top of the DPI transform.</summary>
    public void Translate(float dx, float dy) => _canvas.Translate(dx, dy);

    /// <summary>Scales everything drawn afterwards. Named "By" to leave <see cref="Scale"/> as the DPI factor.</summary>
    public void ScaleBy(float factor) => _canvas.Scale(factor, factor);

    public void ScaleBy(float scaleX, float scaleY) => _canvas.Scale(scaleX, scaleY);

    public void Rotate(float degrees) => _canvas.RotateDegrees(degrees);

    /// <summary>Rotates around a point given in the current coordinate space.</summary>
    public void Rotate(float degrees, float centerX, float centerY) =>
        _canvas.RotateDegrees(degrees, centerX, centerY);

    private void DrawRectOutline(SKRect rect, float radius, SKPaint paint)
    {
        float r = MathF.Max(0.0f, radius);
        if (r > 0.0f)
            _canvas.DrawRoundRect(rect, r, r, paint);
        else
            _canvas.DrawRect(rect, paint);
    }

    private void DrawShadow(SKPath path, float offsetX, float offsetY, float sigma, UiColor color)
    {
        using SKImageFilter filter = SKImageFilter.CreateDropShadowOnly(
            offsetX, offsetY, sigma, sigma, color.ToColor());
        using var paint = new SKPaint { ImageFilter = filter };

        _canvas.SaveLayer(paint);

        // DropShadowOnly discards the source, so the fill colour never reaches the screen.
        _canvas.DrawPath(path, _paints.SolidFill(new UiColor(0, 0, 0)));

        _canvas.Restore();
    }
}
