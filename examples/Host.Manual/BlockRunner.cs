using Vst3.Interop;

namespace Host.Manual;

internal static unsafe class BlockRunner
{
    public const int Frames = 128;

    public static bool Run(
        delegate* unmanaged[Stdcall]<void*, ProcessData*, int> process,
        void* processor,
        float input,
        float expected,
        void* events = null,
        bool withSidechain = false,
        float sidechain = 0.0f,
        void* changes = null)
    {
        float[] inLeft = new float[Frames];
        float[] inRight = new float[Frames];
        float[] outLeft = new float[Frames];
        float[] outRight = new float[Frames];
        float[] sideLeft = new float[Frames];
        float[] sideRight = new float[Frames];

        Array.Fill(inLeft, input);
        Array.Fill(inRight, input);
        Array.Fill(sideLeft, sidechain);
        Array.Fill(sideRight, sidechain);

        fixed (float* pInLeft = inLeft, pInRight = inRight, pOutLeft = outLeft, pOutRight = outRight,
               pSideLeft = sideLeft, pSideRight = sideRight)
        {
            float** inChannels = stackalloc float*[2];
            inChannels[0] = pInLeft;
            inChannels[1] = pInRight;

            float** outChannels = stackalloc float*[2];
            outChannels[0] = pOutLeft;
            outChannels[1] = pOutRight;

            float** sideChannels = stackalloc float*[2];
            sideChannels[0] = pSideLeft;
            sideChannels[1] = pSideRight;

            AudioBusBuffers* buses = stackalloc AudioBusBuffers[2];

            AudioBusBuffers inputBus = default;
            inputBus.NumChannels = 2;
            inputBus.ChannelBuffers32 = inChannels;
            buses[0] = inputBus;

            if (withSidechain)
            {
                AudioBusBuffers sideBus = default;
                sideBus.NumChannels = 2;
                sideBus.ChannelBuffers32 = sideChannels;
                buses[1] = sideBus;
            }

            AudioBusBuffers outputBus = default;
            outputBus.NumChannels = 2;
            outputBus.ChannelBuffers32 = outChannels;

            ProcessData data = default;
            data.ProcessMode = ProcessModes.Realtime;
            data.SymbolicSampleSize = SampleSizes.Sample32;
            data.NumSamples = Frames;
            data.NumInputs = withSidechain ? 2 : 1;
            data.NumOutputs = 1;
            data.Inputs = buses;
            data.Outputs = &outputBus;
            data.InputEvents = events;
            data.InputParameterChanges = changes;

            int hr = process(processor, &data);

            bool pass = true;
            for (int i = 0; i < Frames; i++)
            {
                if (MathF.Abs(outLeft[i] - expected) > 1e-4f || MathF.Abs(outRight[i] - expected) > 1e-4f)
                {
                    pass = false;
                    break;
                }
            }

            Console.WriteLine(
                $"  process hr=0x{hr:X8} out={outLeft[0]:0.000} expected={expected:0.000} -> {(pass ? "PASS" : "FAIL")}");
            return pass;
        }
    }

    public static bool Run64(
        delegate* unmanaged[Stdcall]<void*, ProcessData*, int> process,
        void* processor,
        double input,
        double expected,
        void* changes = null)
    {
        double[] inLeft = new double[Frames];
        double[] inRight = new double[Frames];
        double[] outLeft = new double[Frames];
        double[] outRight = new double[Frames];

        Array.Fill(inLeft, input);
        Array.Fill(inRight, input);

        fixed (double* pInLeft = inLeft, pInRight = inRight, pOutLeft = outLeft, pOutRight = outRight)
        {
            double** inChannels = stackalloc double*[2];
            inChannels[0] = pInLeft;
            inChannels[1] = pInRight;

            double** outChannels = stackalloc double*[2];
            outChannels[0] = pOutLeft;
            outChannels[1] = pOutRight;

            AudioBusBuffers inputBus = default;
            inputBus.NumChannels = 2;
            inputBus.ChannelBuffers64 = inChannels;

            AudioBusBuffers outputBus = default;
            outputBus.NumChannels = 2;
            outputBus.ChannelBuffers64 = outChannels;

            ProcessData data = default;
            data.ProcessMode = ProcessModes.Realtime;
            data.SymbolicSampleSize = SampleSizes.Sample64;
            data.NumSamples = Frames;
            data.NumInputs = 1;
            data.NumOutputs = 1;
            data.Inputs = &inputBus;
            data.Outputs = &outputBus;
            data.InputParameterChanges = changes;

            int hr = process(processor, &data);

            bool pass = true;
            for (int i = 0; i < Frames; i++)
            {
                if (Math.Abs(outLeft[i] - expected) > 1e-9 || Math.Abs(outRight[i] - expected) > 1e-9)
                {
                    pass = false;
                    break;
                }
            }

            Console.WriteLine(
                $"  process64 hr=0x{hr:X8} out={outLeft[0]:0.000000} expected={expected:0.000000} -> {(pass ? "PASS" : "FAIL")}");
            return pass;
        }
    }

    public static float RunInstrument(
        delegate* unmanaged[Stdcall]<void*, ProcessData*, int> process,
        void* processor,
        void* events)
    {
        float[] left = new float[Frames];
        float[] right = new float[Frames];

        fixed (float* pLeft = left, pRight = right)
        {
            float** channels = stackalloc float*[2];
            channels[0] = pLeft;
            channels[1] = pRight;

            AudioBusBuffers outputBus = default;
            outputBus.NumChannels = 2;
            outputBus.ChannelBuffers32 = channels;

            ProcessData data = default;
            data.ProcessMode = ProcessModes.Realtime;
            data.SymbolicSampleSize = SampleSizes.Sample32;
            data.NumSamples = Frames;
            data.NumInputs = 0;
            data.NumOutputs = 1;
            data.Inputs = null;
            data.Outputs = &outputBus;
            data.InputEvents = events;

            int hr = process(processor, &data);

            float peak = 0.0f;
            for (int i = 0; i < Frames; i++)
            {
                float value = MathF.Abs(left[i]);
                if (value > peak)
                    peak = value;

                value = MathF.Abs(right[i]);
                if (value > peak)
                    peak = value;
            }

            Console.WriteLine($"  synth process hr=0x{hr:X8} peak={peak:0.000}");
            return peak;
        }
    }
}
