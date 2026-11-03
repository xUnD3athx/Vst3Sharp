#if PLATFORM_LINUX
using System.Runtime.InteropServices;

namespace Vst3.Editor.Platform;

/// <summary>
/// Minimal libX11 binding: only what the editor host needs. All pointers are raw handles;
/// see <see cref="XEventRaw"/> for the union-compatible event buffer.
/// </summary>
internal static unsafe class X11
{
    private const string Lib = "libX11.so.6";

    public const int KeyPress = 2;
    public const int KeyRelease = 3;
    public const int ButtonPress = 4;
    public const int ButtonRelease = 5;
    public const int MotionNotify = 6;
    public const int FocusIn = 9;
    public const int FocusOut = 10;
    public const int Expose = 12;
    public const int DestroyNotify = 17;
    public const int ConfigureNotify = 22;

    /// <summary>RevertToParent: focus returns to the parent window when this one is destroyed.</summary>
    public const int RevertToParent = 2;

    /// <summary>CurrentTime tells the server to use the timestamp of the triggering event.</summary>
    public const ulong CurrentTime = 0;

    public const long KeyPressMask = 1L << 0;
    public const long KeyReleaseMask = 1L << 1;
    public const long ButtonPressMask = 1L << 2;
    public const long ButtonReleaseMask = 1L << 3;
    public const long PointerMotionMask = 1L << 6;
    public const long ExposureMask = 1L << 15;
    public const long StructureNotifyMask = 1L << 17;
    public const long FocusChangeMask = 1L << 21;

    public const int ZPixmap = 2;

    /// <summary>Offsets inside XKeyEvent / XButtonEvent / XMotionEvent (64-bit).</summary>
    public const int OffsetX = 64;
    public const int OffsetY = 68;
    public const int OffsetState = 80;
    public const int OffsetKeyOrButton = 84;

    /// <summary>Offsets inside XConfigureEvent (64-bit).</summary>
    public const int OffsetConfigureWidth = 56;
    public const int OffsetConfigureHeight = 60;

    [DllImport(Lib)] public static extern int XInitThreads();
    [DllImport(Lib)] public static extern nint XOpenDisplay(byte* name);
    [DllImport(Lib)] public static extern int XCloseDisplay(nint display);
    [DllImport(Lib)] public static extern int XDefaultScreen(nint display);
    [DllImport(Lib)] public static extern nint XRootWindow(nint display, int screen);

    [DllImport(Lib)]
    public static extern nint XCreateSimpleWindow(
        nint display, nint parent, int x, int y, uint width, uint height,
        uint borderWidth, ulong border, ulong background);

    [DllImport(Lib)] public static extern int XSelectInput(nint display, nint window, long mask);
    [DllImport(Lib)] public static extern int XMapWindow(nint display, nint window);
    [DllImport(Lib)] public static extern int XDestroyWindow(nint display, nint window);
    [DllImport(Lib)] public static extern int XResizeWindow(nint display, nint window, uint width, uint height);
    [DllImport(Lib)] public static extern int XSetWindowBackground(nint display, nint window, ulong pixel);
    [DllImport(Lib)] public static extern int XClearWindow(nint display, nint window);
    [DllImport(Lib)] public static extern int XFlush(nint display);
    [DllImport(Lib)] public static extern int XSync(nint display, int discard);
    [DllImport(Lib)] public static extern int XPending(nint display);
    [DllImport(Lib)] public static extern int XNextEvent(nint display, XEventRaw* ev);

    [DllImport(Lib)] public static extern nint XCreateGC(nint display, nint drawable, ulong mask, void* values);
    [DllImport(Lib)] public static extern int XFreeGC(nint display, nint gc);

    [DllImport(Lib)]
    public static extern nint XCreateImage(
        nint display, nint visual, uint depth, int format, int offset,
        nint data, uint width, uint height, int bitmapPad, int bytesPerLine);

    [DllImport(Lib)] public static extern int XDestroyImage(nint image);

    [DllImport(Lib)]
    public static extern int XPutImage(
        nint display, nint drawable, nint gc, nint image,
        int srcX, int srcY, int destX, int destY, uint width, uint height);

    [DllImport(Lib)] public static extern ulong XLookupKeysym(XEventRaw* keyEvent, int index);

    /// <summary>
    /// Switches auto-repeat to the detectable flavour: a held key keeps producing KeyPress
    /// without a KeyRelease in between, so tracking which keysyms are down is enough to tell a
    /// repeat from a fresh press.
    /// </summary>
    [DllImport(Lib)] public static extern int XkbSetDetectableAutoRepeat(nint display, int detectable, int* supported);

    [DllImport(Lib)]
    public static extern int XLookupString(
        XEventRaw* keyEvent, byte* buffer, int bufferSize, ulong* keysym, void* composeStatus);

    [DllImport(Lib)] public static extern int XGetWindowAttributes(nint display, nint window, XWindowAttributes* attrs);

    /// <summary>Gives the window keyboard focus; <c>RevertToParent</c> hands it back on close.</summary>
    [DllImport(Lib)] public static extern int XSetInputFocus(nint display, nint window, int revertTo, ulong time);
    [DllImport(Lib)] public static extern int XDisplayWidth(nint display, int screen);
    [DllImport(Lib)] public static extern int XDisplayWidthMM(nint display, int screen);
}

/// <summary>
/// Opaque 192-byte XEvent buffer. Field access goes through explicit offsets because the
/// real type is a union whose member layout differs per event kind.
/// </summary>
[StructLayout(LayoutKind.Sequential, Size = 192)]
internal unsafe struct XEventRaw
{
    public int Type;
    private fixed byte Padding[188];

    /// <summary>Reads an int field at a byte offset from the start of the event.</summary>
    public int Field(int offset) =>
        *(int*)((byte*)System.Runtime.CompilerServices.Unsafe.AsPointer(ref this) + offset);
}

/// <summary>Leading fields of XWindowAttributes, enough to read visual and depth.</summary>
[StructLayout(LayoutKind.Explicit, Size = 400)]
internal struct XWindowAttributes
{
    [FieldOffset(20)] public int Depth;
    [FieldOffset(24)] public nint Visual;
}

/// <summary>Leading fields of XImage; only the data pointer is rewritten at runtime.</summary>
[StructLayout(LayoutKind.Explicit, Size = 136)]
internal struct XImageHead
{
    [FieldOffset(16)] public nint Data;
}
#endif
