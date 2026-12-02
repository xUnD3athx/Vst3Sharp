using System.Runtime.InteropServices;
using Host.Manual;
using Vst3.Interop;

if (args.Length >= 2 && args[0] == "synth")
    return SynthTest.Run(args[1]);

if (args.Length >= 2 && args[0] == "editor")
{
    // The Win32 editor host cannot run on Linux; the X11 host embeds the view instead.
    return OperatingSystem.IsWindows()
        ? EditorTest.Run(args[1])
        : EditorTestLinux.Run(args[1]);
}

if (args.Length >= 2 && args[0] == "double")
    return DoubleTest.Run(args[1]);

if (args.Length >= 2 && args[0] == "latency")
    return LatencyTest.Run(args[1]);

if (args.Length >= 2 && args[0] == "perf")
{
    int cpuPercent = 0;
    int memoryMiB = 0;
    bool singleCore = false;
    int singleCoreValue = 0;
    if (args.Length >= 3 && !int.TryParse(args[2], out cpuPercent))
        return Usage("invalid CPU percent");
    if (args.Length >= 4 && !int.TryParse(args[3], out memoryMiB))
        return Usage("invalid memory limit");
    if (args.Length >= 5 && (!int.TryParse(args[4], out singleCoreValue) || singleCoreValue is < 0 or > 1))
        return Usage("single-core must be 0 or 1");
    if (args.Length >= 5)
        singleCore = singleCoreValue != 0;
    if (cpuPercent is < 0 or > 100)
        return Usage("CPU percent must be between 0 and 100");
    if (memoryMiB is < 0 or > 8192 || (memoryMiB > 0 && memoryMiB < 128))
        return Usage("memory limit must be 0 or between 128 and 8192 MiB");
    return PerformanceTest.Run(args[1], cpuPercent, memoryMiB, singleCore);
}

static int Usage(string? error = null)
{
    if (error != null)
        Console.Error.WriteLine($"error: {error}");
    Console.Error.WriteLine("usage: Host.Manual <path-to-plugin.vst3>");
    Console.Error.WriteLine("       Host.Manual synth <path-to-instrument.vst3>");
    Console.Error.WriteLine("       Host.Manual editor <path-to-plugin.vst3>");
    Console.Error.WriteLine("       Host.Manual double <path-to-plugin.vst3>");
    Console.Error.WriteLine("       Host.Manual latency <path-to-block-processing-plugin.vst3>");
    Console.Error.WriteLine("       Host.Manual perf <plugin> [cpu-percent 0..100] [memory-mib 0..8192] [single-core 0|1]");
    return 1;
}

if (args.Length < 1)
    return Usage();

string path = Path.GetFullPath(args[0]);
if (!File.Exists(path))
{
    Console.Error.WriteLine($"not found: {path}");
    return 2;
}

