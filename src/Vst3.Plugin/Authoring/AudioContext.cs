using Vst3.Interop;

namespace Vst3;

/// <summary>Sample format of the current process block.</summary>
public enum AudioSampleSize
{
    /// <summary>32-bit floating point (VST3 <c>kSample32</c>).</summary>
    Float32 = 0,

    /// <summary>64-bit floating point (VST3 <c>kSample64</c>).</summary>
    Float64 = 1,
}

/// <summary>Safe, allocation-free audio view over one process block.</summary>
public readonly unsafe ref struct AudioContext
{
    private readonly AudioBusBuffers* _inputs;
    private readonly int _inputCount;
    private readonly AudioBusBuffers* _outputs;
    private readonly int _outputCount;
    private readonly MidiEvent* _events;
    private readonly int _eventCount;
    private readonly int _sampleSize;

    internal AudioContext(
        int sampleCount,
        AudioBusBuffers* inputs,
        int inputCount,
        AudioBusBuffers* outputs,
        int outputCount,
        MidiEvent* events,
        int eventCount,
        int sampleSize)
    {
        SampleCount = sampleCount;
        _inputs = inputs;
        _inputCount = inputCount;
        _outputs = outputs;
        _outputCount = outputCount;
        _events = events;
        _eventCount = eventCount;
        _sampleSize = sampleSize;
    }

    public int SampleCount { get; }

    /// <summary>
    /// Format selected by the host for this block. Match it with <see cref="AudioSampleSize"/>:
    /// read/write through <see cref="Input"/> / <see cref="Output"/> for 32-bit, or
    /// <see cref="Input64"/> / <see cref="Output64"/> for 64-bit.
    /// </summary>
    public AudioSampleSize SampleSize =>
        _sampleSize == SampleSizes.Sample64 ? AudioSampleSize.Float64 : AudioSampleSize.Float32;

    /// <summary>True when the host supplied 64-bit double buffers.</summary>
    public bool IsDouble => _sampleSize == SampleSizes.Sample64;

    /// <summary>32-bit audio input bus. Returns an empty buffer in a 64-bit block.</summary>
    public AudioBuffer Input(int bus) =>
        _sampleSize == SampleSizes.Sample32 && _inputs != null && (uint)bus < (uint)_inputCount
            ? new AudioBuffer(&_inputs[bus], SampleCount)
            : default;

    /// <summary>64-bit audio input bus. Returns an empty buffer in a 32-bit block.</summary>
    public AudioBuffer64 Input64(int bus) =>
        _sampleSize == SampleSizes.Sample64 && _inputs != null && (uint)bus < (uint)_inputCount
            ? new AudioBuffer64(&_inputs[bus], SampleCount)
            : default;

    /// <summary>32-bit audio output bus. Returns an empty buffer in a 64-bit block.</summary>
    public AudioBuffer Output(int bus) =>
        _sampleSize == SampleSizes.Sample32 && _outputs != null && (uint)bus < (uint)_outputCount
            ? new AudioBuffer(&_outputs[bus], SampleCount)
            : default;

    /// <summary>64-bit audio output bus. Returns an empty buffer in a 32-bit block.</summary>
    public AudioBuffer64 Output64(int bus) =>
        _sampleSize == SampleSizes.Sample64 && _outputs != null && (uint)bus < (uint)_outputCount
            ? new AudioBuffer64(&_outputs[bus], SampleCount)
            : default;

    public ReadOnlySpan<MidiEvent> Events =>
        _eventCount > 0 ? new ReadOnlySpan<MidiEvent>(_events, _eventCount) : ReadOnlySpan<MidiEvent>.Empty;
}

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

    public ChannelList Channels => new(this);

    public readonly ref struct ChannelList
    {
        private readonly AudioBuffer _buffer;

        internal ChannelList(AudioBuffer buffer) => _buffer = buffer;

        public Enumerator GetEnumerator() => new(_buffer);

        public ref struct Enumerator
        {
            private readonly AudioBuffer _buffer;
            private int _index;

            internal Enumerator(AudioBuffer buffer)
            {
                _buffer = buffer;
                _index = -1;
            }

            public AudioChannel Current => new(_buffer[_index], _index);

            public bool MoveNext()
            {
                _index++;
                return _index < _buffer.ChannelCount;
            }
        }
    }
}

public readonly ref struct AudioChannel
{
    private readonly Span<float> _samples;

    internal AudioChannel(Span<float> samples, int index)
    {
        _samples = samples;
        Index = index;
    }

    public int Index { get; }

    public int Length => _samples.Length;

    public Span<float> Samples => _samples;

    public float this[int index]
    {
        get => _samples[index];
        set => _samples[index] = value;
    }
}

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

    public ChannelList Channels => new(this);

    public readonly ref struct ChannelList
    {
        private readonly AudioBuffer64 _buffer;

        internal ChannelList(AudioBuffer64 buffer) => _buffer = buffer;

        public Enumerator GetEnumerator() => new(_buffer);

        public ref struct Enumerator
        {
            private readonly AudioBuffer64 _buffer;
            private int _index;

            internal Enumerator(AudioBuffer64 buffer)
            {
                _buffer = buffer;
                _index = -1;
            }

            public AudioChannel64 Current => new(_buffer[_index], _index);

            public bool MoveNext()
            {
                _index++;
                return _index < _buffer.ChannelCount;
            }
        }
    }
}

public readonly ref struct AudioChannel64
{
    private readonly Span<double> _samples;

    internal AudioChannel64(Span<double> samples, int index)
    {
        _samples = samples;
        Index = index;
    }

    public int Index { get; }

    public int Length => _samples.Length;

    public Span<double> Samples => _samples;

    public double this[int index]
    {
        get => _samples[index];
        set => _samples[index] = value;
    }
}
