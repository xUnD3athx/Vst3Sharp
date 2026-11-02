using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Vst3.Interop;

namespace Host.Manual;

/// <summary>
/// Attaches the editor to a hidden parent window, exercises DPI/content scaling, fakes the
/// host side of IPlugFrame::resizeView, pumps messages, and saves PNG snapshots.
/// </summary>
internal static unsafe class EditorTest
{
    private const uint WS_POPUP = 0x80000000;
    private const uint PM_REMOVE = 0x0001;
    private const uint WM_MOUSEMOVE = 0x0200;
    private const uint WM_LBUTTONDOWN = 0x0201;
    private const uint WM_LBUTTONUP = 0x0202;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const int GW_CHILD = 5;
    private const int PerMonitorAwareV2 = -4;

    private static nint* s_frameVtable;
    private static int s_frameResizeCount;
    private static int s_frameWidth;
    private static int s_frameHeight;

    public static int Run(string path)
    {
        path = Path.GetFullPath(path);
        if (!File.Exists(path))
        {
            Console.Error.WriteLine($"not found: {path}");
            return 2;
        }

        MakeProcessDpiAware();

        // The harness renders at a known scale so snapshots are comparable across machines.
        // VST3SHARP_EDITOR_SCALE=auto skips the override and lets the plugin resolve the window DPI.
        float initialScale;
        if (string.Equals(
                Environment.GetEnvironmentVariable("VST3SHARP_EDITOR_SCALE"),
                "auto",
                StringComparison.OrdinalIgnoreCase))
        {
            Environment.SetEnvironmentVariable("VST3SHARP_EDITOR_SCALE", null);
            initialScale = QuerySystemScale();
        }
        else
        {
            initialScale = ReadForcedScale();
            Environment.SetEnvironmentVariable(
                "VST3SHARP_EDITOR_SCALE", initialScale.ToString(CultureInfo.InvariantCulture));
        }

        // Keep the snapshot in the working tree: some hosts/sandboxes deny writes to %TEMP%.
        string snapshotDirectory = Path.Combine(Directory.GetCurrentDirectory(), "artifacts", "editor");
        Directory.CreateDirectory(snapshotDirectory);
        string pluginName = Path.GetFileNameWithoutExtension(path);
        string snapshot = Path.Combine(snapshotDirectory, "editor.png");
        if (File.Exists(snapshot))
            File.Delete(snapshot);
        Environment.SetEnvironmentVariable("VST3SHARP_EDITOR_SNAPSHOT", snapshot);

        nint library = NativeLibrary.Load(path);
        try
        {
            if (!NativeLibrary.TryGetExport(library, "GetPluginFactory", out nint getFactoryPtr))
            {
                Console.Error.WriteLine("GetPluginFactory is not exported");
                return 3;
            }

            void* factory = ((delegate* unmanaged[Stdcall]<void*>)getFactoryPtr)();
            nint* factoryVt = Vtable.Of(factory);
            var releaseFactory = (delegate* unmanaged[Stdcall]<void*, uint>)factoryVt[2];
            var getClassInfo = (delegate* unmanaged[Stdcall]<void*, int, PClassInfo*, int>)factoryVt[5];
            var createInstance = (delegate* unmanaged[Stdcall]<void*, Guid*, Guid*, void**, int>)factoryVt[6];

            PClassInfo classInfo = default;
            getClassInfo(factory, 0, &classInfo);

            Guid classId = classInfo.Cid;
            Guid componentIid = IIds.IComponent;
            void* component = null;
            createInstance(factory, &classId, &componentIid, &component);
            if (component == null)
            {
                Console.Error.WriteLine("createInstance failed");
                releaseFactory(factory);
                return 4;
            }

            nint* componentVt = Vtable.Of(component);
            var queryComponent = (delegate* unmanaged[Stdcall]<void*, Guid*, void**, int>)componentVt[0];
            var releaseComponent = (delegate* unmanaged[Stdcall]<void*, uint>)componentVt[2];
            var initialize = (delegate* unmanaged[Stdcall]<void*, void*, int>)componentVt[3];
            var terminate = (delegate* unmanaged[Stdcall]<void*, int>)componentVt[4];
            initialize(component, null);

            Guid controllerIid = IIds.IEditController;
            void* controller = null;
            queryComponent(component, &controllerIid, &controller);
            if (controller == null)
            {
                Console.Error.WriteLine("no IEditController");
                terminate(component);
                releaseComponent(component);
                releaseFactory(factory);
                return 5;
            }

            nint* controllerVt = Vtable.Of(controller);
            var releaseController = (delegate* unmanaged[Stdcall]<void*, uint>)controllerVt[2];
            var getParamNormalized = (delegate* unmanaged[Stdcall]<void*, uint, double>)controllerVt[14];
            var createView = (delegate* unmanaged[Stdcall]<void*, byte*, void*>)controllerVt[17];

            nint namePtr = Marshal.StringToHGlobalAnsi("editor");
            void* view = createView(controller, (byte*)namePtr);
            if (view == null)
            {
                Console.Error.WriteLine("createView returned null");
                releaseController(controller);
                terminate(component);
                releaseComponent(component);
                releaseFactory(factory);
                return 6;
            }

            nint* viewVt = Vtable.Of(view);
            var queryView = (delegate* unmanaged[Stdcall]<void*, Guid*, void**, int>)viewVt[0];
            var releaseView = (delegate* unmanaged[Stdcall]<void*, uint>)viewVt[2];
            var isSupported = (delegate* unmanaged[Stdcall]<void*, byte*, int>)viewVt[3];
            var attached = (delegate* unmanaged[Stdcall]<void*, void*, byte*, int>)viewVt[4];
            var removed = (delegate* unmanaged[Stdcall]<void*, int>)viewVt[5];
            var getSize = (delegate* unmanaged[Stdcall]<void*, ViewRect*, int>)viewVt[9];
            var onSize = (delegate* unmanaged[Stdcall]<void*, ViewRect*, int>)viewVt[10];
            var setFrame = (delegate* unmanaged[Stdcall]<void*, void*, int>)viewVt[12];

            Guid scaleIid = IIds.IPlugViewContentScaleSupport;
            void* scaling = null;
            int scaleQiHr = queryView(view, &scaleIid, &scaling);
            bool scalingSupported = scaleQiHr == Result.Ok && scaling != null;
            var setContentScaleFactor = scalingSupported
                ? (delegate* unmanaged[Stdcall]<void*, float, int>)Vtable.Slot(scaling, 3)
                : null;

            // Stand in for the host's IPlugFrame so resizeView requests can be observed.
            setFrame(view, (void*)CreateHostFrame());

            ViewRect size = default;
            getSize(view, &size);
            int baseWidth = size.Right - size.Left;
            int baseHeight = size.Bottom - size.Top;
            float designWidth = baseWidth / initialScale;
            float designHeight = baseHeight / initialScale;
            Console.WriteLine(
                $"content scale support: QI=0x{scaleQiHr:X8} view size={baseWidth}x{baseHeight} scale={initialScale:0.##}");

            // The spec allows scaling before attached(): getSize must already report it.
            bool earlyScalePass = false;
            void* early = createView(controller, (byte*)namePtr);
            if (early != null)
            {
                Guid earlyIid = IIds.IPlugViewContentScaleSupport;
                void* earlyScaling = null;
                queryView(early, &earlyIid, &earlyScaling);
                if (earlyScaling != null)
                {
                    var setEarlyScale =
                        (delegate* unmanaged[Stdcall]<void*, float, int>)Vtable.Slot(earlyScaling, 3);
                    int earlyHr = setEarlyScale(earlyScaling, 1.5f);
                    ViewRect earlySize = default;
                    getSize(early, &earlySize);
                    int earlyWidth = earlySize.Right - earlySize.Left;
                    int earlyHeight = earlySize.Bottom - earlySize.Top;
                    int expectedWidth = (int)MathF.Round(designWidth * 1.5f);
                    int expectedHeight = (int)MathF.Round(designHeight * 1.5f);
                    earlyScalePass = earlyHr == Result.Ok && earlyWidth == expectedWidth &&
                                     earlyHeight == expectedHeight;
                    Console.WriteLine(
                        $"pre-attach setContentScaleFactor(1.5) -> 0x{earlyHr:X8} getSize={earlyWidth}x{earlyHeight} " +
                        $"expected={expectedWidth}x{expectedHeight} -> {(earlyScalePass ? "PASS" : "FAIL")}");
                }

                releaseView(early);
            }

            nint parent = CreateWindowExW(0, (nint)Marshal.StringToHGlobalUni("STATIC"), 0, WS_POPUP,
                0, 0, baseWidth, baseHeight, 0, 0, GetModuleHandleW(null), null);
            if (parent == 0)
            {
                Console.Error.WriteLine("failed to create parent window");
                releaseView(view);
                releaseController(controller);
                terminate(component);
                releaseComponent(component);
                releaseFactory(factory);
                return 7;
            }

            nint hwndType = Marshal.StringToHGlobalAnsi("HWND");
            int supported = isSupported(view, (byte*)hwndType);
            int attachHr = attached(view, (void*)parent, (byte*)hwndType);
            Console.WriteLine($"isPlatformTypeSupported(HWND)=0x{supported:X8} attached=0x{attachHr:X8}");

            double before = getParamNormalized(controller, 0);
            nint child = GetWindow(parent, GW_CHILD);
            if (child != 0)
            {
                // Drag the first parameter row, then poke the knob area (custom editors).
                Drag(child, baseWidth, baseHeight, 0.30f, 0.86f);
                Click(child, baseWidth / 2, (int)(baseHeight * 0.69f));
            }

            Pump(20);

            double after = getParamNormalized(controller, 0);
            bool inputPass = Math.Abs(after - before) > 0.01;
            Console.WriteLine($"pointer input: {before:0.000} -> {after:0.000} -> {(inputPass ? "PASS" : "FAIL")}");

            (int width, int height) basePng = ReadPngSize(snapshot);
            bool baseSnapshot = basePng.width == baseWidth && basePng.height == baseHeight;
            string baseCopy = CopySnapshot(snapshot, $"editor-{pluginName}-{initialScale:0.##}x.png");
            Console.WriteLine(
                $"snapshot at {initialScale:0.##}x: {basePng.width}x{basePng.height} -> {(baseSnapshot ? "PASS" : "FAIL")} ({baseCopy})");

            // --- host asks for a 2x scale (readability zoom / high-DPI monitor) ---
            const float scaledFactor = 2.0f;
            int expectWidth = (int)MathF.Round(designWidth * scaledFactor);
            int expectHeight = (int)MathF.Round(designHeight * scaledFactor);
            int scaleHr = setContentScaleFactor != null ? setContentScaleFactor(scaling, scaledFactor) : -1;

            ViewRect scaled = default;
            getSize(view, &scaled);
            int scaledWidth = scaled.Right - scaled.Left;
            int scaledHeight = scaled.Bottom - scaled.Top;
            bool sizePass = scaledWidth == expectWidth && scaledHeight == expectHeight;
            bool resizePass = s_frameResizeCount > 0 && s_frameWidth == expectWidth && s_frameHeight == expectHeight;
            Console.WriteLine(
                $"setContentScaleFactor({scaledFactor:0.##}) -> 0x{scaleHr:X8} getSize={scaledWidth}x{scaledHeight} " +
                $"expected={expectWidth}x{expectHeight} resizeView={s_frameResizeCount}x({s_frameWidth}x{s_frameHeight}) " +
                $"-> {(sizePass && resizePass ? "PASS" : "FAIL")}");

            // The host answers with onSize; the editor must keep working in logical units.
            SetParentSize(parent, scaledWidth, scaledHeight);
            Resize(onSize, view, scaledWidth, scaledHeight);
            double beforeScaled = getParamNormalized(controller, 0);
            if (child != 0)
            {
                // Either gesture changes a parameter depending on the editor shape:
                // the default panel has slider rows, custom editors usually draw a control.
                Drag(child, scaledWidth, scaledHeight, 0.86f, 0.20f);
                DragKnob(child, scaledWidth, scaledHeight);
            }

            Pump(20);

            double afterScaled = getParamNormalized(controller, 0);
            bool scaledInputPass = Math.Abs(afterScaled - beforeScaled) > 0.01;
            (int width, int height) scaledPng = ReadPngSize(snapshot);
            bool scaledSnapshot = scaledPng.width == expectWidth && scaledPng.height == expectHeight;
            string scaledCopy = CopySnapshot(snapshot, $"editor-{pluginName}-{scaledFactor:0.##}x.png");
            Console.WriteLine(
                $"scaled input: {beforeScaled:0.000} -> {afterScaled:0.000} -> {(scaledInputPass ? "PASS" : "FAIL")}; " +
                $"snapshot {scaledPng.width}x{scaledPng.height} -> {(scaledSnapshot ? "PASS" : "FAIL")} ({scaledCopy})");

            // --- fractional scale keeps the logical layout on whole pixels ---
            const float fractional = 1.25f;
            int fractionWidth = (int)MathF.Round(designWidth * fractional);
            int fractionHeight = (int)MathF.Round(designHeight * fractional);
            int fractionHr = setContentScaleFactor != null ? setContentScaleFactor(scaling, fractional) : -1;
            ViewRect fraction = default;
            getSize(view, &fraction);
            bool fractionPass = fraction.Right - fraction.Left == fractionWidth &&
                                fraction.Bottom - fraction.Top == fractionHeight;
            SetParentSize(parent, fractionWidth, fractionHeight);
            Resize(onSize, view, fractionWidth, fractionHeight);
            Pump(20);
            (int width, int height) fractionPng = ReadPngSize(snapshot);
            bool fractionSnapshot = fractionPng.width == fractionWidth && fractionPng.height == fractionHeight;
            string fractionCopy = CopySnapshot(snapshot, $"editor-{pluginName}-{fractional:0.##}x.png");
            Console.WriteLine(
                $"setContentScaleFactor({fractional:0.##}) -> 0x{fractionHr:X8} getSize={fraction.Right - fraction.Left}x" +
                $"{fraction.Bottom - fraction.Top} expected={fractionWidth}x{fractionHeight} -> {(fractionPass ? "PASS" : "FAIL")}; " +
                $"snapshot {fractionPng.width}x{fractionPng.height} -> {(fractionSnapshot ? "PASS" : "FAIL")} ({fractionCopy})");

            removed(view);
            DestroyWindow(parent);
            releaseView(view);
            releaseController(controller);
            terminate(component);
            releaseComponent(component);
            releaseFactory(factory);

            bool pass = supported == Result.Ok && attachHr == Result.Ok && inputPass && baseSnapshot && earlyScalePass &&
                        scalingSupported && sizeHrOk(scaleHr) && sizePass && resizePass &&
                        scaledInputPass && scaledSnapshot && fractionPass && fractionSnapshot;
            Console.WriteLine($"editor snapshot: {snapshot} -> {(pass ? "PASS" : "FAIL")}");
            return pass ? 0 : 8;
        }
        finally
        {
            NativeLibrary.Free(library);
        }
    }

