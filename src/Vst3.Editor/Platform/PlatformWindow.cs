namespace Vst3.Editor.Platform;

/// <summary>
/// Window events normalised across platforms: Win32 messages and X11 events both land here,
/// so <see cref="PlugView"/> never touches a platform API directly.
/// </summary>
internal enum WindowEventKind
{
    Paint,
    Resize,
    Timer,
    PointerMove,
    PointerDown,
    PointerUp,
    Wheel,
    KeyDown,
    KeyUp,
    Text,
    FocusIn,
    FocusOut,
    ScaleChanged,
}

/// <summary>
/// A single platform event. Only the fields relevant to <see cref="Kind"/> are meaningful;
/// coordinates are in physical window pixels.
/// </summary>
internal struct WindowEvent
{
    public WindowEventKind Kind;

    /// <summary>Pointer position in physical pixels.</summary>
    public float X;

    public float Y;

    /// <summary>1 = left, 2 = middle, 3 = right; matches <see cref="UiMouseButton"/>.</summary>
    public int Button;

    /// <summary>Wheel steps, one notch up = 1.</summary>
    public float WheelDelta;

    /// <summary>Raw platform key code (Win32 virtual key, X11 keysym).</summary>
    public int KeyCode;

    /// <summary>Normalised key, already mapped from the platform code.</summary>
    public UiKey Key;

    public char Character;

    public bool IsRepeat;

    public UiModifiers Modifiers;

    public int Width;

    public int Height;

    /// <summary>Physical pixels per logical unit, for <see cref="WindowEventKind.ScaleChanged"/>.</summary>
    public float Scale;
}

/// <summary>
/// A native child window that hosts the editor. Implemented per platform; the editor core only
/// sees this interface.
/// </summary>
internal interface IPlatformWindow
{
    /// <summary>Current physical-per-logical scale factor of the window.</summary>
    float Scale { get; }

    /// <summary>VST3 platform type string ("HWND" on Windows, "X11EmbedWindowID" on Linux).</summary>
    bool IsPlatformTypeSupported(ReadOnlySpan<byte> type);

    /// <summary>Creates the child window under <paramref name="parent"/> and starts delivering events.</summary>
    bool Create(nint parent, int width, int height, Action<WindowEvent> handler);

    /// <summary>Resizes the native window, e.g. after a host-driven content scale change.</summary>
    void Resize(int width, int height);

    /// <summary>Presents a BGRA8888 bitmap of the given size.</summary>
    void Present(nint bgraPixels, int width, int height);

    /// <summary>Starts a repeating redraw timer.</summary>
    void StartTimer(int intervalMs);

    void StopTimer();

    /// <summary>Destroys the native window and stops the event source.</summary>
    void Destroy();
}
