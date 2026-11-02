using System;
using System.Numerics;
using ImGuiNET;

namespace Vst3.Editor;

/// <summary>
/// Thin drawing surface over ImGui's draw list. Valid only inside <see cref="EditorView.OnRender"/>.
/// All coordinates and sizes are logical (device-independent) units; the canvas converts them to
/// physical pixels with the editor's DPI/zoom factor.
/// </summary>
public readonly unsafe ref struct UiCanvas
{
    private readonly ImDrawListPtr _drawList;
    private readonly float _scale;

    internal UiCanvas(ImDrawListPtr drawList, float width, float height, float scale)
    {
        _drawList = drawList;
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

    public void Rect(float x, float y, float width, float height, UiColor color) =>
        _drawList.AddRectFilled(Point(x, y), Point(x + width, y + height), color.ToPacked());

    public void RoundRect(float x, float y, float width, float height, float radius, UiColor color) =>
        _drawList.AddRectFilled(
            Point(x, y), Point(x + width, y + height), color.ToPacked(), radius * _scale);

    public void RectOutline(
        float x,
        float y,
        float width,
        float height,
        UiColor color,
        float thickness = 1.0f,
        float radius = 0.0f) =>
        _drawList.AddRect(
            Point(x, y),
            Point(x + width, y + height),
            color.ToPacked(),
            MathF.Max(0.0f, radius * _scale),
            ImDrawFlags.None,
            thickness * _scale);

    public void Circle(float centerX, float centerY, float radius, UiColor color, bool filled = true)
    {
        var center = Point(centerX, centerY);
        float scaledRadius = radius * _scale;
        if (filled)
            _drawList.AddCircleFilled(center, scaledRadius, color.ToPacked());
        else
            _drawList.AddCircle(center, scaledRadius, color.ToPacked());
    }

    public void Line(float x1, float y1, float x2, float y2, UiColor color, float thickness = 1.0f) =>
        _drawList.AddLine(Point(x1, y1), Point(x2, y2), color.ToPacked(), thickness * _scale);

    /// <param name="size">Logical font size; 0 uses the configured editor font size.</param>
    public void Text(float x, float y, string text, UiColor color, float size = 0.0f)
    {
        ImFontPtr font = ImGui.GetFont();
        float fontSize = size > 0.0f ? size * _scale : ImGui.GetFontSize();
        _drawList.AddText(font, fontSize, Point(x, y), color.ToPacked(), text);
    }

    /// <returns>Logical size of the text, independent of the current scale.</returns>
    public Vector2 MeasureText(string text, float size = 0.0f)
    {
        ImFontPtr font = ImGui.GetFont();
        float fontSize = size > 0.0f ? size * _scale : ImGui.GetFontSize();
        return font.CalcTextSizeA(fontSize, float.MaxValue, 0.0f, text) / _scale;
    }

    public void PushClip(float x, float y, float width, float height) =>
        _drawList.PushClipRect(Point(x, y), Point(x + width, y + height), true);

    public void PopClip() => _drawList.PopClipRect();

    private Vector2 Point(float x, float y) => new(x * _scale, y * _scale);
}
