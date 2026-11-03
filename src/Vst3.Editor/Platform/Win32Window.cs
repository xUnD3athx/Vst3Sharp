#if PLATFORM_WINDOWS
using System.Runtime.InteropServices;

namespace Vst3.Editor.Platform;

/// <summary>
/// Win32 backend. This is the original editor hosting logic moved behind
/// <see cref="IPlatformWindow"/>; message semantics are unchanged.
/// </summary>
internal sealed unsafe class Win32Window : IPlatformWindow
{
    private const int TimerId = 1;

    private static readonly object s_lock = new();
    private static bool s_classRegistered;
    private static nint s_className;
    private static nint s_windowTitle;

    private Action<WindowEvent> _handler = _ => { };
    private nint _hwnd;
    private GCHandle _handle;
    private float _scale = 1.0f;

    public float Scale => _scale;

    public bool IsPlatformTypeSupported(ReadOnlySpan<byte> type) => type.SequenceEqual("HWND"u8);

    public bool Create(nint parent, int width, int height, Action<WindowEvent> handler)
    {
        _handler = handler;
        _hwnd = Win32.CreateWindowExW(
            0, ClassName, s_windowTitle,
            Win32.WS_CHILD | Win32.WS_VISIBLE | Win32.WS_CLIPSIBLINGS | Win32.WS_CLIPCHILDREN,
            0, 0, width, height,
            parent, 0, Win32.GetModuleHandleW(null), null);

        if (_hwnd == 0)
            return false;

        _handle = GCHandle.Alloc(this);
        Win32.SetWindowLongPtrW(_hwnd, Win32.GWLP_USERDATA, GCHandle.ToIntPtr(_handle));

        // The monitor the child lands on decides the scale; the host may override it later.
        float scale = Dpi.Scale(_hwnd);
        if (MathF.Abs(scale - _scale) > 0.001f)
        {
            _scale = scale;
            _handler(new WindowEvent { Kind = WindowEventKind.ScaleChanged, Scale = scale });
        }

        return true;
    }

    public void Resize(int width, int height) =>
        Win32.SetWindowPos(
            _hwnd, 0, 0, 0, width, height,
            Win32.SWP_NOMOVE | Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE);

    public void StartTimer(int intervalMs) => Win32.SetTimer(_hwnd, TimerId, (uint)intervalMs, 0);

    public void StopTimer()
    {
        if (_hwnd != 0)
            Win32.KillTimer(_hwnd, TimerId);
    }

    public void Present(nint bgraPixels, int width, int height)
    {
        if (_hwnd == 0)
            return;

        nint dc = Win32.GetDC(_hwnd);
        if (dc == 0)
            return;

        try
        {
            var info = new Win32.BITMAPINFO();
            info.Header.Size = (uint)sizeof(Win32.BITMAPINFOHEADER);
            info.Header.Width = width;
            info.Header.Height = -height;
            info.Header.Planes = 1;
            info.Header.BitCount = 32;

            Win32.StretchDIBits(
                dc, 0, 0, width, height, 0, 0, width, height,
                (void*)bgraPixels, &info, Win32.DIB_RGB_COLORS, Win32.SRCCOPY);
        }
        finally
        {
            Win32.ReleaseDC(_hwnd, dc);
        }
    }

    public void Destroy()
    {
        if (_hwnd != 0)
        {
            StopTimer();
            Win32.DestroyWindow(_hwnd);
            _hwnd = 0;
        }

        if (_handle.IsAllocated)
            _handle.Free();
    }

    private static nint ClassName
    {
        get
        {
            EnsureWindowClass();
            return s_className;
        }
    }

    private static void EnsureWindowClass()
    {
        lock (s_lock)
        {
            if (s_classRegistered)
                return;

            s_className = Marshal.StringToHGlobalUni("Vst3SharpEditorView");
            s_windowTitle = Marshal.StringToHGlobalUni("Vst3Sharp");

            var windowClass = new Win32.WNDCLASSEXW
            {
                Size = (uint)sizeof(Win32.WNDCLASSEXW),
                WndProc = (nint)(delegate* unmanaged[Stdcall]<nint, uint, nint, nint, nint>)&WndProc,
                Instance = Win32.GetModuleHandleW(null),
                ClassName = s_className,
            };

            Win32.RegisterClassExW(&windowClass);
            s_classRegistered = true;
        }
    }

