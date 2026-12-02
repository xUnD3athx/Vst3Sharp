# Vst3Sharp Templates

## Install

```powershell
dotnet new install Vst3Sharp.Templates
```

Uninstall: `dotnet new uninstall Vst3Sharp.Templates`

## Usage

```powershell
dotnet new vst3sharp -n MyGain                      # gain effect
dotnet new vst3sharp -n MySynth --instrument        # single-voice sine synth
dotnet new vst3sharp -n MyGain --vendor "Acme"      # set the vendor name
```

After generating the project:

```powershell
dotnet publish MyGain -c Release -r win-x64
```

The output is at `MyGain\bin\Release\net10.0\win-x64\publish\MyGain.vst3\Contents\x86_64-win\MyGain.vst3`.

## Dependencies

The generated project references `Vst3Sharp 0.1.0`, which is restored from nuget.org. No extra configuration is needed.
