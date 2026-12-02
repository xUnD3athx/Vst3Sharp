# Vst3Sharp

**English** | [简体中文](docs/README.zh-CN.md)

Vst3Sharp lets you write VST3 plugins in C#. NativeAOT compiles them straight into native DLLs, so you skip the .NET runtime. You write no C++, CMake, or vtable code.

Both 32-bit float and 64-bit double process blocks are supported. 64-bit is opt-in per plugin.

# Environment

Windows x64 · Linux x64 · .NET 10

## Install

Add the package to a plugin project:

```bash
dotnet add package Vst3Sharp --version 0.1.1
```

Or install the project template and generate a plugin from it:

```bash
dotnet new install Vst3Sharp.Templates
dotnet new vst3sharp -n MyGain                 # gain effect
dotnet new vst3sharp -n MySynth --instrument   # single-voice sine synth
```

## Build

```bash
dotnet build Vst3Sharp.slnx
dotnet publish YourPlugin -c Release -r your-os
```
## Example plugin

```csharp
using Vst3;     // use Vst3Sharp

[VstPlugin("Gain", Vendor = "Acme", Version = "1.0.0")]
public sealed partial class GainPlugin : AudioPlugin    // declare a VST3 plugin
{
    [Parameter("Gain", Unit = "dB", Min = -24, Max = 24, Default = 0)]
    private readonly FloatParameter _gain = new();      // declare a parameter

    // audio processing
    protected override void Process(AudioContext context)
    {
        var output = context.Output(0);
        var input = context.Input(0);

        foreach (var channel in output.Channels)
        {
            var source = input[channel.Index];
            for (int i = 0; i < channel.Length; i++)
                channel[i] = source[i] * _gain.Linear;
        }
    }
}
```
- Attributes used in the example
### VstPlugin
| Field | Description | Default |
| --- | --- | --- |
| Vendor | Plugin vendor | `"Unknown"` |
| Version | Plugin version | `"1.0.0"` |
| Url | Plugin URL | `""` |
| Email | Contact email | `""` |
| SubCategories | Plugin categories | `Fx` for Effect, `Instrument\|Synth` for Instrument |
| Kind | Plugin kind ( Effect or Instrument ) | `Effect` |
### Parameter
| Field | Description | Default |
| --- | --- | --- |
| ShortTitle | Short title | `null` (falls back to the name) |
| Unit | Parameter unit | `""` |
| Min | Minimum value | `0` |
| Max | Maximum value | `1.0` |
| Default | Default value | `0` |
| Steps | Step size | `0` (continuous) |
| CanAutomate | Whether the parameter can be automated | `true` |
## Docs

- [Plugin API reference](docs/api.md)