    [System.Runtime.InteropServices.UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvStdcall) })]
    private static nint WndProc(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        nint userData = Win32.GetWindowLongPtrW(hwnd, Win32.GWLP_USERDATA);
        if (userData != 0)
        {
            var handle = GCHandle.FromIntPtr(userData);
            if (handle.Target is Win32Window window && window.HandleMessage(hwnd, msg, wParam, lParam))
                return 0;
        }

        return Win32.DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    private bool HandleMessage(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        switch (msg)
        {
            case Win32.WM_TIMER:
                Emit(WindowEventKind.Timer);
                return true;

            case Win32.WM_PAINT:
            {
                Win32.PAINTSTRUCT paint;
                Win32.BeginPaint(hwnd, &paint);
                Emit(WindowEventKind.Paint);
                Win32.EndPaint(hwnd, &paint);
                return true;
            }

            case Win32.WM_ERASEBKGND:
                return true;

            case Win32.WM_SIZE:
                _handler(new WindowEvent
                {
                    Kind = WindowEventKind.Resize,
                    Width = (int)(lParam & 0xFFFF),
                    Height = (int)((lParam >> 16) & 0xFFFF),
                });
                return true;

            case Win32.WM_DPICHANGED:
            case Win32.WM_DPICHANGED_AFTERPARENT:
            {
                float scale = Dpi.Scale(hwnd);
                if (MathF.Abs(scale - _scale) > 0.001f)
                {
                    _scale = scale;
                    _handler(new WindowEvent { Kind = WindowEventKind.ScaleChanged, Scale = scale });
                }

                Win32.InvalidateRect(hwnd, null, 0);
                return true;
            }

            case Win32.WM_MOUSEMOVE:
                EmitPointer(WindowEventKind.PointerMove, 0, lParam);
                return true;

            case Win32.WM_LBUTTONDOWN:
                Win32.SetCapture(hwnd);
                EmitPointer(WindowEventKind.PointerDown, 1, lParam);
                return true;

            case Win32.WM_LBUTTONUP:
                Win32.ReleaseCapture();
                EmitPointer(WindowEventKind.PointerUp, 1, lParam);
                return true;

            case Win32.WM_RBUTTONDOWN:
                Win32.SetCapture(hwnd);
                EmitPointer(WindowEventKind.PointerDown, 3, lParam);
                return true;

            case Win32.WM_RBUTTONUP:
                Win32.ReleaseCapture();
                EmitPointer(WindowEventKind.PointerUp, 3, lParam);
                return true;

            case Win32.WM_MBUTTONDOWN:
                Win32.SetCapture(hwnd);
                EmitPointer(WindowEventKind.PointerDown, 2, lParam);
                return true;

            case Win32.WM_MBUTTONUP:
                Win32.ReleaseCapture();
                EmitPointer(WindowEventKind.PointerUp, 2, lParam);
                return true;

            case Win32.WM_MOUSEWHEEL:
            {
                short delta = (short)((wParam >> 16) & 0xFFFF);
                _handler(new WindowEvent
                {
                    Kind = WindowEventKind.Wheel,
                    WheelDelta = delta / 120.0f,
                    Modifiers = CurrentModifiers(),
                });
                return true;
            }

            case Win32.WM_KEYDOWN:
                EmitKey(WindowEventKind.KeyDown, (int)wParam, (lParam & (1 << 30)) != 0);
                return true;

            case Win32.WM_KEYUP:
                EmitKey(WindowEventKind.KeyUp, (int)wParam, false);
                return true;

            case Win32.WM_CHAR:
                _handler(new WindowEvent
                {
                    Kind = WindowEventKind.Text,
                    Character = (char)wParam,
                });
                return true;

            case Win32.WM_SETFOCUS:
                Emit(WindowEventKind.FocusIn);
                return true;

            case Win32.WM_KILLFOCUS:
                Emit(WindowEventKind.FocusOut);
                return true;
        }

        return false;
    }

    private void Emit(WindowEventKind kind) =>
        _handler(new WindowEvent { Kind = kind, Modifiers = CurrentModifiers() });

    private void EmitPointer(WindowEventKind kind, int button, nint lParam)
    {
        _handler(new WindowEvent
        {
            Kind = kind,
            X = (short)(lParam & 0xFFFF),
            Y = (short)((lParam >> 16) & 0xFFFF),
            Button = button,
            Modifiers = CurrentModifiers(),
        });
    }

    private void EmitKey(WindowEventKind kind, int virtualKey, bool repeat) =>
        _handler(new WindowEvent
        {
            Kind = kind,
            KeyCode = virtualKey,
            Key = MapUiKey(virtualKey),
            IsRepeat = repeat,
            Modifiers = CurrentModifiers(),
        });

    private static UiKey MapUiKey(int virtualKey)
    {
        if (virtualKey is >= 0x30 and <= 0x39)
            return (UiKey)((int)UiKey.D0 + (virtualKey - 0x30));
        if (virtualKey is >= 0x41 and <= 0x5A)
            return (UiKey)((int)UiKey.A + (virtualKey - 0x41));

        return virtualKey switch
        {
            0x20 => UiKey.Space,
            0x1B => UiKey.Escape,
            0x0D => UiKey.Enter,
            0x09 => UiKey.Tab,
            0x08 => UiKey.Backspace,
            0x2E => UiKey.Delete,
            0x25 => UiKey.Left,
            0x27 => UiKey.Right,
            0x26 => UiKey.Up,
            0x28 => UiKey.Down,
            0x24 => UiKey.Home,
            0x23 => UiKey.End,
            0x21 => UiKey.PageUp,
            0x22 => UiKey.PageDown,
            _ => UiKey.Unknown,
        };
    }

    private static UiModifiers CurrentModifiers()
    {
        UiModifiers modifiers = UiModifiers.None;
        if ((Win32.GetKeyState(Win32.VK_SHIFT) & 0x8000) != 0)
            modifiers |= UiModifiers.Shift;
        if ((Win32.GetKeyState(Win32.VK_CONTROL) & 0x8000) != 0)
            modifiers |= UiModifiers.Control;
        if ((Win32.GetKeyState(Win32.VK_MENU) & 0x8000) != 0)
            modifiers |= UiModifiers.Alt;
        if ((Win32.GetKeyState(Win32.VK_LWIN) & 0x8000) != 0 || (Win32.GetKeyState(Win32.VK_RWIN) & 0x8000) != 0)
            modifiers |= UiModifiers.Win;

        return modifiers;
    }
}
#endif
