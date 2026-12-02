# Vst3Sharp

Write VST3 audio plugins in C#. NativeAOT compiles them straight into native modules — no .NET
runtime, no C++, no CMake, no vtable code.

- Windows x64 · Linux x64 · .NET 10
- 32-bit float and 64-bit double process blocks (64-bit is opt-in per plugin)
- Optional Skia-based software-rendered editor (`Vst3.Editor` is part of this package)
- Source generator included: the package ships `analyzers/dotnet/cs`, so plugin scaffolding is
  generated automatically once the package is referenced

## Install

The package is published from a local feed (folder on disk). Point NuGet at that folder, then add
the package:

```xml
<ItemGroup>
  <PackageReference Include="Vst3Sharp" Version="0.1.0" />
</ItemGroup>
```

Keep `NuGet.config` next to the plugin project if the feed is a local folder:

```xml
<configuration>
  <packageSources>
    <add key="vst3sharp-local" value="D:\path\to\artifacts\nupkg" />
  </packageSources>
</configuration>
```

## Plugin project

The package only brings the API. A plugin project still needs the NativeAOT publish shape:

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <OutputType>Library</OutputType>
    <PublishAot>true</PublishAot>
    <NativeLib>Shared</NativeLib>
    <StripSymbols>false</StripSymbols>
    <IsVst3Plugin>true</IsVst3Plugin>
    <Vst3BundleName>Gain</Vst3BundleName>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Vst3Sharp" Version="0.1.0" />
  </ItemGroup>
</Project>
```

`IsVst3Plugin` turns on the packaged `CreateVst3Bundle` target, which runs after `Publish` and
assembles:

```
publish/Gain.vst3/Contents/x86_64-win/Gain.vst3      # Windows
publish/Gain.vst3/Contents/x86_64-linux/Gain.so      # Linux
```

The editor fonts (`NotoSans`, `NotoSansSC`) are copied to `<output>/Fonts/` and into the bundle
automatically.

```bash
dotnet publish YourPlugin -c Release -r win-x64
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

### VstPlugin

| Field | Description | Default |
| --- | --- | --- |
| Vendor | Plugin vendor | `"Unknown"` |
| Version | Plugin version | `"1.0.0"` |
| Url | Plugin URL | `""` |
| Email | Contact email | `""` |
| SubCategories | Plugin categories | `Fx` for Effect, `Instrument\|Synth` for Instrument |
| Kind | Plugin kind (Effect or Instrument) | `Effect` |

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

## Package contents

| Path | What |
| --- | --- |
| `lib/net10.0/Vst3.Interop.dll` | VST3 ABI interop primitives |
| `lib/net10.0/Vst3.Plugin.dll` | Authoring API (attributes, `AudioPlugin`, `AudioContext`, parameters) |
| `lib/net10.0/Vst3.Editor.dll` | Skia software-rendering editor |
| `analyzers/dotnet/cs/Vst3.Plugin.Generator.dll` | Roslyn incremental generator |
| `buildTransitive/Vst3Sharp.targets` | VST3 bundle layout + editor fonts |
| `build/Fonts/` | Noto Sans, Noto Sans SC (SIL OFL) |