unsafe
{
    nint library = NativeLibrary.Load(path);
    try
    {
        if (NativeLibrary.TryGetExport(library, "InitDll", out nint initDll))
            Console.WriteLine($"InitDll -> {((delegate* unmanaged[Stdcall]<byte>)initDll)()}");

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
        var queryInterface = (delegate* unmanaged[Stdcall]<void*, Guid*, void**, int>)factoryVt[0];
        var releaseFactory = (delegate* unmanaged[Stdcall]<void*, uint>)factoryVt[2];
        var getFactoryInfo = (delegate* unmanaged[Stdcall]<void*, PFactoryInfo*, int>)factoryVt[3];
        var countClasses = (delegate* unmanaged[Stdcall]<void*, int>)factoryVt[4];
        var getClassInfo = (delegate* unmanaged[Stdcall]<void*, int, PClassInfo*, int>)factoryVt[5];
        var createInstance = (delegate* unmanaged[Stdcall]<void*, Guid*, Guid*, void**, int>)factoryVt[6];

        PFactoryInfo factoryInfo = default;
        int factoryHr = getFactoryInfo(factory, &factoryInfo);
        Console.WriteLine(
            $"getFactoryInfo -> 0x{factoryHr:X8} vendor=\"{factoryInfo.GetVendor()}\" url=\"{factoryInfo.GetUrl()}\" flags=0x{factoryInfo.Flags:X}");

        int classCount = countClasses(factory);
        Console.WriteLine($"countClasses -> {classCount}");
        if (classCount <= 0)
        {
            releaseFactory(factory);
            return 5;
        }

        PClassInfo classInfo = default;
        int classHr = getClassInfo(factory, 0, &classInfo);
        Console.WriteLine(
            $"[0] getClassInfo -> 0x{classHr:X8} cid={classInfo.Cid} category=\"{classInfo.GetCategory()}\" name=\"{classInfo.GetName()}\"");

        Guid factory2Iid = IIds.IPluginFactory2;
        void* factory2 = null;
        queryInterface(factory, &factory2Iid, &factory2);
        if (factory2 != null)
        {
            var getClassInfo2 = (delegate* unmanaged[Stdcall]<void*, int, PClassInfo2*, int>)Vtable.Slot(factory2, 7);
            PClassInfo2 classInfo2 = default;
            int hr2 = getClassInfo2(factory2, 0, &classInfo2);
            Console.WriteLine($"[0] getClassInfo2 -> 0x{hr2:X8} subCategories=\"{classInfo2.GetSubCategories()}\"");
            ((delegate* unmanaged[Stdcall]<void*, uint>)Vtable.Slot(factory2, 2))(factory2);
        }
        else
        {
            Console.WriteLine("IPluginFactory2 not supported");
        }

        Guid classId = classInfo.Cid;
        Guid componentIid = IIds.IComponent;
        void* component = null;
        int createHr = createInstance(factory, &classId, &componentIid, &component);
        Console.WriteLine($"createInstance(IComponent) -> 0x{createHr:X8} ptr=0x{(nint)component:X}");

        if (component != null)
        {
            nint* componentVt = Vtable.Of(component);
            var queryComponent = (delegate* unmanaged[Stdcall]<void*, Guid*, void**, int>)componentVt[0];
            var releaseComponent = (delegate* unmanaged[Stdcall]<void*, uint>)componentVt[2];
            var initialize = (delegate* unmanaged[Stdcall]<void*, void*, int>)componentVt[3];
            var terminate = (delegate* unmanaged[Stdcall]<void*, int>)componentVt[4];
            var getBusCount = (delegate* unmanaged[Stdcall]<void*, int, int, int>)componentVt[7];
            var getBusInfo = (delegate* unmanaged[Stdcall]<void*, int, int, int, BusInfo*, int>)componentVt[8];
            var setActive = (delegate* unmanaged[Stdcall]<void*, byte, int>)componentVt[11];
            var setState = (delegate* unmanaged[Stdcall]<void*, void*, int>)componentVt[12];
            var getState = (delegate* unmanaged[Stdcall]<void*, void*, int>)componentVt[13];

            Console.WriteLine($"initialize -> 0x{initialize(component, null):X8}");

            int audioIn = getBusCount(component, MediaTypes.Audio, BusDirections.Input);
            int audioOut = getBusCount(component, MediaTypes.Audio, BusDirections.Output);
            Console.WriteLine($"bus counts: audio in={audioIn} out={audioOut}");

            for (int i = 0; i < audioIn; i++)
            {
                BusInfo bus = default;
                int busHr = getBusInfo(component, MediaTypes.Audio, BusDirections.Input, i, &bus);
                Console.WriteLine(
                    $"  input[{i}] hr=0x{busHr:X8} channels={bus.ChannelCount} type={bus.BusType} flags=0x{bus.Flags:X} name=\"{bus.GetName()}\"");
            }

            Guid processorIid = IIds.IAudioProcessor;
            void* processor = null;
            queryComponent(component, &processorIid, &processor);

            Guid controllerIid = IIds.IEditController;
            void* controller = null;
            queryComponent(component, &controllerIid, &controller);

            Console.WriteLine($"QI: processor={(processor != null)} controller={(controller != null)}");

            if (processor != null && controller != null)
            {
                nint* processorVt = Vtable.Of(processor);
                var releaseProcessor = (delegate* unmanaged[Stdcall]<void*, uint>)processorVt[2];
                var setupProcessing = (delegate* unmanaged[Stdcall]<void*, ProcessSetup*, int>)processorVt[7];
                var setProcessing = (delegate* unmanaged[Stdcall]<void*, byte, int>)processorVt[8];
                var process = (delegate* unmanaged[Stdcall]<void*, ProcessData*, int>)processorVt[9];

                nint* controllerVt = Vtable.Of(controller);
                var releaseController = (delegate* unmanaged[Stdcall]<void*, uint>)controllerVt[2];
                var getParameterCount = (delegate* unmanaged[Stdcall]<void*, int>)controllerVt[8];
                var getParameterInfo = (delegate* unmanaged[Stdcall]<void*, int, ParameterInfo*, int>)controllerVt[9];
                var getParamStringByValue = (delegate* unmanaged[Stdcall]<void*, uint, double, char*, int>)controllerVt[10];
                var getParamNormalized = (delegate* unmanaged[Stdcall]<void*, uint, double>)controllerVt[14];
                var setParamNormalized = (delegate* unmanaged[Stdcall]<void*, uint, double, int>)controllerVt[15];

                int parameterCount = getParameterCount(controller);
                Console.WriteLine($"parameterCount -> {parameterCount}");

                if (parameterCount > 0)
                {
                    ParameterInfo parameter = default;
                    int paramHr = getParameterInfo(controller, 0, &parameter);
                    char* text = stackalloc char[128];
                    int textHr = getParamStringByValue(controller, 0, 0.25, text);
                    Console.WriteLine(
                        $"param[0] hr=0x{paramHr:X8} id={parameter.Id} default={parameter.DefaultNormalizedValue:0.000} text(0.25, hr=0x{textHr:X8})=\"{String128.Read(text)}\"");
                }

                ProcessSetup setup = default;
                setup.ProcessMode = ProcessModes.Realtime;
                setup.SymbolicSampleSize = SampleSizes.Sample32;
                setup.MaxSamplesPerBlock = 128;
                setup.SampleRate = 48000.0;
                Console.WriteLine($"setupProcessing -> 0x{setupProcessing(processor, &setup):X8}");

                int setHr = setParamNormalized(controller, 0, 0.5);
                Console.WriteLine($"setParamNormalized(0, 0.5) -> 0x{setHr:X8} now={getParamNormalized(controller, 0):0.000} (0 dB)");

                setActive(component, 1);
                setProcessing(processor, 1);

                Console.WriteLine("block 1: 0 dB, unity gain");
                BlockRunner.Run(process, processor, 0.8f, 0.8f);

                setParamNormalized(controller, 0, 0.25);
                Console.WriteLine("block 2: -12 dB (normalized 0.25)");
                BlockRunner.Run(process, processor, 0.8f, 0.2009509f);

                setParamNormalized(controller, 0, 0.5);
                Console.WriteLine("block 3: automation via IParameterChanges (-12 dB)");
                var queue = NativeParamValueQueue.Create(0, 0, 0.25);
                var changes = NativeParameterChanges.Create(queue.Pointer);
                BlockRunner.Run(process, processor, 0.8f, 0.2009509f, changes: changes.Pointer);

                Console.WriteLine("state roundtrip");
                setParamNormalized(controller, 0, 0.25);
                var stream = NativeMemoryStream.Create();
                int saveHr = getState(component, stream.Pointer);
                stream.Rewind();
                setParamNormalized(controller, 0, 0.75);
                int loadHr = setState(component, stream.Pointer);
                double gainAfter = getParamNormalized(controller, 0);
                bool statePass = Math.Abs(gainAfter - 0.25) < 1e-9;
                Console.WriteLine(
                    $"getState=0x{saveHr:X8} setState=0x{loadHr:X8} gain={gainAfter:0.000} -> {(statePass ? "PASS" : "FAIL")}");

                setProcessing(processor, 0);
                setActive(component, 0);
                releaseController(controller);
                releaseProcessor(processor);
            }

            terminate(component);
            releaseComponent(component);
        }

        releaseFactory(factory);

        if (NativeLibrary.TryGetExport(library, "ExitDll", out nint exitDll))
            Console.WriteLine($"ExitDll -> {((delegate* unmanaged[Stdcall]<byte>)exitDll)()}");
    }
    finally
    {
        NativeLibrary.Free(library);
    }
}

return 0;
