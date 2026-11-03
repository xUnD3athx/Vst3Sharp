using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SkiaSharp;

namespace Vst3.Editor;

/// <summary>
/// NativeAOT resolves DllImport names from the host executable directory, not from the plugin
/// module directory. Preload Skia from the module directory by absolute path.
/// </summary>
internal static unsafe class NativeLibraryBootstrap
{
    private static bool s_initialized;
    private static string? s_directory;

    internal static string? ModuleDirectory
    {
        get
        {
            s_directory ??= GetModuleDirectory();
            return s_directory;
        }
    }

    public static void Ensure()
    {
        if (s_initialized)
            return;

        s_initialized = true;
        if (ModuleDirectory == null)
            return;

        Preload(WithNativeExtension("libSkiaSharp"));

        TryRegister(typeof(SKBitmap).Assembly);
    }

    private static void Preload(string fileName)
    {
        string candidate = Path.Combine(s_directory!, fileName);
        if (File.Exists(candidate))
            NativeLibrary.TryLoad(candidate, out _);
    }

    private static void TryRegister(Assembly assembly)
    {
        try
        {
            NativeLibrary.SetDllImportResolver(assembly, Resolve);
        }
        catch (InvalidOperationException)
        {
            // Another resolver is already installed for this assembly; preloading is enough.
        }
    }

    private static nint Resolve(string name, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (s_directory == null)
            return 0;

        string candidate = Path.Combine(s_directory, WithNativeExtension(name));
        return File.Exists(candidate) && NativeLibrary.TryLoad(candidate, out nint handle) ? handle : 0;
    }

    private static string WithNativeExtension(string name)
    {
        if (name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(".so", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(".dylib", StringComparison.OrdinalIgnoreCase))
        {
            return name;
        }

        return name + NativeSuffix;
    }

    private static string NativeSuffix =>
#if PLATFORM_WINDOWS
        ".dll";
#else
        ".so";
#endif

    private static string? GetModuleDirectory()
    {
#if PLATFORM_WINDOWS
        nint address = (nint)(delegate* unmanaged[Stdcall]<void>)&ModuleAnchor;
        if (GetModuleHandleExW(0x00000004 | 0x00000002, address, out nint module) == 0)
            return AppContext.BaseDirectory;

        char* buffer = stackalloc char[1024];
        uint length = GetModuleFileNameW(module, buffer, 1024);
        if (length == 0)
            return AppContext.BaseDirectory;

        return Path.GetDirectoryName(new string(buffer, 0, (int)length));
#else
        return GetUnixModuleDirectory();
#endif
    }

#if !PLATFORM_WINDOWS
    /// <summary>
    /// dladdr gives the path of the shared object containing a symbol; that is the only reliable
    /// way to locate the plugin module, since <c>Environment.ProcessPath</c> points at the host.
    /// </summary>
    private static string? GetUnixModuleDirectory()
    {
        nint address = (nint)(delegate* unmanaged[Stdcall]<void>)&ModuleAnchor;
        DlInfo info;
        if (dladdr((void*)address, &info) == 0 || info.FileName == 0)
            return AppContext.BaseDirectory;

        string? path = Marshal.PtrToStringUTF8(info.FileName);
        string? directory = string.IsNullOrEmpty(path) ? null : Path.GetDirectoryName(path);
        return string.IsNullOrEmpty(directory) ? AppContext.BaseDirectory : directory;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DlInfo
    {
        public nint FileName;
        public nint BaseAddress;
        public nint SymbolName;
        public nint SymbolAddress;
    }

    [DllImport("libc", EntryPoint = "dladdr", SetLastError = true)]
    private static extern int dladdr(void* address, DlInfo* info);
#endif

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    private static void ModuleAnchor()
    {
    }

#if PLATFORM_WINDOWS
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern int GetModuleHandleExW(uint flags, nint address, out nint module);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint GetModuleFileNameW(nint module, char* fileName, uint size);
#endif
}
