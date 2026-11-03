using System;
using SkiaSharp;

namespace Vst3.Editor;

/// <summary>
/// Two-stop gradient, in the same logical units as everything else on <see cref="UiCanvas"/>.
/// Value-typed and comparable so the canvas can cache the matching <see cref="SKShader"/> instead
/// of rebuilding it on every frame.
/// </summary>
public readonly struct UiGradient : IEquatable<UiGradient>
{
    private enum GradientKind : byte
    {
        None = 0,
        Linear = 1,
        Radial = 2,
        Sweep = 3,
    }

    private readonly GradientKind _kind;
    private readonly SKPoint _start;
    private readonly SKPoint _end;
    private readonly float _radius;
    private readonly UiColor _from;
    private readonly UiColor _to;
    private readonly SKShaderTileMode _tile;

    private UiGradient(
        GradientKind kind,
        SKPoint start,
        SKPoint end,
        float radius,
        UiColor from,
        UiColor to,
        SKShaderTileMode tile)
    {
        _kind = kind;
        _start = start;
        _end = end;
        _radius = radius;
        _from = from;
        _to = to;
        _tile = tile;
    }

    /// <summary>Gradient along the line from (x0,y0) to (x1,y1).</summary>
    public static UiGradient Linear(
        float x0,
        float y0,
        float x1,
        float y1,
        UiColor from,
        UiColor to,
        SKShaderTileMode tile = SKShaderTileMode.Clamp) =>
        new(GradientKind.Linear, new SKPoint(x0, y0), new SKPoint(x1, y1), 0.0f, from, to, tile);

    /// <summary>Top-to-bottom gradient across a rectangle.</summary>
    public static UiGradient Vertical(float x, float y, float width, float height, UiColor top, UiColor bottom) =>
        Linear(x, y, x, y + height, top, bottom);

    /// <summary>Left-to-right gradient across a rectangle.</summary>
    public static UiGradient Horizontal(float x, float y, float width, float height, UiColor left, UiColor right) =>
        Linear(x, y, x + width, y, left, right);

    /// <summary>Radial gradient fading from the centre outwards.</summary>
    public static UiGradient Radial(
        float centerX,
        float centerY,
        float radius,
        UiColor inner,
        UiColor outer,
        SKShaderTileMode tile = SKShaderTileMode.Clamp) =>
        new(GradientKind.Radial, new SKPoint(centerX, centerY), new SKPoint(centerX, centerY), radius, inner, outer, tile);

    /// <summary>Sweep gradient around a centre point, useful for level rings.</summary>
    public static UiGradient Sweep(float centerX, float centerY, UiColor from, UiColor to) =>
        new(GradientKind.Sweep, new SKPoint(centerX, centerY), new SKPoint(centerX, centerY), 0.0f, from, to, SKShaderTileMode.Clamp);

    internal bool IsValid => _kind != GradientKind.None;

    internal SKShader CreateShader()
    {
        // A default-constructed gradient paints nothing instead of throwing mid-frame.
        if (_kind == GradientKind.None)
            return SKShader.CreateColor(SKColors.Transparent);

        SKColor[] colors = [_from.ToColor(), _to.ToColor()];

        return _kind switch
        {
            GradientKind.Linear => SKShader.CreateLinearGradient(_start, _end, colors, null, _tile),
            GradientKind.Radial => SKShader.CreateRadialGradient(_start, _radius, colors, null, _tile),
            _ => SKShader.CreateSweepGradient(_start, colors, null),
        };
    }

    public bool Equals(UiGradient other) =>
        _kind == other._kind &&
        _start == other._start &&
        _end == other._end &&
        _radius.Equals(other._radius) &&
        _from.Equals(other._from) &&
        _to.Equals(other._to) &&
        _tile == other._tile;

    public override bool Equals(object? obj) => obj is UiGradient other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(
        (byte)_kind, _start, _end, _radius, _from, HashCode.Combine(_to, _tile));

    public static bool operator ==(UiGradient left, UiGradient right) => left.Equals(right);

    public static bool operator !=(UiGradient left, UiGradient right) => !left.Equals(right);
}
