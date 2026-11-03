#if PLATFORM_LINUX
using System.Runtime.InteropServices;

namespace Vst3.Editor.Platform;

/// <summary>
/// X11 backend: creates a child window under the host-provided X11 window id, pumps events on a
/// dedicated thread and blits the Skia bitmap with <c>XPutImage</c>.
/// </summary>
/// <remarks>
/// xlib is not thread-safe across connections by default, so <c>XInitThreads</c> runs once and
/// every call is serialised through <see cref="s_lock"/>. The event loop polls with
/// <c>XPending</c> instead of blocking in <c>XNextEvent</c> so the lock is never held while idle.
/// </remarks>
internal sealed unsafe class X11Window : IPlatformWindow
{
    private const ulong BackgroundPixel = 0x1E1E22;

    private static readonly object s_lock = new();
    private static bool s_xInitThreads;

    private Action<WindowEvent> _handler = _ => { };
    private nint _display;
    private nint _window;
    private nint _gc;
    private nint _image;
    private nint _pixels;
    private int _imageWidth;
    private int _imageHeight;
    private int _screen;
    private Thread? _eventThread;
    private volatile bool _running;
    private volatile int _timerIntervalMs;
    private float _scale = 1.0f;
    private readonly List<WindowEvent> _pending = new();

    /// <summary>Keysyms currently held down, used to recognise auto-repeat.</summary>
    private readonly HashSet<int> _keysDown = new();

    public float Scale => _scale;

    public bool IsPlatformTypeSupported(ReadOnlySpan<byte> type) =>
        type.SequenceEqual("X11EmbedWindowID"u8);

    public bool Create(nint parent, int width, int height, Action<WindowEvent> handler)
    {
        _handler = handler;
        int w = Math.Max(1, width);
        int h = Math.Max(1, height);

        lock (s_lock)
        {
            if (!s_xInitThreads)
            {
                X11.XInitThreads();
                s_xInitThreads = true;
            }

            _display = X11.XOpenDisplay(null);
            if (_display == 0)
                return false;

            _screen = X11.XDefaultScreen(_display);
            nint host = parent != 0 ? parent : X11.XRootWindow(_display, _screen);

            _window = X11.XCreateSimpleWindow(
                _display, host, 0, 0, (uint)w, (uint)h, 0, 0, BackgroundPixel);
            if (_window == 0)
            {
                X11.XCloseDisplay(_display);
                _display = 0;
                return false;
            }

            X11.XSelectInput(
                _display, _window,
                X11.KeyPressMask | X11.KeyReleaseMask |
                X11.ButtonPressMask | X11.ButtonReleaseMask |
                X11.PointerMotionMask | X11.ExposureMask |
                X11.StructureNotifyMask | X11.FocusChangeMask);

            X11.XMapWindow(_display, _window);
            X11.XFlush(_display);

            // Without detectable auto-repeat the server emits KeyRelease/KeyPress pairs while a
            // key is held, which would empty _keysDown between repeats and lose the distinction.
            int supported = 0;
            X11.XkbSetDetectableAutoRepeat(_display, 1, &supported);

            _gc = X11.XCreateGC(_display, _window, 0, null);

            float scale = QueryScale();
            if (MathF.Abs(scale - _scale) > 0.001f)
            {
                _scale = scale;
                handler(new WindowEvent { Kind = WindowEventKind.ScaleChanged, Scale = scale });
            }
        }

        _running = true;
        _eventThread = new Thread(EventLoop)
        {
            IsBackground = true,
            Name = "Vst3Sharp.X11Events",
        };
        _eventThread.Start();
        return true;
    }

    public void Resize(int width, int height)
    {
        lock (s_lock)
        {
            if (_display == 0 || _window == 0)
                return;

            X11.XResizeWindow(_display, _window, (uint)Math.Max(1, width), (uint)Math.Max(1, height));
            X11.XFlush(_display);
        }
    }

    public void Present(nint bgraPixels, int width, int height)
    {
        if (bgraPixels == 0 || width <= 0 || height <= 0)
            return;

        lock (s_lock)
        {
            if (_display == 0 || _window == 0 || !EnsureImage(width, height))
                return;

            long size = (long)width * height * 4;
            Buffer.MemoryCopy((void*)bgraPixels, (void*)_pixels, size, size);
            X11.XPutImage(_display, _window, _gc, _image, 0, 0, 0, 0, (uint)width, (uint)height);
            X11.XFlush(_display);
        }
    }

    public void StartTimer(int intervalMs) => _timerIntervalMs = intervalMs;

    public void StopTimer() => _timerIntervalMs = 0;

