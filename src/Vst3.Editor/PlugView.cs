using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Vst3.Editor.Platform;
using Vst3.Interop;
using Vst3.Plugin;

namespace Vst3.Editor;

/// <summary>
/// Native <c>IPlugView</c> implementation. Window creation, event delivery and bitmap
/// presentation are delegated to an <see cref="IPlatformWindow"/> so the same view works on
/// Windows (child HWND) and Linux (X11 embed window).
/// </summary>
internal unsafe sealed class PlugView : ComObject
{
    private const int VtableSlots = 15;
    private const float MinScale = 0.25f;
    private const float MaxScale = 8.0f;

    /// <summary>Debug override for snapshots: forces the DPI factor before the host reports one.</summary>
    private static readonly float s_forcedScale = ReadForcedScale();

    private static nint* s_vtable;
    private static nint* s_scaleVTable;
    private static readonly object s_lock = new();

    private readonly PluginViewContext _context;
    private readonly EditorView _editorView;
    private readonly IPlatformWindow _platform;
    private readonly int _logicalWidth;
    private readonly int _logicalHeight;
    private readonly object _renderLock = new();

    private float _scale;
    private float _hostScale;
    private int _width;
    private int _height;
    private nint _frame;
    private SkiaRenderer? _renderer;
    private string? _snapshotPath;
    private bool _snapshotTaken;
    private bool _attached;

    private UiInput Input => _editorView.Input;

    static PlugView()
    {
        NativeLibraryBootstrap.Ensure();

        s_vtable = BuildVtable(new nint[]
        {
            (nint)(delegate* unmanaged[Stdcall]<void*, Guid*, void**, int>)&QueryInterface,
            (nint)(delegate* unmanaged[Stdcall]<void*, uint>)&AddRef,
            (nint)(delegate* unmanaged[Stdcall]<void*, uint>)&Release,
            (nint)(delegate* unmanaged[Stdcall]<void*, byte*, int>)&IsPlatformTypeSupported,
            (nint)(delegate* unmanaged[Stdcall]<void*, void*, byte*, int>)&Attached,
            (nint)(delegate* unmanaged[Stdcall]<void*, int>)&Removed,
            (nint)(delegate* unmanaged[Stdcall]<void*, float, int>)&OnWheel,
            (nint)(delegate* unmanaged[Stdcall]<void*, char, short, short, int>)&OnKeyDown,
            (nint)(delegate* unmanaged[Stdcall]<void*, char, short, short, int>)&OnKeyUp,
            (nint)(delegate* unmanaged[Stdcall]<void*, ViewRect*, int>)&GetSize,
            (nint)(delegate* unmanaged[Stdcall]<void*, ViewRect*, int>)&OnSize,
            (nint)(delegate* unmanaged[Stdcall]<void*, byte, int>)&OnFocus,
            (nint)(delegate* unmanaged[Stdcall]<void*, void*, int>)&SetFrame,
            (nint)(delegate* unmanaged[Stdcall]<void*, int>)&CanResize,
            (nint)(delegate* unmanaged[Stdcall]<void*, ViewRect*, int>)&CheckSizeConstraint,
        });

        // IPlugViewContentScaleSupport is a separate view: hosts reach it with queryInterface.
        s_scaleVTable = BuildVtable(new nint[]
        {
            (nint)(delegate* unmanaged[Stdcall]<void*, Guid*, void**, int>)&QueryInterface,
            (nint)(delegate* unmanaged[Stdcall]<void*, uint>)&AddRef,
            (nint)(delegate* unmanaged[Stdcall]<void*, uint>)&Release,
            (nint)(delegate* unmanaged[Stdcall]<void*, float, int>)&SetContentScaleFactor,
        });
    }

    private PlugView(PluginViewContext context, EditorView editorView)
    {
        _context = context;
        _editorView = editorView;
        _platform = CreatePlatformWindow();
        _logicalWidth = Math.Max(1, context.Width);
        _logicalHeight = Math.Max(1, context.Height);

        // The real factor arrives from the platform window once it exists (DPI query or the
        // host's setContentScaleFactor); until then assume 1:1.
        _scale = s_forcedScale > 0.0f ? s_forcedScale : 1.0f;
        _width = ToPixels(_logicalWidth);
        _height = ToPixels(_logicalHeight);
        Initialize(new nint[] { (nint)s_vtable, (nint)s_scaleVTable });
    }