    private static bool sizeHrOk(int hr) => hr == Result.Ok;

    private static string CopySnapshot(string source, string name)
    {
        string target = Path.Combine(Path.GetDirectoryName(source)!, name);
        File.Copy(source, target, overwrite: true);
        return target;
    }

    private static void Resize(
        delegate* unmanaged[Stdcall]<void*, ViewRect*, int> onSize, void* view, int width, int height)
    {
        var rect = new ViewRect { Left = 0, Top = 0, Right = width, Bottom = height };
        onSize(view, &rect);
    }

    private static void Click(nint hwnd, int x, int y)
    {
        nint position = (y << 16) | (x & 0xFFFF);
        SendMessageW(hwnd, WM_MOUSEMOVE, 0, position);
        SendMessageW(hwnd, WM_LBUTTONDOWN, 1, position);
        Pump(2);
        SendMessageW(hwnd, WM_LBUTTONUP, 0, position);
        Pump(2);
    }

    /// <summary>Drags across the first parameter row using fractions of the client size.</summary>
    private static void Drag(nint hwnd, int width, int height, float startX, float endX)
    {
        int y = (int)(height * 0.219f);
        int x0 = (int)(width * startX);
        int x1 = (int)(width * endX);
        SendMessageW(hwnd, WM_MOUSEMOVE, 0, (y << 16) | (x0 & 0xFFFF));
        SendMessageW(hwnd, WM_LBUTTONDOWN, 1, (y << 16) | (x0 & 0xFFFF));
        Pump(2);
        SendMessageW(hwnd, WM_MOUSEMOVE, 1, (y << 16) | (x1 & 0xFFFF));
        Pump(2);
        SendMessageW(hwnd, WM_LBUTTONUP, 0, (y << 16) | (x1 & 0xFFFF));
        Pump(2);
    }

