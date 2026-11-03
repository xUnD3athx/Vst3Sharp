namespace Vst3.Editor;

/// <summary>Straight RGBA color; converted to Skia's color on the way to the canvas.</summary>
public readonly struct UiColor
{
    public UiColor(byte r, byte g, byte b, byte a = 255)
    {
        R = r;
        G = g;
        B = b;
        A = a;
    }

    public byte R { get; }

    public byte G { get; }

    public byte B { get; }

    public byte A { get; }

    internal SkiaSharp.SKColor ToColor() => new(R, G, B, A);
}