    private static IPlatformWindow CreatePlatformWindow()
    {
#if PLATFORM_WINDOWS
        return new Win32Window();
#elif PLATFORM_LINUX
        return new X11Window();
#else
        return OperatingSystem.IsWindows()
            ? (IPlatformWindow)new Win32Window()
            : new X11Window();
#endif
    }

    public static nint Create(PluginViewContext context, EditorView editorView) =>
        (nint)new PlugView(context, editorView).View(0);

    private static nint* BuildVtable(nint[] entries)
    {
        nint* vtable = (nint*)NativeMemory.Alloc((nuint)entries.Length, (nuint)sizeof(nint));
        for (int i = 0; i < entries.Length; i++)
            vtable[i] = entries[i];

        return vtable;
    }

    public override bool TryGetView(Guid iid, out void* view)
    {
        if (iid == IIds.FUnknown || iid == IIds.IPlugView)
        {
            view = View(0);
            return true;
        }

        if (iid == IIds.IPlugViewContentScaleSupport)
        {
            view = View(1);
            return true;
        }

        view = null;
        return false;
    }

    // ----- FUnknown -----

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    private static int QueryInterface(void* self, Guid* iid, void** obj)
    {
        if (iid == null || obj == null)
            return Result.InvalidArgument;

        *obj = null;
        var instance = Self<PlugView>(self);
        if (!instance.TryGetView(*iid, out void* view))
            return Result.NoInterface;

        instance.AddRefCore();
        *obj = view;
        return Result.Ok;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    private static uint AddRef(void* self) => Self<PlugView>(self).AddRefCore();

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    private static uint Release(void* self) => Self<PlugView>(self).ReleaseCore();

    // ----- IPlugView -----

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    private static int IsPlatformTypeSupported(void* self, byte* type)
    {
        if (type == null)
            return Result.False;

        var view = Self<PlugView>(self);
        return view._platform.IsPlatformTypeSupported(
            MemoryMarshal.CreateReadOnlySpanFromNullTerminated(type))
            ? Result.Ok
            : Result.False;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    private static int Attached(void* self, void* parent, byte* type)
    {
        var view = Self<PlugView>(self);
        if (parent == null || type == null || !view._platform.IsPlatformTypeSupported(
                MemoryMarshal.CreateReadOnlySpanFromNullTerminated(type)))
        {
            return Result.InvalidArgument;
        }

        if (view._attached)
            return Result.Ok;

        if (!view._platform.Create((nint)parent, view._width, view._height, view.OnPlatformEvent))
            return Result.False;

        view._attached = true;
        view.UpdateScaleFromPlatform();
        view.CreateRenderer();
        view._editorView.Attach(view._context, view.LogicalWidth, view.LogicalHeight);
        view._platform.StartTimer(16);
        view.Render();
        return Result.Ok;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    private static int Removed(void* self)
    {
        var view = Self<PlugView>(self);
        view._editorView.Detach();
        view._platform.StopTimer();
        view._platform.Destroy();
        view._attached = false;

        lock (view._renderLock)
        {
            view._renderer?.Dispose();
            view._renderer = null;
        }

        return Result.Ok;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    private static int OnWheel(void* self, float distance)
    {
        // Pointer-driven wheel input arrives through the platform window; hosts that forward it
        // here are already covered, so there is nothing left to translate.
        return Result.Ok;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    private static int OnKeyDown(void* self, char key, short keyCode, short modifiers) => Result.False;

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    private static int OnKeyUp(void* self, char key, short keyCode, short modifiers) => Result.False;

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    private static int GetSize(void* self, ViewRect* size)
    {
        if (size == null)
            return Result.InvalidArgument;

        var view = Self<PlugView>(self);
        size->Left = 0;
        size->Top = 0;
        size->Right = view._width;
        size->Bottom = view._height;
        return Result.Ok;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    private static int OnSize(void* self, ViewRect* newSize)
    {
        if (newSize == null)
            return Result.InvalidArgument;

        var view = Self<PlugView>(self);
        int width = newSize->Right - newSize->Left;
        int height = newSize->Bottom - newSize->Top;
        if (width <= 0 || height <= 0)
            return Result.InvalidArgument;

        view.ApplySize(width, height);
        return Result.Ok;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    private static int OnFocus(void* self, byte state) => Result.Ok;

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    private static int SetFrame(void* self, void* frame)
    {
        Self<PlugView>(self)._frame = (nint)frame;
        return Result.Ok;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    private static int CanResize(void* self) => Result.False;

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    private static int CheckSizeConstraint(void* self, ViewRect* rect) => Result.Ok;

    // ----- IPlugViewContentScaleSupport -----

    /// <summary>
    /// Host-driven content scaling (pluginterfaces/gui/iplugviewcontentscalesupport.h).
    /// Returning <see cref="Result.Ok"/> (kResultTrue) accepts the factor; the view then
    /// requests the scaled size from the host through IPlugFrame::resizeView.
    /// </summary>
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    private static int SetContentScaleFactor(void* self, float factor)
    {
        if (!(factor >= MinScale) || !(factor <= MaxScale))
            return Result.InvalidArgument;

        var view = Self<PlugView>(self);
        view._hostScale = factor;
        view.ApplyScale(factor, notifyHost: true);
        return Result.Ok;
    }

    // ----- platform events -----

    private void OnPlatformEvent(WindowEvent e)
    {
        switch (e.Kind)
        {
            case WindowEventKind.Paint:
            case WindowEventKind.Timer:
                Render();
                break;

            case WindowEventKind.Resize:
                if (e.Width > 0 && e.Height > 0)
                    ApplySize(e.Width, e.Height);
                break;

            case WindowEventKind.ScaleChanged:
                if (_hostScale <= 0.0f && s_forcedScale <= 0.0f)
                    ApplyScale(e.Scale, notifyHost: false);
                break;

            case WindowEventKind.PointerMove:
                DispatchPointer(UiPointerAction.Move, UiMouseButton.None, e);
                break;

            case WindowEventKind.PointerDown:
                DispatchPointer(UiPointerAction.Down, ToButton(e.Button), e);
                break;

            case WindowEventKind.PointerUp:
                DispatchPointer(UiPointerAction.Up, ToButton(e.Button), e);
                break;

            case WindowEventKind.Wheel:
            {
                float x = e.X > 0.0f || e.Y > 0.0f ? e.X / _scale : Input.MouseX;
                float y = e.X > 0.0f || e.Y > 0.0f ? e.Y / _scale : Input.MouseY;
                Input.SetPointer(x, y);
                Input.SetModifiers(e.Modifiers);
                Input.SetWheel(e.WheelDelta);
                var wheel = new UiWheelEvent(x, y, e.WheelDelta, e.Modifiers);
                _editorView.OnWheel(in wheel);
                break;
            }

            case WindowEventKind.KeyDown:
                Input.SetModifiers(e.Modifiers);
                _editorView.OnKey(new UiKeyEvent(e.Key, e.KeyCode, true, e.IsRepeat, e.Modifiers));
                break;

            case WindowEventKind.KeyUp:
                Input.SetModifiers(e.Modifiers);
                _editorView.OnKey(new UiKeyEvent(e.Key, e.KeyCode, false, false, e.Modifiers));
                break;

            case WindowEventKind.Text:
                if (e.Character >= 32 && e.Character != 127)
                    _editorView.OnText(e.Character);
                break;

            case WindowEventKind.FocusIn:
                _editorView.OnFocusChanged(true);
                break;

            case WindowEventKind.FocusOut:
                _editorView.OnFocusChanged(false);
                break;
        }
    }

    private void ApplySize(int width, int height)
    {
        _width = width;
        _height = height;

        lock (_renderLock)
            _renderer?.Resize(width, height);

        _editorView.Resize(ToLogical(width), ToLogical(height));
    }

    private void DispatchPointer(UiPointerAction action, UiMouseButton button, WindowEvent e)
    {
        // Platform coordinates are physical pixels; author views work in logical units.
        float x = e.X / _scale;
        float y = e.Y / _scale;
        Input.SetPointer(x, y);
        Input.SetModifiers(e.Modifiers);

        if (button != UiMouseButton.None)
            Input.SetButton(button, action == UiPointerAction.Down);

        var pointer = new UiPointerEvent(action, button, x, y, e.Modifiers);
        switch (action)
        {
            case UiPointerAction.Down:
                _editorView.OnPointerDown(in pointer);
                break;
            case UiPointerAction.Up:
                _editorView.OnPointerUp(in pointer);
                break;
            default:
                _editorView.OnPointerMove(in pointer);
                break;
        }
    }

    private static UiMouseButton ToButton(int button) => button switch
    {
        1 => UiMouseButton.Left,
        2 => UiMouseButton.Middle,
        3 => UiMouseButton.Right,
        _ => UiMouseButton.None,
    };

    // ----- scaling -----

    private int LogicalWidth => ToLogical(_width);

    private int LogicalHeight => ToLogical(_height);

    private int ToPixels(int logical) => Math.Max(1, (int)MathF.Round(logical * _scale));

    private int ToLogical(int pixels) => Math.Max(1, (int)MathF.Round(pixels / _scale));

    private void UpdateScaleFromPlatform()
    {
        if (_hostScale > 0.0f || s_forcedScale > 0.0f)
            return;

        ApplyScale(_platform.Scale, notifyHost: false);
    }

    /// <summary>
    /// Applies a new physical-per-logical factor. Skia re-rasterises against the canvas transform,
    /// so only the backing bitmap is rebuilt; the host is asked to resize the view when the factor
    /// came from <c>setContentScaleFactor</c>.
    /// </summary>
    private void ApplyScale(float scale, bool notifyHost)
    {
        if (!(scale >= MinScale) || !(scale <= MaxScale) || MathF.Abs(scale - _scale) < 0.001f)
            return;

        _scale = scale;
        _width = ToPixels(_logicalWidth);
        _height = ToPixels(_logicalHeight);

        SkiaRenderer? previous;
        lock (_renderLock)
        {
            previous = _renderer;
            _renderer = null;
        }

        previous?.Dispose();

        if (_attached)
            _platform.Resize(_width, _height);

        if (previous != null)
            CreateRenderer();

        // A new scale invalidates the previous snapshot.
        _snapshotTaken = false;

        if (notifyHost)
            RequestHostResize();
    }

    private void CreateRenderer()
    {
        lock (_renderLock)
            _renderer = new SkiaRenderer(_width, _height);
    }

    /// <summary>IPlugFrame::resizeView, slot 3; the host responds with <c>onSize</c>.</summary>
    private void RequestHostResize()
    {
        // Before attach the host only needs getSize to report the scaled size.
        void* frame = (void*)_frame;
        if (frame == null || !_attached)
            return;

        var rect = new ViewRect { Left = 0, Top = 0, Right = _width, Bottom = _height };
        nint* vtable = *(nint**)frame;
        ((delegate* unmanaged[Stdcall]<void*, void*, ViewRect*, int>)vtable[3])(frame, View(0), &rect);
    }

    private static float ReadForcedScale()
    {
        string? text = Environment.GetEnvironmentVariable("VST3SHARP_EDITOR_SCALE");
        if (string.IsNullOrWhiteSpace(text))
            return 0.0f;

        return float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float scale) &&
               scale >= MinScale && scale <= MaxScale
            ? scale
            : 0.0f;
    }

    private void Render()
    {
        lock (_renderLock)
        {
            if (_renderer == null)
                return;

            _renderer.Render(_editorView, _scale, _platform);

            if (!_snapshotTaken)
            {
                _snapshotPath ??= Environment.GetEnvironmentVariable("VST3SHARP_EDITOR_SNAPSHOT");
                if (!string.IsNullOrEmpty(_snapshotPath))
                {
                    _renderer.SaveSnapshot(_snapshotPath);
                    _snapshotTaken = true;
                }
            }
        }
    }
}