    public void Destroy()
    {
        _running = false;
        _eventThread?.Join(300);
        _eventThread = null;

        lock (s_lock)
        {
            DestroyImage();

            if (_display != 0)
            {
                if (_gc != 0)
                {
                    X11.XFreeGC(_display, _gc);
                    _gc = 0;
                }

                if (_window != 0)
                {
                    X11.XDestroyWindow(_display, _window);
                    _window = 0;
                }

                X11.XCloseDisplay(_display);
                _display = 0;
            }
        }
    }

    private void EventLoop()
    {
        var ev = stackalloc XEventRaw[1];
        long lastTick = Environment.TickCount64;

        while (_running)
        {
            bool handled = false;
            lock (s_lock)
            {
                if (_display != 0)
                {
                    while (_running && X11.XPending(_display) > 0)
                    {
                        if (X11.XNextEvent(_display, ev) != 0)
                            continue;

                        // Only translate under the lock; UI callbacks run below, unlocked.
                        Dispatch(ev);
                        handled = true;
                    }
                }
            }

            // Deliver outside s_lock: a callback may render and take s_lock again through
            // Present, which would otherwise deadlock against this thread.
            if (_pending.Count > 0)
            {
                for (int i = 0; i < _pending.Count; i++)
                    _handler(_pending[i]);

                _pending.Clear();
            }

            if (!handled)
                Thread.Sleep(4);

            int interval = _timerIntervalMs;
            if (interval > 0)
            {
                long now = Environment.TickCount64;
                if (now - lastTick >= interval)
                {
                    lastTick = now;

                    // Timer ticks run outside the lock already, so they can be delivered directly.
                    _handler(new WindowEvent { Kind = WindowEventKind.Timer });
                }
            }
        }
    }

    private void Dispatch(XEventRaw* ev)
    {
        switch (ev->Type)
        {
            case X11.Expose:
                _pending.Add(new WindowEvent { Kind = WindowEventKind.Paint });
                break;

            case X11.ConfigureNotify:
                _pending.Add(new WindowEvent
                {
                    Kind = WindowEventKind.Resize,
                    Width = ev->Field(X11.OffsetConfigureWidth),
                    Height = ev->Field(X11.OffsetConfigureHeight),
                });
                break;

            case X11.MotionNotify:
                _pending.Add(new WindowEvent
                {
                    Kind = WindowEventKind.PointerMove,
                    X = ev->Field(X11.OffsetX),
                    Y = ev->Field(X11.OffsetY),
                    Modifiers = MapModifiers(ev->Field(X11.OffsetState)),
                });
                break;

            case X11.ButtonPress:
            {
                // X11 routes key events to the focused window, and a plugin child window is not
                // focused just because it was clicked. Claim it on every press so typing reaches
                // the editor the way it does on Windows.
                X11.XSetInputFocus(_display, _window, X11.RevertToParent, X11.CurrentTime);

                // Buttons 4 and 5 are the vertical wheel on legacy X11 input.
                int button = ev->Field(X11.OffsetKeyOrButton);
                if (button is 4 or 5)
                {
                    _pending.Add(new WindowEvent
                    {
                        Kind = WindowEventKind.Wheel,
                        WheelDelta = button == 4 ? 1.0f : -1.0f,
                        Modifiers = MapModifiers(ev->Field(X11.OffsetState)),
                    });
                    break;
                }

                _pending.Add(new WindowEvent
                {
                    Kind = WindowEventKind.PointerDown,
                    X = ev->Field(X11.OffsetX),
                    Y = ev->Field(X11.OffsetY),
                    Button = button is 1 or 2 or 3 ? button : 0,
                    Modifiers = MapModifiers(ev->Field(X11.OffsetState)),
                });
                break;
            }

            case X11.ButtonRelease:
                _pending.Add(new WindowEvent
                {
                    Kind = WindowEventKind.PointerUp,
                    X = ev->Field(X11.OffsetX),
                    Y = ev->Field(X11.OffsetY),
                    Button = ev->Field(X11.OffsetKeyOrButton) is 1 or 2 or 3
                        ? ev->Field(X11.OffsetKeyOrButton)
                        : 0,
                    Modifiers = MapModifiers(ev->Field(X11.OffsetState)),
                });
                break;

            case X11.KeyPress:
            case X11.KeyRelease:
            {
                UiModifiers modifiers = MapModifiers(ev->Field(X11.OffsetState));
                if (ev->Type == X11.KeyPress)
                    EmitText(ev);

                ulong keysym = X11.XLookupKeysym(ev, 0);
                int key = (int)keysym;

                // KeyPress for a keysym that is already down means the server is repeating it,
                // not that the user pressed it again.
                bool repeat = ev->Type == X11.KeyPress && !_keysDown.Add(key);
                if (ev->Type == X11.KeyRelease)
                    _keysDown.Remove(key);

                _pending.Add(new WindowEvent
                {
                    Kind = ev->Type == X11.KeyPress ? WindowEventKind.KeyDown : WindowEventKind.KeyUp,
                    KeyCode = key,
                    Key = MapKeysym(key),
                    IsRepeat = repeat,
                    Modifiers = modifiers,
                });
                break;
            }

            case X11.FocusIn:
                _pending.Add(new WindowEvent { Kind = WindowEventKind.FocusIn });
                break;

            case X11.FocusOut:
                // No KeyRelease arrives for keys held when focus leaves, so drop the state here.
                _keysDown.Clear();
                _pending.Add(new WindowEvent { Kind = WindowEventKind.FocusOut });
                break;
        }
    }

