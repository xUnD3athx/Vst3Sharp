using SkiaSharp;

namespace Vst3.Editor;

/// <summary>
/// Reusable paints and font instances for one renderer. Skia objects are relatively expensive to
/// create, so the canvas mutates a handful of them instead of allocating per primitive.
/// </summary>
internal sealed class UiPaints : IDisposable
{
    public readonly SKPaint Fill = new() { IsAntialias = true, Style = SKPaintStyle.Fill };

    public readonly SKPaint Stroke = new() { IsAntialias = true, Style = SKPaintStyle.Stroke };

    public readonly SKPaint TextPaint = new() { IsAntialias = true, Style = SKPaintStyle.Fill };

    private readonly Dictionary<float, SKFont> _fonts = new();

    private SKTypeface? _typeface;
    private bool _ownsTypeface;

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
        Fill.Dispose();
        Stroke.Dispose();
        TextPaint.Dispose();

        if (_ownsTypeface)
            _typeface?.Dispose();
    }
}
