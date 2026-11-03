using Vst3;

namespace Plugin.Fft;

/// <summary>
/// Spectral low-pass built on a 1024-point STFT: Hann window, 50 % overlap, per-bin gain.
/// </summary>
/// <remarks>
/// The example exists to show a plugin with real latency. An output block is only complete once
/// its whole analysis window has arrived, so the plugin reports one frame of delay
/// (<see cref="LatencySamples"/>) and lets the host compensate. Dry signal is delayed by the same
/// amount before mixing, so the blend stays phase aligned.
/// </remarks>
[VstPlugin("SpectralFilter", Vendor = "UnD3ath", SubCategories = "Fx|Filter")]
public sealed partial class SpectralFilterPlugin : AudioPlugin
{
    private const int FftSize = 1024;
    private const int HopSize = FftSize / 2;
    private const int Mask = FftSize - 1;
    private const int AccumulatorSize = FftSize * 2;
    private const int AccumulatorMask = AccumulatorSize - 1;

    [Parameter("Cutoff", Unit = "Hz", Min = 20.0, Max = 20000.0, Default = 1200.0)]
    private readonly FloatParameter _cutoff = new();

    [Parameter("Mix", Min = 0.0, Max = 1.0, Default = 1.0)]
    private readonly FloatParameter _mix = new();

    private readonly FftTransform _fft = new(FftSize);
    private readonly float[] _window = new float[FftSize];
    private readonly float[] _gain = new float[FftSize / 2 + 1];
    private readonly ChannelState[] _channels = { new(), new() };

    private float _sampleRate = 48000.0f;

    public SpectralFilterPlugin()
    {
        // Periodic Hann: sums to exactly 1 with a hop of N/2, so overlap-add reconstructs exactly.
        for (int i = 0; i < FftSize; i++)
            _window[i] = 0.5f - 0.5f * MathF.Cos(2.0f * MathF.PI * i / FftSize);
    }

    public override int LatencySamples => FftSize;

    public override int TailSamples => FftSize;

    public override void OnSetup(double sampleRate, int maxBlockSize)
    {
        _sampleRate = (float)sampleRate;
        Reset();
    }

    public override void OnActivated(bool active)
    {
        if (active)
            Reset();
    }

    protected override void Process(AudioContext context)
    {
        var output = context.Output(0);
        if (output.ChannelCount == 0)
            return;

        int samples = context.SampleCount;
        if (samples <= 0)
            return;

        var input = context.Input(0);
        UpdateGains((float)_cutoff.Value);
        float mix = (float)_mix.Value;

        foreach (var channel in output.Channels)
        {
            var destination = channel.Samples;

            // The bus is stereo; leaving wider layouts untouched is better than writing garbage.
            if (channel.Index >= _channels.Length)
            {
                destination.Clear();
                continue;
            }

            var state = _channels[channel.Index];
            var source = input.ChannelCount > channel.Index ? input[channel.Index] : Span<float>.Empty;

            for (int i = 0; i < samples; i++)
            {
                float x = i < source.Length ? source[i] : 0.0f;
                int slot = state.Slot;

                float dry = state.Dry[slot];
                state.Dry[slot] = x;
                state.Slot = (slot + 1) & Mask;

                state.History[state.HistoryPos] = x;
                state.HistoryPos = (state.HistoryPos + 1) & Mask;

                if (++state.HopFill == HopSize)
                {
                    state.HopFill = 0;
                    ProcessFrame(state);
                }

                destination[i] = state.Wet[slot] * mix + dry * (1.0f - mix);
            }
        }
    }

    /// <summary>
    /// Window, transform, filter and overlap-add one frame. Writes <see cref="HopSize"/> finished
    /// samples into the wet ring; the slot being read by the sample loop is never touched.
    /// </summary>
    private void ProcessFrame(ChannelState state)
    {
        int start = state.HistoryPos;
        for (int i = 0; i < FftSize; i++)
        {
            state.Real[i] = state.History[(start + i) & Mask] * _window[i];
            state.Imag[i] = 0.0f;
        }

        _fft.Forward(state.Real, state.Imag);

        for (int k = 0; k <= FftSize / 2; k++)
        {
            float gain = _gain[k];
            state.Real[k] *= gain;
            state.Imag[k] *= gain;

            if (k > 0 && k < FftSize / 2)
            {
                int mirror = FftSize - k;
                state.Real[mirror] *= gain;
                state.Imag[mirror] *= gain;
            }
        }

        _fft.Inverse(state.Real, state.Imag);

        // The frame covers [block-1, block+1); the block that just became complete is the
        // first half of that window, so only the leading hop is final.
        for (int i = 0; i < FftSize; i++)
            state.Accumulator[(state.AccumulatorPos + i) & AccumulatorMask] += state.Real[i];

        if (state.Block >= 0)
        {
            int wetStart = state.WetPos;
            for (int i = 0; i < HopSize; i++)
            {
                int reader = (state.AccumulatorPos + i) & AccumulatorMask;
                state.Wet[(wetStart + i) & Mask] = state.Accumulator[reader];
                state.Accumulator[reader] = 0.0f;
            }
        }

        state.AccumulatorPos = (state.AccumulatorPos + HopSize) & AccumulatorMask;
        state.WetPos = (state.WetPos + HopSize) & Mask;
        state.Block++;
    }

    private void UpdateGains(float cutoff)
    {
        float binHz = _sampleRate / FftSize;
        for (int k = 0; k <= FftSize / 2; k++)
        {
            float frequency = k * binHz;

            // A one-bin cosine taper keeps the brick wall from ringing across the spectrum.
            if (frequency <= cutoff - binHz)
                _gain[k] = 1.0f;
            else if (frequency >= cutoff + binHz)
                _gain[k] = 0.0f;
            else
                _gain[k] = 0.5f + 0.5f * MathF.Cos((frequency - cutoff + binHz) / (2.0f * binHz) * MathF.PI);
        }
    }

    private void Reset()
    {
        foreach (var channel in _channels)
            channel.Reset();
    }

    /// <summary>Per-channel STFT state. Everything is allocated up front; resets reuse the buffers.</summary>
    private sealed class ChannelState
    {
        public readonly float[] History = new float[FftSize];
        public readonly float[] Real = new float[FftSize];
        public readonly float[] Imag = new float[FftSize];
        public readonly float[] Accumulator = new float[AccumulatorSize];
        public readonly float[] Wet = new float[FftSize];
        public readonly float[] Dry = new float[FftSize];

        public int HistoryPos;
        public int HopFill;
        public int AccumulatorPos;
        public int WetPos;
        public int Slot;
        public int Block;

        public ChannelState() => Reset();

        public void Reset()
        {
            Array.Clear(History);
            Array.Clear(Real);
            Array.Clear(Imag);
            Array.Clear(Accumulator);
            Array.Clear(Wet);
            Array.Clear(Dry);

            HistoryPos = 0;
            HopFill = 0;
            Slot = 0;
            Block = -1;

            // Both cursors start one hop before time zero: the first frame covers [-hop, hop).
            AccumulatorPos = AccumulatorSize - HopSize;
            WetPos = FftSize - HopSize;
        }
    }
}
