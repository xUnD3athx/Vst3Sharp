using SkiaSharp;

namespace Vst3.Editor;

/// <summary>
/// Software renderer: draws the editor straight into a BGRA bitmap through Skia and blits it with
/// GDI. The editor's scale is applied as a canvas transform, so authors keep working in logical
/// units while glyphs and geometry are rasterised at device resolution.
/// </summary>
internal sealed unsafe class SkiaRenderer : IDisposable
{
    private static readonly SKColor Background = new(30, 30, 34);

    private SKBitmap _bitmap;
    private SKCanvas _canvas;
    private readonly UiPaints _paints = new();
    private int _width;
    private int _height;

    public SkiaRenderer(int width, int height)
    {
        _width = width;
        _height = height;
        _bitmap = new SKBitmap(CreateInfo(width, height));
        _canvas = new SKCanvas(_bitmap);
    }

    private static SKImageInfo CreateInfo(int width, int height) =>
        new(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);

    public void Resize(int width, int height)
    {
        if (width == _width && height == _height)
            return;

        _canvas.Dispose();
        _bitmap.Dispose();
        _width = width;
        _height = height;
        _bitmap = new SKBitmap(CreateInfo(width, height));
        _canvas = new SKCanvas(_bitmap);
    }

    public void Render(EditorView view, float scale, nint hwnd)
    {
        _canvas.Clear(Background);

        // Save/restore by count, not by pair: an author who forgets a PopClip would otherwise
        // pop the frame transform and leave every later frame drawn at the wrong scale.
        int saved = _canvas.Save();
        if (scale > 0.0f && MathF.Abs(scale - 1.0f) > 0.0001f)
            _canvas.Scale(scale);

        view.OnRender(new UiCanvas(_canvas, _paints, view.Width, view.Height, scale));

        _canvas.RestoreToCount(saved);
        Blit(hwnd);
    }

    private void Blit(nint hwnd)
    {
        nint dc = Win32.GetDC(hwnd);
        if (dc == 0)
            return;

        try
        {
            var info = new Win32.BITMAPINFO();
            info.Header.Size = (uint)sizeof(Win32.BITMAPINFOHEADER);
            info.Header.Width = _width;
            info.Header.Height = -_height;
            info.Header.Planes = 1;
            info.Header.BitCount = 32;

            Win32.StretchDIBits(
                dc, 0, 0, _width, _height, 0, 0, _width, _height,
                (void*)_bitmap.GetPixels(), &info, Win32.DIB_RGB_COLORS, Win32.SRCCOPY);
        }
        finally
        {
            Win32.ReleaseDC(hwnd, dc);
        }
    }

    public void SaveSnapshot(string path)
    {
        using var image = SKImage.FromBitmap(_bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        using var stream = File.Create(path);
        data.SaveTo(stream);
    }

    public void Dispose()
    {
        _canvas.Dispose();
        _bitmap.Dispose();
        _paints.Dispose();
    }
}
