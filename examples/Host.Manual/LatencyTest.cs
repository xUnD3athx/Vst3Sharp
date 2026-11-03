using System.Runtime.InteropServices;
using Vst3.Interop;

namespace Host.Manual;

/// <summary>
/// Latency and frequency-response check for block-processing plugins (examples/Plugin.Fft).
/// Feeds an impulse to prove the reported latency, then a passband and a stopband tone.
/// </summary>
internal static unsafe class LatencyTest
{
    private const int BlockSize = 128;
    private const int SampleRate = 48000;
    private const int Total = 8192;

    public static int Run(string path)
    {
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
                return 4;

            nint* factoryVt = Vtable.Of(factory);
            var releaseFactory = (delegate* unmanaged[Stdcall]<void*, uint>)factoryVt[2];
            var getClassInfo = (delegate* unmanaged[Stdcall]<void*, int, PClassInfo*, int>)factoryVt[5];
            var createInstance = (delegate* unmanaged[Stdcall]<void*, Guid*, Guid*, void**, int>)factoryVt[6];

            PClassInfo classInfo = default;
            getClassInfo(factory, 0, &classInfo);
            Guid classId = classInfo.Cid;

            Guid componentIid = IIds.IComponent;
            void* component = null;
            if (createInstance(factory, &classId, &componentIid, &component) != 0 || component == null)
            {
                Console.Error.WriteLine("createInstance failed");
                return 5;
            }

            int failures = 0;

            nint* componentVt = Vtable.Of(component);
            var queryInterface = (delegate* unmanaged[Stdcall]<void*, Guid*, void**, int>)componentVt[0];
            var initialize = (delegate* unmanaged[Stdcall]<void*, void*, int>)componentVt[3];
            var setActive = (delegate* unmanaged[Stdcall]<void*, byte, int>)componentVt[11];

            initialize(component, null);

            Guid processorIid = IIds.IAudioProcessor;
            void* processor = null;
            queryInterface(component, &processorIid, &processor);

            Guid controllerIid = IIds.IEditController;
            void* controller = null;
            queryInterface(component, &controllerIid, &controller);

            if (processor == null || controller == null)
            {
                Console.Error.WriteLine("QI for IAudioProcessor / IEditController failed");
                return 6;
            }

            nint* processorVt = Vtable.Of(processor);
            var getLatencySamples = (delegate* unmanaged[Stdcall]<void*, uint>)processorVt[6];
            var setupProcessing = (delegate* unmanaged[Stdcall]<void*, ProcessSetup*, int>)processorVt[7];
            var setProcessing = (delegate* unmanaged[Stdcall]<void*, byte, int>)processorVt[8];
            var process = (delegate* unmanaged[Stdcall]<void*, ProcessData*, int>)processorVt[9];
            var getTailSamples = (delegate* unmanaged[Stdcall]<void*, uint>)processorVt[10];

            nint* controllerVt = Vtable.Of(controller);
            var setParamNormalized = (delegate* unmanaged[Stdcall]<void*, uint, double, int>)controllerVt[15];

            ProcessSetup setup = default;
            setup.ProcessMode = ProcessModes.Realtime;
            setup.SymbolicSampleSize = SampleSizes.Sample32;
            setup.MaxSamplesPerBlock = BlockSize;
            setup.SampleRate = SampleRate;
            setupProcessing(processor, &setup);

            uint latency = getLatencySamples(processor);
            uint tail = getTailSamples(processor);
            Console.WriteLine($"getLatencySamples -> {latency}");
            Console.WriteLine($"getTailSamples -> {tail}");

            if (latency == 0)
            {
                Console.WriteLine("latency: FAIL (plugin reports no latency)");
                failures++;
            }

            setActive(component, 1);
            setProcessing(processor, 1);

            // Cutoff 500 Hz: normalized (500 - 20) / (20000 - 20).
            setParamNormalized(controller, 0, (500.0 - 20.0) / (20000.0 - 20.0));

            // 1. An impulse may only reach the output after the reported latency.
            var impulse = new float[Total];
            impulse[0] = 1.0f;
            var response = new float[Total];
            Send(process, processor, impulse, response);

            int firstNonZero = -1;
            for (int i = 0; i < Total; i++)
            {
                if (MathF.Abs(response[i]) > 0.0f)
                {
                    firstNonZero = i;
                    break;
                }
            }

            bool silentBeforeLatency = true;
            for (int i = 0; i < Math.Min((int)latency, Total); i++)
            {
                if (response[i] != 0.0f)
                {
                    silentBeforeLatency = false;
                    break;
                }
            }

            Console.WriteLine(
                $"impulse: first non-zero at {firstNonZero} (latency {latency}) -> {(silentBeforeLatency ? "PASS" : "FAIL")}");
            if (!silentBeforeLatency)
                failures++;

            // 2. 100 Hz sits far below the cutoff and must pass; 8 kHz must be rejected.
            double passed = MeasureTone(process, processor, setActive, component, 100.0);
            double stopped = MeasureTone(process, processor, setActive, component, 8000.0);

            const double expected = 0.5 / 1.41421356;
            bool passOk = Math.Abs(passed - expected) < expected * 0.05;
            bool stopOk = stopped < 0.005;

            Console.WriteLine($"100 Hz rms={passed:0.0000} expected≈{expected:0.0000} -> {(passOk ? "PASS" : "FAIL")}");
            Console.WriteLine($"8 kHz rms={stopped:0.0000} (stopband, cutoff 500 Hz) -> {(stopOk ? "PASS" : "FAIL")}");

            if (!passOk)
                failures++;
            if (!stopOk)
                failures++;

            setProcessing(processor, 0);
            setActive(component, 0);
            releaseFactory(factory);
            return failures == 0 ? 0 : 7;
        }
        finally
        {
            NativeLibrary.Free(library);
        }
    }

    private static double MeasureTone(
        delegate* unmanaged[Stdcall]<void*, ProcessData*, int> process,
        void* processor,
        delegate* unmanaged[Stdcall]<void*, byte, int> setActive,
        void* component,
        double frequency)
    {
        // Toggle the component so the plugin clears its STFT state between runs.
        setActive(component, 0);
        setActive(component, 1);

        var input = new float[Total];
        for (int i = 0; i < Total; i++)
            input[i] = 0.5f * MathF.Sin((float)(2.0 * Math.PI * frequency * i / SampleRate));

        var output = new float[Total];
        Send(process, processor, input, output);

        // Skip the ramp-in, measure the last quarter.
        int from = Total - Total / 4;
        double sum = 0.0;
        for (int i = from; i < Total; i++)
            sum += output[i] * (double)output[i];

        return Math.Sqrt(sum / (Total - from));
    }

    private static void Send(
        delegate* unmanaged[Stdcall]<void*, ProcessData*, int> process,
        void* processor,
        float[] input,
        float[] output)
    {
        var inLeft = new float[BlockSize];
        var inRight = new float[BlockSize];
        var outLeft = new float[BlockSize];
        var outRight = new float[BlockSize];

        fixed (float* pInLeft = inLeft, pInRight = inRight, pOutLeft = outLeft, pOutRight = outRight)
        {
            float** inChannels = stackalloc float*[2];
            inChannels[0] = pInLeft;
            inChannels[1] = pInRight;

            float** outChannels = stackalloc float*[2];
            outChannels[0] = pOutLeft;
            outChannels[1] = pOutRight;

            AudioBusBuffers inputBus = default;
            inputBus.NumChannels = 2;
            inputBus.ChannelBuffers32 = inChannels;

            AudioBusBuffers outputBus = default;
            outputBus.NumChannels = 2;
            outputBus.ChannelBuffers32 = outChannels;

            ProcessData data = default;
            data.ProcessMode = ProcessModes.Realtime;
            data.SymbolicSampleSize = SampleSizes.Sample32;
            data.NumSamples = BlockSize;
            data.NumInputs = 1;
            data.NumOutputs = 1;
            data.Inputs = &inputBus;
            data.Outputs = &outputBus;

            for (int offset = 0; offset + BlockSize <= Total; offset += BlockSize)
            {
                Array.Copy(input, offset, inLeft, 0, BlockSize);
                Array.Copy(input, offset, inRight, 0, BlockSize);

                process(processor, &data);

                Array.Copy(outLeft, 0, output, offset, BlockSize);
            }
        }
    }
}
