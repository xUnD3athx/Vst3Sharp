using Vst3;

namespace Plugin.Gain;

[VstPlugin("Gain", Vendor = "UnD3ath")]
public sealed partial class GainPlugin : AudioPlugin
{
    [Parameter("Gain", Unit = "dB", Min = -24, Max = 24, Default = 0)]
    private readonly FloatParameter _gain = new();

    public override bool SupportsDoublePrecision => true;

    protected override void Process(AudioContext context)
    {
        if (context.IsDouble)
        {
            var input = context.Input64(0);
            var output = context.Output64(0);
            double gain = Math.Pow(10.0, _gain.Value / 20.0);

            foreach (var channel in output.Channels)
            {
                var source = input[channel.Index];
                for (int i = 0; i < channel.Length; i++)
                    channel[i] = source[i] * gain;
            }

            return;
        }

        var input32 = context.Input(0);
        var output32 = context.Output(0);
        float gain32 = MathF.Pow(10.0f, (float)_gain.Value / 20.0f);

        foreach (var channel in output32.Channels)
        {
            var source = input32[channel.Index];
            for (int i = 0; i < channel.Length; i++)
                channel[i] = source[i] * gain32;
        }
    }
}