    /// <summary>Vertical drag through the middle of a knob-style control.</summary>
    private static void DragKnob(nint hwnd, int width, int height)
    {
        int x = (int)(width * 0.5f);
        int y0 = (int)(height * 0.54f);
        int y1 = (int)(height * 0.30f);
        SendMessageW(hwnd, WM_MOUSEMOVE, 0, (y0 << 16) | (x & 0xFFFF));
        SendMessageW(hwnd, WM_LBUTTONDOWN, 1, (y0 << 16) | (x & 0xFFFF));
        Pump(2);
        SendMessageW(hwnd, WM_MOUSEMOVE, 1, (y1 << 16) | (x & 0xFFFF));
        Pump(2);
        SendMessageW(hwnd, WM_LBUTTONUP, 0, (y1 << 16) | (x & 0xFFFF));
        Pump(2);
    }

    private static void Pump(int frames)
    {
        var msg = new MSG();
        for (int i = 0; i < frames; i++)
        {
            while (PeekMessageW(&msg, 0, 0, 0, PM_REMOVE) != 0)
            {
                TranslateMessage(&msg);
                DispatchMessageW(&msg);
            }

            Thread.Sleep(16);
        }
    }

    private static (int width, int height) ReadPngSize(string path)
    {
        try
        {
            using FileStream stream = File.OpenRead(path);
            Span<byte> header = stackalloc byte[24];
            stream.ReadExactly(header);
            int width = (header[16] << 24) | (header[17] << 16) | (header[18] << 8) | header[19];
            int height = (header[20] << 24) | (header[21] << 16) | (header[22] << 8) | header[23];
            return (width, height);
        }
        catch
        {
            return (0, 0);
        }
    }

