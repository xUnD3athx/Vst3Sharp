using System.Runtime.InteropServices;
using Vst3.Interop;

namespace Host.Manual;

/// <summary>Offline 64-bit process test: canProcessSampleSize(64), setup, and double-buffer processing.</summary>
internal static unsafe class DoubleTest
{
    public static int Run(string path)
    {
        path = Path.GetFullPath(path);
        if (!File.Exists(path))
        {
            Console.Error.WriteLine($"not found: {path}");
            return 2;
        }

        nint library = NativeLibrary.Load(path);
        try
        {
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
            Console.WriteLine($"class: \"{classInfo.GetName()}\" cid={classInfo.Cid}");

            Guid classId = classInfo.Cid;
            Guid componentIid = IIds.IComponent;
            void* component = null;
            createInstance(factory, &classId, &componentIid, &component);
            if (component == null)
            {
                Console.Error.WriteLine("createInstance failed");
                releaseFactory(factory);
                return 5;
            }

            nint* componentVt = Vtable.Of(component);
            var queryComponent = (delegate* unmanaged[Stdcall]<void*, Guid*, void**, int>)componentVt[0];
            var releaseComponent = (delegate* unmanaged[Stdcall]<void*, uint>)componentVt[2];
            var initialize = (delegate* unmanaged[Stdcall]<void*, void*, int>)componentVt[3];
            var terminate = (delegate* unmanaged[Stdcall]<void*, int>)componentVt[4];
            var setActive = (delegate* unmanaged[Stdcall]<void*, byte, int>)componentVt[11];

            Console.WriteLine($"initialize -> 0x{initialize(component, null):X8}");

            Guid processorIid = IIds.IAudioProcessor;
            void* processor = null;
            queryComponent(component, &processorIid, &processor);

            Guid controllerIid = IIds.IEditController;
            void* controller = null;
            queryComponent(component, &controllerIid, &controller);

            if (processor == null || controller == null)
            {
                Console.Error.WriteLine("processor/controller missing");
                terminate(component);
                releaseComponent(component);
                releaseFactory(factory);
                return 6;
            }

            nint* processorVt = Vtable.Of(processor);
            var releaseProcessor = (delegate* unmanaged[Stdcall]<void*, uint>)processorVt[2];
            var canProcessSampleSize = (delegate* unmanaged[Stdcall]<void*, int, int>)processorVt[5];
            var setupProcessing = (delegate* unmanaged[Stdcall]<void*, ProcessSetup*, int>)processorVt[7];
            var setProcessing = (delegate* unmanaged[Stdcall]<void*, byte, int>)processorVt[8];
            var process = (delegate* unmanaged[Stdcall]<void*, ProcessData*, int>)processorVt[9];

            nint* controllerVt = Vtable.Of(controller);
            var releaseController = (delegate* unmanaged[Stdcall]<void*, uint>)controllerVt[2];
            var setParamNormalized = (delegate* unmanaged[Stdcall]<void*, uint, double, int>)controllerVt[15];

            int can32 = canProcessSampleSize(processor, SampleSizes.Sample32);
            int can64 = canProcessSampleSize(processor, SampleSizes.Sample64);
            Console.WriteLine($"canProcessSampleSize: 32=0x{can32:X8} 64=0x{can64:X8}");
            if (can32 != Result.Ok || can64 != Result.Ok)
            {
                Console.Error.WriteLine("plugin does not accept both 32-bit and 64-bit buffers");
                releaseController(controller);
                releaseProcessor(processor);
                terminate(component);
                releaseComponent(component);
                releaseFactory(factory);
                return 7;
            }

            ProcessSetup setup = default;
            setup.ProcessMode = ProcessModes.Realtime;
            setup.SymbolicSampleSize = SampleSizes.Sample64;
            setup.MaxSamplesPerBlock = BlockRunner.Frames;
            setup.SampleRate = 48000.0;
            int setupHr = setupProcessing(processor, &setup);
            Console.WriteLine($"setupProcessing(64) -> 0x{setupHr:X8}");
            if (setupHr != Result.Ok)
            {
                releaseController(controller);
                releaseProcessor(processor);
                terminate(component);
                releaseComponent(component);
                releaseFactory(factory);
                return 8;
            }

            setActive(component, 1);
            setProcessing(processor, 1);

            setParamNormalized(controller, 0, 0.5);
            bool pass = BlockRunner.Run64(process, processor, 0.8, 0.8);

            setParamNormalized(controller, 0, 0.25);
            pass &= BlockRunner.Run64(process, processor, 0.8, 0.8 * Math.Pow(10.0, -12.0 / 20.0));

            setProcessing(processor, 0);
            setActive(component, 0);
            releaseController(controller);
            releaseProcessor(processor);
            terminate(component);
            releaseComponent(component);
            releaseFactory(factory);

            if (NativeLibrary.TryGetExport(library, "ExitDll", out nint exitDll))
                Console.WriteLine($"ExitDll -> {((delegate* unmanaged[Stdcall]<byte>)exitDll)()}");

            Console.WriteLine($"64-bit processing -> {(pass ? "PASS" : "FAIL")}");
            return pass ? 0 : 9;
        }
        finally
        {
            NativeLibrary.Free(library);
        }
    }
}
