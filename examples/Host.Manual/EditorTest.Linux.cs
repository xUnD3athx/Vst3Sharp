using System.Runtime.InteropServices;
using Vst3.Interop;

namespace Host.Manual;

/// <summary>
/// X11 counterpart of <see cref="EditorTest"/>: creates a top-level X11 window, embeds the plugin
/// view with the "X11EmbedWindowID" platform type and lets the view render for a moment.
/// </summary>
internal static unsafe class EditorTestLinux
{
    private const string Lib = "libX11.so.6";

    [DllImport(Lib)] private static extern int XInitThreads();
    [DllImport(Lib)] private static extern nint XOpenDisplay(byte* name);
    [DllImport(Lib)] private static extern int XCloseDisplay(nint display);
    [DllImport(Lib)] private static extern int XDefaultScreen(nint display);
    [DllImport(Lib)] private static extern nint XRootWindow(nint display, int screen);

    [DllImport(Lib)]
    private static extern nint XCreateSimpleWindow(
        nint display, nint parent, int x, int y, uint width, uint height,
        uint borderWidth, ulong border, ulong background);

    [DllImport(Lib)] private static extern int XMapWindow(nint display, nint window);
    [DllImport(Lib)] private static extern int XStoreName(nint display, nint window, byte* name);
    [DllImport(Lib)] private static extern int XFlush(nint display);
    [DllImport(Lib)] private static extern int XSync(nint display, int discard);
    [DllImport(Lib)] private static extern int XDestroyWindow(nint display, nint window);

    public static int Run(string path)
    {
        path = Path.GetFullPath(path);
        nint library = NativeLibrary.Load(path);
        nint display = 0;
        nint window = 0;
        void* component = null;
        void* controller = null;
        void* view = null;

        try
        {
            if (NativeLibrary.TryGetExport(library, "InitDll", out nint initDll))
                ((delegate* unmanaged[Stdcall]<byte>)initDll)();

            if (!NativeLibrary.TryGetExport(library, "GetPluginFactory", out nint getFactoryPtr))
            {
                Console.Error.WriteLine("GetPluginFactory is not exported");
                return 3;
            }

            void* factory = ((delegate* unmanaged[Stdcall]<void*>)getFactoryPtr)();
            if (factory == null)
            {
                Console.Error.WriteLine("GetPluginFactory returned null");
                return 4;
            }

            nint* factoryVt = Vtable.Of(factory);
            var releaseFactory = (delegate* unmanaged[Stdcall]<void*, uint>)factoryVt[2];
            var getClassInfo = (delegate* unmanaged[Stdcall]<void*, int, PClassInfo*, int>)factoryVt[5];
            var createInstance = (delegate* unmanaged[Stdcall]<void*, Guid*, Guid*, void**, int>)factoryVt[6];

            PClassInfo classInfo = default;
            getClassInfo(factory, 0, &classInfo);

            Guid classId = classInfo.Cid;
            Guid componentIid = IIds.IComponent;
            createInstance(factory, &classId, &componentIid, &component);
            if (component == null)
            {
                Console.Error.WriteLine("createInstance failed");
                return 5;
            }

            nint* componentVt = Vtable.Of(component);
            var queryComponent = (delegate* unmanaged[Stdcall]<void*, Guid*, void**, int>)componentVt[0];
            var initialize = (delegate* unmanaged[Stdcall]<void*, void*, int>)componentVt[3];
            initialize(component, null);

            Guid controllerIid = IIds.IEditController;
            queryComponent(component, &controllerIid, &controller);
            if (controller == null)
            {
                Console.Error.WriteLine("no IEditController");
                return 6;
            }

            nint* controllerVt = Vtable.Of(controller);
            var createView = (delegate* unmanaged[Stdcall]<void*, byte*, void*>)controllerVt[17];

            nint namePtr = Marshal.StringToHGlobalAnsi("editor");
            view = createView(controller, (byte*)namePtr);
            if (view == null)
            {
                Console.Error.WriteLine("createView returned null");
                return 7;
            }

            nint* viewVt = Vtable.Of(view);
            var isSupported = (delegate* unmanaged[Stdcall]<void*, byte*, int>)viewVt[3];
            var attached = (delegate* unmanaged[Stdcall]<void*, void*, byte*, int>)viewVt[4];
            var getSize = (delegate* unmanaged[Stdcall]<void*, ViewRect*, int>)viewVt[9];

            ViewRect size = default;
            getSize(view, &size);
            int width = Math.Max(1, size.Right - size.Left);
            int height = Math.Max(1, size.Bottom - size.Top);
            Console.WriteLine($"view size = {width}x{height}");

            XInitThreads();
            display = XOpenDisplay(null);
            if (display == 0)
            {
                Console.Error.WriteLine("cannot open X display (is DISPLAY set?)");
                return 8;
            }

            int screen = XDefaultScreen(display);
            nint root = XRootWindow(display, screen);
            window = XCreateSimpleWindow(
                display, root, 0, 0, (uint)width, (uint)height, 0, 0, 0x1E1E22);
            XStoreName(display, window, (byte*)Marshal.StringToHGlobalAnsi("Vst3Sharp Editor"));
            XMapWindow(display, window);
            XFlush(display);
            XSync(display, 0);

            nint platformType = Marshal.StringToHGlobalAnsi("X11EmbedWindowID");
            int supported = isSupported(view, (byte*)platformType);
            int attachHr = attached(view, (void*)window, (byte*)platformType);
            Console.WriteLine(
                $"isPlatformTypeSupported(X11EmbedWindowID)=0x{supported:X8} attached=0x{attachHr:X8} window=0x{window:X}");

            if (attachHr != Result.Ok)
                return 9;

            // Let the view's timer draw a few frames; the caller screenshots the display meanwhile.
            int seconds = int.TryParse(
                Environment.GetEnvironmentVariable("VST3SHARP_EDITOR_HOLD_SECONDS"), out int parsed) ? parsed : 4;
            Console.WriteLine($"holding window for {seconds}s ...");
            Thread.Sleep(TimeSpan.FromSeconds(seconds));

            var removed = (delegate* unmanaged[Stdcall]<void*, int>)viewVt[5];
            removed(view);
            Console.WriteLine("removed -> ok");

            var releaseView = (delegate* unmanaged[Stdcall]<void*, uint>)viewVt[2];
            releaseView(view);
            view = null;

            var releaseController = (delegate* unmanaged[Stdcall]<void*, uint>)controllerVt[2];
            var terminate = (delegate* unmanaged[Stdcall]<void*, int>)componentVt[4];
            var topLevelComponent = component;
            var componentPtr = componentVt;
            var releaseComponent = (delegate* unmanaged[Stdcall]<void*, uint>)componentPtr[2];

            releaseController(controller);
            controller = null;
            terminate(topLevelComponent);
            releaseComponent(topLevelComponent);
            component = null;
            releaseFactory(factory);

            return 0;
        }
        finally
        {
            if (view != null)
                ((delegate* unmanaged[Stdcall]<void*, uint>)(*(nint**)view)[2])(view);

            if (display != 0)
            {
                if (window != 0)
                    XDestroyWindow(display, window);

                XCloseDisplay(display);
            }

            NativeLibrary.Free(library);
        }
    }
}
