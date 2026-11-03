using Vst3.Interop;

namespace Vst3.Plugin;

public unsafe ref struct ProcessContext
{
    public int SampleCount;
    public int InputBusCount;
    public int OutputBusCount;

    /// <summary>VST3 symbolic sample size: <see cref="SampleSizes.Sample32"/> or <see cref="SampleSizes.Sample64"/>.</summary>
    public int SymbolicSampleSize;

    public AudioBusBuffers* Inputs;
    public AudioBusBuffers* Outputs;
    public Event* Events;
    public int EventCount;

    /// <summary>32-bit input bus. Returns an empty buffer in a 64-bit block.</summary>
    public AudioBuffer Input(int index) =>
        SymbolicSampleSize == SampleSizes.Sample32 && Inputs != null && (uint)index < (uint)InputBusCount
            ? new AudioBuffer(&Inputs[index], SampleCount)
            : default;

    /// <summary>64-bit input bus. Returns an empty buffer in a 32-bit block.</summary>
    public AudioBuffer64 Input64(int index) =>
        SymbolicSampleSize == SampleSizes.Sample64 && Inputs != null && (uint)index < (uint)InputBusCount
            ? new AudioBuffer64(&Inputs[index], SampleCount)
            : default;

    /// <summary>32-bit output bus. Returns an empty buffer in a 64-bit block.</summary>
    public AudioBuffer Output(int index) =>
        SymbolicSampleSize == SampleSizes.Sample32 && Outputs != null && (uint)index < (uint)OutputBusCount
            ? new AudioBuffer(&Outputs[index], SampleCount)
            : default;

    /// <summary>64-bit output bus. Returns an empty buffer in a 32-bit block.</summary>
    public AudioBuffer64 Output64(int index) =>
        SymbolicSampleSize == SampleSizes.Sample64 && Outputs != null && (uint)index < (uint)OutputBusCount
            ? new AudioBuffer64(&Outputs[index], SampleCount)
            : default;
}

/// <summary>Span-based view over one 32-bit audio bus. Author code rarely needs pointers.</summary>
public readonly unsafe ref struct AudioBuffer
{
    private readonly AudioBusBuffers* _bus;
    private readonly int _sampleCount;

    internal AudioBuffer(AudioBusBuffers* bus, int sampleCount)
    {
        _bus = bus;
        _sampleCount = bus != null && bus->NumChannels > 0 ? sampleCount : 0;
    }

    public int ChannelCount => _sampleCount > 0 ? _bus->NumChannels : 0;

    public Span<float> this[int channel]
    {
        get
        {
            if (_sampleCount <= 0 || (uint)channel >= (uint)_bus->NumChannels)
                return Span<float>.Empty;

            return new Span<float>(_bus->ChannelBuffers32[channel], _sampleCount);
        }
    }
}

/// <summary>Span-based view over one 64-bit audio bus. Author code rarely needs pointers.</summary>
public readonly unsafe ref struct AudioBuffer64
{
    private readonly AudioBusBuffers* _bus;
    private readonly int _sampleCount;

    internal AudioBuffer64(AudioBusBuffers* bus, int sampleCount)
    {
        _bus = bus;
        _sampleCount = bus != null && bus->NumChannels > 0 ? sampleCount : 0;
    }

    public int ChannelCount => _sampleCount > 0 ? _bus->NumChannels : 0;

    public Span<double> this[int channel]
    {
        get
        {
            if (_sampleCount <= 0 || (uint)channel >= (uint)_bus->NumChannels)
                return Span<double>.Empty;

            return new Span<double>(_bus->ChannelBuffers64[channel], _sampleCount);
        }
    }
}

/// <summary>Base class for the DSP part of a plugin. Runs on the audio thread.</summary>
public abstract unsafe class AudioProcessor
{
    public ParameterCollection Parameters { get; internal set; } = null!;

    public double SampleRate { get; internal set; }

    public int MaxBlockSize { get; internal set; }

    /// <summary>VST3 symbolic sample size selected by the host for the current setup.</summary>
    public int SymbolicSampleSize { get; internal set; } = SampleSizes.Sample32;

    /// <summary>
    /// Return <c>true</c> to accept 64-bit process blocks. The default advertises 32-bit only
    /// and lets the host convert. When enabled, <see cref="Process"/> must read
    /// <see cref="ProcessContext.SymbolicSampleSize"/> and use <see cref="ProcessContext.Input64"/> /
    /// <see cref="ProcessContext.Output64"/> for the 64-bit path.
    /// </summary>
    public virtual bool SupportsDoublePrecision => false;

    /// <summary>
    /// Delay this processor adds between input and output, in samples. Reported through
    /// <c>IAudioProcessor::getLatencySamples</c>.
    /// </summary>
    public virtual int LatencySamples => 0;

    /// <summary>
    /// Signal the processor keeps producing after the input goes silent, in samples.
    /// A negative value means an endless tail (VST3 <c>kInfiniteTail</c>).
    /// </summary>
    public virtual int TailSamples => 0;

    public virtual void SetupProcessing(double sampleRate, int maxBlockSize)
    {
    }

    public virtual void SetActive(bool active)
    {
    }

    public virtual void Terminate()
    {
    }

    public abstract void Process(in ProcessContext context);
}
