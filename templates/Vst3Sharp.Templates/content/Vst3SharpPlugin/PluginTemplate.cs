using Vst3;

namespace PluginTemplate;

#if (instrument)
[VstPlugin("PluginTemplate", Vendor = "VendorName", Kind = PluginKind.Instrument)]
public sealed partial class PluginTemplatePlugin : AudioPlugin
{
    [Parameter("Level", Min = 0.0, Max = 1.0, Default = 0.5)]
    private readonly FloatParameter _level = new();

    private double _sampleRate = 48000.0;
    private double _phase;
    private double _increment;
    private float _amplitude;
    private float _envelope;
    private bool _gate;

    public override void OnSetup(double sampleRate, int maxBlockSize) => _sampleRate = sampleRate;

    protected override void Process(AudioContext context)
    {
        var output = context.Output(0);
        if (output.ChannelCount == 0)
            return;

        foreach (var e in context.Events)
        {
            if (e.IsNoteOn)
            {
                _increment = 2.0 * Math.PI * 440.0 * Math.Pow(2.0, (e.Pitch - 69) / 12.0) / _sampleRate;
                _amplitude = Math.Clamp(e.Velocity, 0.0f, 1.0f);
                _gate = true;
            }
            else if (e.IsNoteOff)
            {
                _gate = false;
            }
        }

        var mono = output[0];
        float level = (float)_level.Value;
        for (int i = 0; i < mono.Length; i++)
        {
            _envelope += ((_gate ? 1.0f : 0.0f) - _envelope) * 0.001f;
            mono[i] = (float)Math.Sin(_phase) * _envelope * _amplitude * level;

            _phase += _increment;
            if (_phase >= 2.0 * Math.PI)
                _phase -= 2.0 * Math.PI;
        }

        for (int channel = 1; channel < output.ChannelCount; channel++)
            mono.CopyTo(output[channel]);
    }
}
#else
[VstPlugin("PluginTemplate", Vendor = "VendorName")]
public sealed partial class PluginTemplatePlugin : AudioPlugin
{
    [Parameter("Gain", Unit = "dB", Min = -24, Max = 24, Default = 0)]
    private readonly FloatParameter _gain = new();

    protected override void Process(AudioContext context)
    {
        var input = context.Input(0);
        var output = context.Output(0);
        float gain = MathF.Pow(10.0f, (float)_gain.Value / 20.0f);

        foreach (var channel in output.Channels)
        {
            var source = input[channel.Index];
            for (int i = 0; i < channel.Length; i++)
                channel[i] = source[i] * gain;
        }
    }
}
#endif