    private void EmitText(XEventRaw* ev)
    {
        byte* buffer = stackalloc byte[8];
        ulong keysym;
        int length = X11.XLookupString(ev, buffer, 8, &keysym, null);
        if (length <= 0)
            return;

        for (int i = 0; i < length; i++)
        {
            char c = (char)buffer[i];
            if (c < 32 || c == 127)
                continue;

            _pending.Add(new WindowEvent { Kind = WindowEventKind.Text, Character = c });
        }
    }

    private static UiModifiers MapModifiers(int state)
    {
        UiModifiers modifiers = UiModifiers.None;
        if ((state & 0x01) != 0)
            modifiers |= UiModifiers.Shift;
        if ((state & 0x04) != 0)
            modifiers |= UiModifiers.Control;
        if ((state & 0x08) != 0)
            modifiers |= UiModifiers.Alt;
        if ((state & 0x40) != 0)
            modifiers |= UiModifiers.Win;

        return modifiers;
    }

    /// <summary>Maps an X11 keysym to the framework's key enum.</summary>
    private static UiKey MapKeysym(int keysym)
    {
        if (keysym is >= 0x61 and <= 0x7a)
            return (UiKey)((int)UiKey.A + (keysym - 0x61));
        if (keysym is >= 0x41 and <= 0x5a)
            return (UiKey)((int)UiKey.A + (keysym - 0x41));
        if (keysym is >= 0x30 and <= 0x39)
            return (UiKey)((int)UiKey.D0 + (keysym - 0x30));

        return keysym switch
        {
            0x20 => UiKey.Space,
            0xff1b => UiKey.Escape,
            0xff0d => UiKey.Enter,
            0xff09 => UiKey.Tab,
            0xff08 => UiKey.Backspace,
            0xffff => UiKey.Delete,
            0xff51 => UiKey.Left,
            0xff53 => UiKey.Right,
            0xff52 => UiKey.Up,
            0xff54 => UiKey.Down,
            0xff50 => UiKey.Home,
            0xff57 => UiKey.End,
            0xff55 => UiKey.PageUp,
            0xff56 => UiKey.PageDown,
            _ => UiKey.Unknown,
        };
    }

    private float QueryScale()
    {
        if (_display == 0)
            return 1.0f;

        int width = X11.XDisplayWidth(_display, _screen);
        int widthMm = X11.XDisplayWidthMM(_display, _screen);
        if (width <= 0 || widthMm <= 0)
            return 1.0f;

        float dpi = width * 25.4f / widthMm;
        return dpi is < 48 or > 480 ? 1.0f : dpi / 96.0f;
    }

    private bool EnsureImage(int width, int height)
    {
        if (_image != 0 && _imageWidth == width && _imageHeight == height)
            return true;

        DestroyImage();

        XWindowAttributes attributes;
        if (X11.XGetWindowAttributes(_display, _window, &attributes) == 0)
            return false;

        _pixels = Marshal.AllocHGlobal(width * height * 4);
        _image = X11.XCreateImage(
            _display, attributes.Visual, (uint)attributes.Depth, X11.ZPixmap, 0,
            _pixels, (uint)width, (uint)height, 32, 0);

        if (_image == 0)
        {
            Marshal.FreeHGlobal(_pixels);
            _pixels = 0;
            return false;
        }

        _imageWidth = width;
        _imageHeight = height;
        return true;
    }

    private void DestroyImage()
    {
        if (_image != 0)
        {
            // The pixel buffer is ours; clear the pointer so XDestroyImage does not free it.
            ((XImageHead*)_image)->Data = 0;
            X11.XDestroyImage(_image);
            _image = 0;
        }

        if (_pixels != 0)
        {
            Marshal.FreeHGlobal(_pixels);
            _pixels = 0;
        }

        _imageWidth = 0;
        _imageHeight = 0;
    }
}
#endif
