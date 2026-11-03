using System;

namespace Vst3.Editor;

/// <summary>Straight RGBA color; converted to Skia's color on the way to the canvas.</summary>
public readonly struct UiColor : IEquatable<UiColor>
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

    /// <summary>Same colour with a different alpha.</summary>
    public UiColor WithAlpha(byte alpha) => new(R, G, B, alpha);

    /// <summary>Same colour scaled towards transparent; 0 = fully transparent, 1 = unchanged.</summary>
    public UiColor Fade(float amount) =>
        WithAlpha((byte)Math.Clamp(MathF.Round(A * Math.Clamp(amount, 0.0f, 1.0f)), 0.0f, 255.0f));

    /// <summary>Blends towards <paramref name="other"/>; 0 returns this colour, 1 returns the other.</summary>
    public UiColor Lerp(UiColor other, float amount)
    {
        amount = Math.Clamp(amount, 0.0f, 1.0f);
        return new UiColor(
            Mix(R, other.R, amount),
            Mix(G, other.G, amount),
            Mix(B, other.B, amount),
            Mix(A, other.A, amount));
    }

    internal SkiaSharp.SKColor ToColor() => new(R, G, B, A);

    private static byte Mix(byte a, byte b, float amount) =>
        (byte)Math.Clamp(MathF.Round(a + (b - a) * amount), 0.0f, 255.0f);

    public bool Equals(UiColor other) => R == other.R && G == other.G && B == other.B && A == other.A;

    public override bool Equals(object? obj) => obj is UiColor other && Equals(other);

    public override int GetHashCode() => (R << 24) | (G << 16) | (B << 8) | A;

    public static bool operator ==(UiColor left, UiColor right) => left.Equals(right);

    public static bool operator !=(UiColor left, UiColor right) => !left.Equals(right);
}
