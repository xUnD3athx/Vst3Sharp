using System.Buffers.Binary;
using SkiaSharp;

namespace Vst3.Editor;

/// <summary>Glyph coverage requested for the editor font.</summary>
public enum EditorGlyphRange
{
    Default,
    Latin,
    Greek,
    Cyrillic,
    ChineseSimplified,
    ChineseFull,
    Japanese,
    Korean,
    Thai,
    Vietnamese,
}

/// <summary>
/// Process-wide TrueType/OpenType font selection for plugin editors.
/// Set this before the first editor is opened. By default the fonts bundled in
/// <c>Fonts/</c> next to the plugin module are used; a missing or invalid file falls back
/// to the system font. Relative paths resolve against the plugin module directory.
/// </summary>
public static class EditorFont
{
    /// <summary>Environment overrides used by the offline editor test.</summary>
    private const string FontPathVariable = "VST3SHARP_FONT";

    private const string FontRangeVariable = "VST3SHARP_FONT_RANGE";

    private const string FontFolderName = "Fonts";

    private const string BundledUiFont = "NotoSans-Regular.ttf";

    private const string BundledCjkFont = "NotoSansSC-Regular.ttf";

    public const float DefaultPixelSize = 16.0f;

    /// <summary>Path to a .ttf, .otf or .ttc file, absolute or relative to the plugin module.</summary>
    public static string? FilePath { get; set; }

    /// <summary>Face index inside a .ttc collection; 0 for single-face fonts.</summary>
    public static int FaceIndex { get; set; }

    /// <summary>Font size in logical (device-independent) pixels; the canvas applies the DPI factor.</summary>
    public static float PixelSize { get; set; } = DefaultPixelSize;

    /// <summary>
    /// Requested glyph coverage. Skia renders glyphs on demand instead of baking an atlas, so this
    /// only decides which bundled face is picked: a CJK range selects Noto Sans SC, which also
    /// covers Latin.
    /// </summary>
    public static EditorGlyphRange GlyphRange { get; set; } = EditorGlyphRange.Default;

    /// <summary>
    /// Use the bundled Noto Sans/Noto Sans SC files when <see cref="FilePath"/> is not set.
    /// Disable to fall back to the system font.
    /// </summary>
    public static bool UseBundledFont { get; set; } = true;

    /// <summary>Selects a font file and resets the other options to the supplied values.</summary>
    public static void UseFile(
        string path,
        float pixelSize = DefaultPixelSize,
        EditorGlyphRange glyphRange = EditorGlyphRange.Default,
        int faceIndex = 0)
    {
        FilePath = path;
        PixelSize = pixelSize;
        GlyphRange = glyphRange;
        FaceIndex = faceIndex;
    }

    /// <summary>Restores the default configuration: bundled fonts, 16 px, default range.</summary>
    public static void Reset()
    {
        FilePath = null;
        FaceIndex = 0;
        PixelSize = DefaultPixelSize;
        GlyphRange = EditorGlyphRange.Default;
        UseBundledFont = true;
    }

    /// <summary>
    /// Resolves the face to render with: configured file, then the bundled face for the requested
    /// range, then the system default. <paramref name="owned"/> reports whether the caller must
    /// dispose the result.
    /// </summary>
    internal static SKTypeface LoadTypeface(out bool owned)
    {
        SKTypeface? typeface = TryLoad(ResolveConfiguredPath(), Math.Max(0, FaceIndex), out owned);
        if (typeface != null)
            return typeface;

        EditorGlyphRange range = ResolveGlyphRange();
        string? bundled = UseBundledFont
            ? FindBundledFont(IsCjkRange(range) ? BundledCjkFont : BundledUiFont)
            : null;

        typeface = TryLoad(bundled, 0, out owned);
        if (typeface != null)
            return typeface;

        owned = false;
        return SKTypeface.Default;
    }

    private static SKTypeface? TryLoad(string? path, int faceIndex, out bool owned)
    {
        owned = false;
        if (path is null || !LooksLikeFontFile(path))
            return null;

        try
        {
            SKTypeface? typeface = SKTypeface.FromFile(path, faceIndex);
            if (typeface is null)
                return null;

            owned = true;
            return typeface;
        }
        catch
        {
            return null;
        }
    }

    private static bool IsCjkRange(EditorGlyphRange range) => range is
        EditorGlyphRange.ChineseSimplified or
        EditorGlyphRange.ChineseFull or
        EditorGlyphRange.Japanese or
        EditorGlyphRange.Korean;

    private static EditorGlyphRange ResolveGlyphRange()
    {
        string? name = Environment.GetEnvironmentVariable(FontRangeVariable);
        return !string.IsNullOrWhiteSpace(name) &&
               Enum.TryParse(name, ignoreCase: true, out EditorGlyphRange range)
            ? range
            : GlyphRange;
    }

    private static string? ResolveConfiguredPath()
    {
        string? path = FilePath;
        if (string.IsNullOrWhiteSpace(path))
            path = Environment.GetEnvironmentVariable(FontPathVariable);

        return string.IsNullOrWhiteSpace(path) ? null : ResolvePath(path);
    }

    private static string? FindBundledFont(string fileName)
    {
        string? directory = NativeLibraryBootstrap.ModuleDirectory;
        if (directory is null)
            return null;

        string path = Path.Combine(directory, FontFolderName, fileName);
        return LooksLikeFontFile(path) ? path : null;
    }

    private static string? ResolvePath(string path)
    {
        if (Path.IsPathRooted(path))
            return path;

        string? directory = NativeLibraryBootstrap.ModuleDirectory;
        return directory is null ? null : Path.Combine(directory, path);
    }

    /// <summary>
    /// Skia parses the container itself; check the header first so an unsupported file falls back
    /// to the system font instead of reaching the parser.
    /// </summary>
    private static bool LooksLikeFontFile(string path)
    {
        string extension = Path.GetExtension(path);
        if (!extension.Equals(".ttf", StringComparison.OrdinalIgnoreCase) &&
            !extension.Equals(".otf", StringComparison.OrdinalIgnoreCase) &&
            !extension.Equals(".ttc", StringComparison.OrdinalIgnoreCase))
            return false;

        try
        {
            using FileStream stream = File.OpenRead(path);
            Span<byte> header = stackalloc byte[4];
            if (stream.Read(header) != header.Length)
                return false;

            uint tag = BinaryPrimitives.ReadUInt32BigEndian(header);
            return tag is 0x00010000    // TrueType outlines
                or 0x4F54544F           // "OTTO", PostScript outlines
                or 0x74727565           // "true"
                or 0x74746366;          // "ttcf", collection
        }
        catch
        {
            return false;
        }
    }
}