    private static float ReadForcedScale()
    {
        string? text = Environment.GetEnvironmentVariable("VST3SHARP_EDITOR_SCALE");
        return !string.IsNullOrWhiteSpace(text) &&
               float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float scale) &&
               scale >= 0.25f && scale <= 8.0f
            ? scale
            : 1.0f;
    }

    private static float QuerySystemScale()
    {
        try
        {
            uint dpi = GetDpiForSystem();
            return dpi > 0 ? dpi / 96.0f : 1.0f;
        }
        catch (EntryPointNotFoundException)
        {
            return 1.0f;
        }
    }

    private static void MakeProcessDpiAware()
    {
        try
        {
            SetProcessDpiAwarenessContext(new nint(PerMonitorAwareV2));
        }
        catch (EntryPointNotFoundException)
        {
        }
        catch (DllNotFoundException)
        {
        }
    }

    private static nint CreateHostFrame()
    {
        if (s_frameVtable == null)
        {
            nint* vtable = (nint*)NativeMemory.Alloc(4, (nuint)sizeof(nint));
            vtable[0] = (nint)(delegate* unmanaged[Stdcall]<void*, Guid*, void**, int>)&FrameQueryInterface;
            vtable[1] = (nint)(delegate* unmanaged[Stdcall]<void*, uint>)&FrameAddRef;
            vtable[2] = (nint)(delegate* unmanaged[Stdcall]<void*, uint>)&FrameRelease;
            vtable[3] = (nint)(delegate* unmanaged[Stdcall]<void*, void*, ViewRect*, int>)&FrameResizeView;
            s_frameVtable = vtable;
        }

        nint* frame = (nint*)NativeMemory.Alloc(1, (nuint)sizeof(nint));
        frame[0] = (nint)s_frameVtable;
        return (nint)frame;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    private static int FrameQueryInterface(void* self, Guid* iid, void** obj)
    {
        if (iid == null || obj == null)
            return Result.InvalidArgument;

        *obj = null;
        if (*iid == IIds.FUnknown)
        {
            *obj = self;
            return Result.Ok;
        }

        return Result.NoInterface;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    private static uint FrameAddRef(void* self) => 1;

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    private static uint FrameRelease(void* self) => 1;

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    private static int FrameResizeView(void* self, void* view, ViewRect* rect)
    {
        if (rect == null)
            return Result.InvalidArgument;

        s_frameResizeCount++;
        s_frameWidth = rect->Right - rect->Left;
        s_frameHeight = rect->Bottom - rect->Top;
        return Result.Ok;
    }

    private static void SetParentSize(nint parent, int width, int height)
    {
        SetWindowPos(parent, 0, 0, 0, width, height, SWP_NOMOVE | SWP_NOZORDER | SWP_NOACTIVATE);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public nint Hwnd;
        public uint Message;
        public nint WParam;
        public nint LParam;
        public uint Time;
        public int X;
        public int Y;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint CreateWindowExW(
        int exStyle, nint className, nint windowName, uint style,
        int x, int y, int width, int height,
        nint parent, nint menu, nint instance, void* param);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern nint GetModuleHandleW(string? moduleName);

    [DllImport("user32.dll")]
    private static extern int DestroyWindow(nint hwnd);

    [DllImport("user32.dll")]
    private static extern int SetWindowPos(
        nint hwnd, nint after, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll")]
    private static extern int SetProcessDpiAwarenessContext(nint context);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForSystem();

    [DllImport("user32.dll")]
    private static extern int PeekMessageW(MSG* msg, nint hwnd, uint min, uint max, uint remove);

    [DllImport("user32.dll")]
    private static extern int TranslateMessage(MSG* msg);

    [DllImport("user32.dll")]
    private static extern nint DispatchMessageW(MSG* msg);

    [DllImport("user32.dll")]
    private static extern nint GetWindow(nint hwnd, int command);

    [DllImport("user32.dll")]
    private static extern nint SendMessageW(nint hwnd, uint message, nint wParam, nint lParam);
}
