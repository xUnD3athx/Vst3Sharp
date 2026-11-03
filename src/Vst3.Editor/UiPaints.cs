using SkiaSharp;

namespace Vst3.Editor;

/// <summary>
/// Reusable paints, shaders and font instances for one renderer. Skia objects are relatively
/// expensive to create, so the canvas mutates a handful of them instead of allocating per
/// primitive.
/// </summary>
internal sealed class UiPaints : IDisposable
{
    /// <summary>Bilinear filtering without mipmaps: right for images drawn at or near 1:1.</summary>
    public static readonly SKSamplingOptions Sampling = new(SKFilterMode.Linear, SKMipmapMode.None);

    private const int GradientCacheLimit = 64;
    private const int BlurCacheLimit = 16;

    private readonly SKPaint _fill = new() { IsAntialias = true, Style = SKPaintStyle.Fill };
    private readonly SKPaint _stroke = new() { IsAntialias = true, Style = SKPaintStyle.Stroke };
    private readonly SKPaint _text = new() { IsAntialias = true, Style = SKPaintStyle.Fill };
    private readonly SKPaint _image = new() { IsAntialias = true, Style = SKPaintStyle.Fill };
    private readonly SKPath _path = new();

    private readonly Dictionary<UiGradient, SKShader> _gradients = new();
    private readonly Dictionary<float, SKImageFilter> _blurs = new();
    private readonly Dictionary<float, SKFont> _fonts = new();

    private SKTypeface? _typeface;
    private bool _ownsTypeface;

    public SKPaint TextPaint => _text;

    public SKPaint ImagePaint => _image;

    /// <summary>Paint handed to <see cref="SKCanvas.SaveLayer(SKPaint)"/> for opacity layers.</summary>
    public SKPaint LayerPaint { get; } = new();

    /// <summary>Cleared scratch path for procedural geometry, reused to keep the frame allocation free.</summary>
    public SKPath Path
    {
        get
        {
            _path.Reset();
            return _path;
        }
    }

    public SKPaint SolidFill(UiColor color)
    {
        _fill.Shader = null;
        _fill.Color = color.ToColor();
        return _fill;
    }

    public SKPaint GradientFill(in UiGradient gradient)
    {
        _fill.Shader = GradientShader(gradient);
        return _fill;
    }

    public SKPaint SolidStroke(UiColor color, float thickness)
    {
        _stroke.Shader = null;
        _stroke.Color = color.ToColor();
        _stroke.StrokeWidth = thickness;
        _stroke.StrokeCap = SKStrokeCap.Butt;
        _stroke.StrokeJoin = SKStrokeJoin.Miter;
        return _stroke;
    }

    public SKPaint GradientStroke(in UiGradient gradient, float thickness)
    {
        _stroke.Shader = GradientShader(gradient);
        _stroke.StrokeWidth = thickness;
        _stroke.StrokeCap = SKStrokeCap.Butt;
        return _stroke;
    }

    /// <summary>
    /// Shader for a gradient, cached by value. Static interface gradients are redrawn every frame,
    /// so rebuilding the shader each time would allocate native handles for nothing.
    /// </summary>
    public SKShader GradientShader(in UiGradient gradient)
    {
        if (_gradients.TryGetValue(gradient, out SKShader? cached))
            return cached;

        if (_gradients.Count >= GradientCacheLimit)
        {
            // Animated gradients defeat the cache; drop it wholesale rather than grow without end.
            foreach (SKShader shader in _gradients.Values)
                shader.Dispose();

            _gradients.Clear();
        }

        SKShader created = gradient.CreateShader();
        _gradients[gradient] = created;
        return created;
    }

    /// <summary>
    /// Gaussian blur filter for a sigma, cached by value: a glow or drop shadow that keeps the same
    /// radius should not rebuild the filter every frame. Bounded, because animated radii miss.
    /// </summary>
    public SKImageFilter Blur(float sigma)
    {
        if (_blurs.TryGetValue(sigma, out SKImageFilter? cached))
            return cached;

        if (_blurs.Count >= BlurCacheLimit)
        {
            foreach (SKImageFilter filter in _blurs.Values)
                filter.Dispose();

            _blurs.Clear();
        }

        SKImageFilter created = SKImageFilter.CreateBlur(sigma, sigma);
        _blurs[sigma] = created;
        return created;
    }

    /// <summary>Font for a logical size, cached. The canvas transform supplies the DPI factor.</summary>
    public SKFont Font(float size)
    {
        if (_fonts.TryGetValue(size, out SKFont? cached))
            return cached;

        if (_typeface is null)
        {
            _typeface = EditorFont.LoadTypeface(out bool owned);
            _ownsTypeface = owned;
        }

        var font = new SKFont(_typeface, size)
        {
            Edging = SKFontEdging.Antialias,
            Subpixel = true,
        };

        _fonts[size] = font;
        return font;
    }

    public void Dispose()
    {
        foreach (SKFont font in _fonts.Values)
            font.Dispose();

        _fonts.Clear();

        // Paints drop their reference to the shaders, so release them before the shader cache.
        _path.Dispose();
        _fill.Dispose();
        _stroke.Dispose();
        _text.Dispose();
        _image.Dispose();
        LayerPaint.Dispose();

        foreach (SKShader shader in _gradients.Values)
            shader.Dispose();

        _gradients.Clear();

        foreach (SKImageFilter filter in _blurs.Values)
            filter.Dispose();

        _blurs.Clear();

        if (_ownsTypeface)
            _typeface?.Dispose();
    }
}
