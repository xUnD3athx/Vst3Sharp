# Vst3Sharp 模板

## 安装

```powershell
dotnet new install Vst3Sharp.Templates
```

卸载：`dotnet new uninstall Vst3Sharp.Templates`

## 使用

```powershell
dotnet new vst3sharp -n MyGain                      # 增益效果器
dotnet new vst3sharp -n MySynth --instrument        # 单声部正弦合成器
dotnet new vst3sharp -n MyGain --vendor "Acme"      # 指定厂商名
```

生成后：

```powershell
dotnet publish MyGain -c Release -r win-x64
```

产物在 `MyGain\bin\Release\net10.0\win-x64\publish\MyGain.vst3\Contents\x86_64-win\MyGain.vst3`。

## 依赖

生成的工程引用 `Vst3Sharp 0.1.0`，会从 nuget.org 还原，无需额外配置。
