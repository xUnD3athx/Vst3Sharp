# 插件 API

[English](api.md) | **简体中文**

## 目录

- [命名空间](#命名空间)
- [类型一览](#类型一览)
- [Vst3](#vst3)
  - [AudioPlugin](#audioplugin)
  - [AudioContext](#audiocontext)
  - [AudioBuffer / AudioChannel](#audiobuffer--audiochannel)
  - [FloatParameter](#floatparameter)
  - [MidiEvent](#midievent)
  - [特性](#特性)
- [总线布局](#总线布局)
- [参数行为](#参数行为)
  - [ParameterCollection](#parametercollection)
- [生成器](#生成器)
- [编辑器](#编辑器)
  - [EditorView](#editorview)
  - [EditorFont](#editorfont)
  - [UiCanvas](#uicanvas)
  - [UiGradient](#uigradient)
  - [输入](#输入)
- [底层接口](#底层接口)

## 命名空间

| 命名空间 | 内容 | 使用场景 |
| --- | --- | --- |
| `Vst3` | 作者 API：`AudioPlugin`、`AudioContext`、`FloatParameter`、`MidiEvent`、特性 | 编写插件 |
| `Vst3.Plugin` | 框架实现：`AudioProcessor`、`PluginDescriptor`、`ParameterCollection` | 绕过生成器，或直接使用底层基类 |
| `Vst3.Editor` | 编辑器：`EditorView`、`UiCanvas`、输入类型（`Vst3.Editor` 程序集） | 实现自定义界面 |
| `Vst3.Interop` | 原始 VST3 ABI：结构体、vtable、结果码 | 直接实现 VST3 接口 |

## 类型一览

| 类型 | 命名空间 | 用途 |
| --- | --- | --- |
| `AudioPlugin` | `Vst3` | 插件基类 |
| `AudioContext` | `Vst3` | 一个音频块 |
| `AudioBuffer`、`AudioChannel` | `Vst3` | 32-bit 总线与声道 |
| `AudioBuffer64`、`AudioChannel64` | `Vst3` | 64-bit 总线与声道 |
| `AudioSampleSize` | `Vst3` | `Float32` / `Float64` 块格式 |
| `FloatParameter` | `Vst3` | 参数字段句柄 |
| `MidiEvent`、`MidiEventKind` | `Vst3` | MIDI 事件 |
| `PluginKind` | `Vst3` | `Effect` / `Instrument` |
| `VstPluginAttribute`、`ParameterAttribute` | `Vst3` | 生成器输入 |
| `EditorView` | `Vst3.Editor` | 编辑器基类 |
| `EditorFont`、`EditorGlyphRange` | `Vst3.Editor` | TTF/OTF/TTC 字体配置 |
| `UiCanvas`、`UiColor`、`UiGradient` | `Vst3.Editor` | 绘制 |
| `UiInput`、`UiPointerEvent`、`UiWheelEvent`、`UiKeyEvent` | `Vst3.Editor` | 输入 |
| `UiKey`、`UiMouseButton`、`UiModifiers`、`UiPointerAction` | `Vst3.Editor` | 输入枚举 |
| `AudioProcessor`、`ProcessContext` | `Vst3.Plugin` | 底层 DSP 基类 |
| `PluginDescriptor`、`ParameterDescriptor` | `Vst3.Plugin` | 手动构造的描述符 |
| `ParameterCollection` | `Vst3.Plugin` | 参数存储 |
| `PluginViewContext`、`IPluginViewFactory` | `Vst3.Plugin` | 自定义视图工厂 |
| `Vst3Plugin` | `Vst3.Plugin` | 模块入口 |

## Vst3

### AudioPlugin

| 成员 | 签名 | 说明 |
| --- | --- | --- |
| `Process` | `protected abstract void Process(AudioContext context)` | 抽象方法；在音频线程执行 |
| `OnSetup` | `virtual void OnSetup(double sampleRate, int maxBlockSize)` | 对应 `setupProcessing` |
| `OnActivated` | `virtual void OnActivated(bool active)` | 对应 `setActive` |
| `OnTerminate` | `virtual void OnTerminate()` | 销毁前调用 |
| `Parameters` | `protected ParameterCollection Parameters { get; }` | 本实例的参数 |
| `SampleSize` | `AudioSampleSize` | 宿主为本次 setup 选择的格式 |
| `SupportsDoublePrecision` | `virtual bool` | 默认 `false`；返回 `true` 以接受 64-bit 块 |
| `LatencySamples` | `virtual int` | 默认 `0`；上报给宿主的延迟（样本），对应 `getLatencySamples` |
| `TailSamples` | `virtual int` | 默认 `0`；尾音长度，返回负值表示无限尾音（`kInfiniteTail`） |
| `NotifyLatencyChanged` | `protected void NotifyLatencyChanged()` | 运行期延迟变化后通知宿主重读（`restartComponent`） |
| `DeclareParameters` | `virtual IReadOnlyList<ParameterDescriptor>` | 由生成器实现 |
| `BindParameters` | `virtual void BindParameters()` | 由生成器实现 |

一个 VST3 实例对应一个插件对象。除 `Process` 外，其余回调均在宿主主线程执行。

### 延迟与尾音

`LatencySamples` 是插件从输入到输出的额外延迟，宿主读到后会对该轨道做补偿。做块处理的插件（STFT、FFT 卷积、前瞻压缩）返回 hop 或帧长：

```csharp
public override int LatencySamples => FftSize;
public override int TailSamples => FftSize;
```

宿主在 `setupProcessing` 之后读取一次。若延迟在运行期变化（例如 FFT 帧长跟着参数走），改完之后调用 `NotifyLatencyChanged()`，框架会调 `IComponentHandler::restartComponent(kLatencyChanged)`，宿主随即重新查询。`TailSamples` 返回负值表示无限尾音，对应 `kInfiniteTail`。低层 `AudioProcessor` 用同名的两个虚拟属性提供同样的信息。

### AudioContext

| 成员 | 签名 | 说明 |
| --- | --- | --- |
| `SampleCount` | `int` | 本块采样数 |
| `SampleSize` | `AudioSampleSize` | `Float32` 或 `Float64`，由宿主选择 |
| `IsDouble` | `bool` | 当前块是否为 64-bit |
| `Input` | `AudioBuffer Input(int bus)` | 32-bit 音频输入总线 |
| `Output` | `AudioBuffer Output(int bus)` | 32-bit 音频输出总线 |
| `Input64` | `AudioBuffer64 Input64(int bus)` | 64-bit 音频输入总线 |
| `Output64` | `AudioBuffer64 Output64(int bus)` | 64-bit 音频输出总线 |
| `Events` | `ReadOnlySpan<MidiEvent>` | 本块事件，保留原始 `SampleOffset` |

`ref struct`，仅在本次 `Process` 内有效。总线不存在或索引越界时返回 `ChannelCount == 0` 的空 buffer。64-bit 块中 32-bit 访问器返回空 buffer，反之亦然。框架不按事件偏移切分音频块，事件的处理时机由 `Process` 决定。

需要接受 64-bit 块时，override `SupportsDoublePrecision` 并按 `IsDouble` 分支：

```csharp
public override bool SupportsDoublePrecision => true;

protected override void Process(AudioContext context)
{
    if (context.IsDouble)
    {
        var output = context.Output64(0);
        foreach (var channel in output.Channels)
            for (int i = 0; i < channel.Length; i++)
                channel[i] = 0.0;
        return;
    }

    var output32 = context.Output(0);
    // 32-bit 路径
}
```

保持默认 `false` 时，`canProcessSampleSize(64)` 返回 false，宿主会在调用插件前转换为 32-bit。

### AudioBuffer / AudioChannel

| `AudioBuffer` | 说明 |
| --- | --- |
| `ChannelCount` | 声道数 |
| `this[int channel]` | `Span<float>`，越界返回空 |
| `Channels` | 可 `foreach` 遍历，元素为 `AudioChannel` |

| `AudioChannel` | 说明 |
| --- | --- |
| `Index` | 声道索引 |
| `Length` | 采样数 |
| `Samples` | `Span<float>` |
| `this[int i]` | 读写单个采样 |

| `AudioBuffer64` | 说明 |
| --- | --- |
| `ChannelCount` | 声道数 |
| `this[int channel]` | `Span<double>`，越界返回空 |
| `Channels` | 可 `foreach` 遍历，元素为 `AudioChannel64` |

| `AudioChannel64` | 说明 |
| --- | --- |
| `Index` | 声道索引 |
| `Length` | 采样数 |
| `Samples` | `Span<double>` |
| `this[int i]` | 读写单个采样 |

框架同时支持 32-bit float 与 64-bit double 处理块。插件通过 `SupportsDoublePrecision` 开启 64-bit；`AudioContext.SampleSize`（或 `IsDouble`）用于选择对应的 buffer 类型。

### FloatParameter

| 成员 | 签名 | 说明 |
| --- | --- | --- |
| `Normalized` | `double` | 0–1，供自动化与宿主读写 |
| `Value` | `double` | 工程值，按 `Min`/`Max` 映射 |
| `Linear` | `float` | `(float)Value`，用于乘系数 |

字段初始化时创建，生成器在构造后绑定；绑定前读取结果为 0。

### MidiEvent

| 成员 | 签名 | 说明 |
| --- | --- | --- |
| `Kind` | `MidiEventKind` | `Other` / `NoteOn` / `NoteOff` |
| `SampleOffset` | `int` | 块内偏移 |
| `Channel` | `int` | MIDI 声道 |
| `Pitch` | `int` | 0–127 |
| `Velocity` | `float` | 0–1 |
| `IsNoteOn` / `IsNoteOff` | `bool` | 对 `Kind` 的便捷判断 |

仅解析 note on/off；其余事件为 `Other`，`Pitch` 和 `Velocity` 为 0。

### 特性

`[VstPlugin(name)]`：

| 字段 | 说明 | 默认值 |
| --- | --- | --- |
| `Vendor` | 开发商 | `"Unknown"` |
| `Version` | 版本 | `"1.0.0"` |
| `Url` | 网址 | `""` |
| `Email` | 联系邮箱 | `""` |
| `SubCategories` | 分类 | Effect 为 `Fx`，Instrument 为 `Instrument\|Synth` |
| `Kind` | 插件类型 | `PluginKind.Effect` |
| `Editor` | 自定义 `EditorView` 类型 | `null`（默认面板） |

`[Parameter(name)]`：

| 字段 | 说明 | 默认值 |
| --- | --- | --- |
| `ShortTitle` | 短标题 | `null`（使用名称） |
| `Unit` | 单位，仅显示 | `""` |
| `Min` | 最小值 | `0` |
| `Max` | 最大值 | `1.0` |
| `Default` | 默认值 | `0` |
| `Steps` | 步进数，仅元数据 | `0`（连续） |
| `CanAutomate` | 是否可自动化 | `true` |

生成器处理 `partial`、非泛型、非嵌套类；每个程序集只暴露一个 `[VstPlugin]` 类；`[Parameter]` 字段为实例上的 `FloatParameter`。

## 总线布局

| `Kind` | 音频输入 | 音频输出 | 事件输入 |
| --- | --- | --- | --- |
| `Effect` | 0 Input、1 Sidechain（立体声，Aux，默认不激活） | 0 Output（立体声） | 无 |
| `Instrument` | 无 | 0 Output（立体声） | 0 MIDI In（16 声道） |

仅支持立体声排列。

## 参数行为

- 参数 ID 按字段声明顺序分配（0、1、…）。发布后调整字段顺序将导致旧工程的参数错位。
- `Steps` 与 `Unit` 仅影响宿主显示，不参与量化。
- 自动化按音频块生效：每个参数仅取队列中的最后一个点，并在 `Process` 之前写入。
- 状态仅保存规范化参数值（magic + 参数个数 + 每个参数一个 double）。参数个数变化后，旧状态将被拒绝，`setState` 返回 false。
- UI 与自动化直接写入参数数组，未加锁。

### ParameterCollection

| 成员 | 签名 |
| --- | --- |
| `Count` | `int` |
| `GetDescriptor` | `ParameterDescriptor GetDescriptor(int index)` |
| `IndexOf` | `int IndexOf(uint id)` |
| `GetNormalized` | `double GetNormalized(int index)` / `(uint id)` |
| `SetNormalized` | `void SetNormalized(int index, double value)` / `(uint id, double)` |
| `ToPlain` | `double ToPlain(int index, double normalized)` |
| `ToNormalized` | `double ToNormalized(int index, double plain)` |

## 生成器

生成器为 `partial` 类生成 `DeclareParameters`、`BindParameters`，并输出 `<类名>.Vst3.g.cs`：

- `Vst3Module` 导出 `GetPluginFactory`、`InitDll`、`ExitDll`。
- Class GUID 取 `SHA-256("Vst3Sharp/" + Vendor + "/" + Name)` 的前 16 字节；修改 `Vendor` 或 `Name` 将改变 GUID。
- 引用 `Vst3.Editor` 时自动挂载默认面板；指定 `Editor = typeof(...)` 时改用自定义编辑器。
- 参数 ID 按字段声明顺序分配。

诊断：

| ID | 原因 |
| --- | --- |
| VST3001 | 程序集中存在多个 `[VstPlugin]` |
| VST3002 | 类未继承 `AudioPlugin` |
| VST3003 | `[Parameter]` 字段不是 `FloatParameter` |
| VST3004 | 类未标记 `partial` |
| VST3005 | 泛型类或嵌套类 |
| VST3006 | `[Parameter]` 字段是 static |
| VST3007 | `Editor` 指定的类型未继承 `EditorView` |
| VST3008 | `Editor` 指定的类型缺少公共无参构造 |

## 编辑器

未指定 `Editor` 时使用默认面板：每个参数一行，包含标题、滑杆与工程值，并支持滚轮调整。

自定义编辑器继承 `EditorView`，并通过 `[VstPlugin]` 指定：

```csharp
[VstPlugin("MySynth", Vendor = "Acme", Editor = typeof(MyEditor))]
public sealed partial class MyPlugin : AudioPlugin { ... }

public sealed class MyEditor : EditorView
{
    public override void OnRender(UiCanvas ui)
    {
        ui.Rect(0, 0, ui.Width, ui.Height, new UiColor(24, 24, 28));
        ui.Circle(80, 80, 40, new UiColor(64, 132, 220));
        ui.Text(24, 140, "Hello", new UiColor(230, 230, 236), 18);
    }

    public override void OnPointerDown(in UiPointerEvent e) { /* 命中测试 */ }
}
```

### EditorView

| 成员 | 签名 |
| --- | --- |
| `Context` | `PluginViewContext` |
| `Input` | `UiInput` |
| `Width` / `Height` | `int` |
| `Parameters` | `protected ParameterCollection` |
| `SetParameter` | `protected void SetParameter(uint id, double normalized)`，同时通知宿主 |
| `BeginEdit` / `EndEdit` | `protected void BeginEdit(uint id)` / `EndEdit(uint id)` |
| `OnAttach` / `OnDetach` | `protected internal virtual` |
| `OnRender` | `virtual void OnRender(UiCanvas canvas)` |
| `OnPointerDown` / `OnPointerUp` / `OnPointerMove` | `virtual void ... (in UiPointerEvent e)` |
| `OnWheel` | `virtual void OnWheel(in UiWheelEvent e)` |
| `OnKey` | `virtual void OnKey(in UiKeyEvent e)` |
| `OnText` | `virtual void OnText(char c)` |
| `OnFocusChanged` | `virtual void OnFocusChanged(bool focused)` |
| `OnResize` | `virtual void OnResize(int width, int height)` |

### DPI 与内容缩放

视图实现了 `IPlugViewContentScaleSupport`：宿主可在 attach 前后调用 `setContentScaleFactor`，并在窗口移动到不同缩放的显示器时再次调用。插件返回 `kResultTrue`，`getSize` 上报缩放后的尺寸，并通过 `IPlugFrame::resizeView` 请求宿主调整窗口；宿主不调用时，缩放因子取自 `GetDpiForWindow`（Windows 10 1607+，更老系统回退到设备 DPI）。

编辑器侧的一切都使用**逻辑单位**（与设备无关的像素）：

| 接口 | 单位 |
| --- | --- |
| `EditorView.Width` / `Height`、`OnResize` | 逻辑 |
| `UiPointerEvent`、`UiWheelEvent`、`UiInput` 坐标 | 逻辑 |
| `UiCanvas` 参数、`Width` / `Height`、`MeasureText` | 逻辑 |
| `UiCanvas.Text(size)` | 逻辑；0 表示当前字号 |
| `EditorFont.PixelSize` | 逻辑；直接作为字号使用 |

因此同一份布局在 100%、150%、200% 或宿主缩放倍率下都能正确显示：框架把倍率作为 Skia 画布变换应用，文字与几何图形按设备分辨率栅格化，而不是被拉伸。需要时可用 `UiCanvas.Scale` 读取当前倍率；与宿主交换的尺寸（`getSize`、`onSize`）仍是物理像素。

离线截图可用环境变量 `VST3SHARP_EDITOR_SCALE` 强制指定倍率并跳过 DPI 查询（例如 `1.5`）。

### EditorFont

编辑器默认使用随插件发布的 **Noto Sans**（`Fonts/NotoSans-Regular.ttf`）；字形范围为中日韩时改用 **Noto Sans SC**（`Fonts/NotoSansSC-Regular.ttf`），它同时覆盖拉丁字形。两者均为 SIL OFL 1.1，可随插件分发。需要换字体、换字号或换字形范围时，在首次打开编辑器前配置：

```csharp
using Vst3.Editor;

static GainPlugin()
{
    EditorFont.UseFile(
        @"C:\Windows\Fonts\msyh.ttc",
        pixelSize: 16,
        glyphRange: EditorGlyphRange.ChineseSimplified);
}
```

| 成员 | 说明 |
| --- | --- |
| `UseFile(path, pixelSize = 16, glyphRange = Default, faceIndex = 0)` | 选择字体文件并设置字号、字形范围、TTC 中的字体序号 |
| `FilePath` | 字体路径；相对路径按插件模块目录解析；为空时使用随包字体 |
| `PixelSize` | 基础字号（逻辑像素）；默认 16 |
| `GlyphRange` | `EditorGlyphRange`：`Default`、`Latin`、`Greek`、`Cyrillic`、`ChineseSimplified`、`ChineseFull`、`Japanese`、`Korean`、`Thai`、`Vietnamese`；只用于决定加载哪个随包字体文件 |
| `FaceIndex` | TTC 集合中的字体序号，单字体文件为 0 |
| `UseBundledFont` | 未指定 `FilePath` 时是否使用随包字体，默认 `true`；设为 `false` 使用系统字体 |
| `Reset()` | 恢复默认配置：随包字体、16 px、`Default` 范围 |

- 显式配置的文件不存在、扩展名不支持或文件头无效时回退到系统字体，不会让宿主崩溃；随包字体缺失时同样回退。
- `EditorGlyphRange` 不再限制能画什么：Skia 按需栅格化字形，字体里有的字符就能显示。范围只决定加载哪个随包字体文件——中日韩范围会选 Noto Sans SC。
- 字体里没有的字符会显示为空白方框，需要时用 `UseFile` 换成覆盖该字符的字体。
- 字体随插件发布：`Fonts/` 目录（含 `OFL-*.txt` 许可证）会进入 `.vst3` bundle；发布目录其他位置的 `.ttf` / `.otf` / `.ttc` 也会被复制。
- 字体许可：Noto Sans © Google LLC，Noto Sans SC © Adobe，均为 SIL OFL 1.1；保留字体名为 `Source`，子集未使用该名称。
- 离线诊断：环境变量 `VST3SHARP_FONT` 覆盖字体路径，`VST3SHARP_FONT_RANGE` 覆盖字形范围（如 `ChineseSimplified`）。

### UiCanvas

仅在 `OnRender` 内有效，坐标与尺寸使用逻辑单位（与设备无关的像素）。画布已经带上 DPI/缩放变换，参数原样传入即可。

形状可填纯色 `UiColor` 或 `UiGradient`。裁剪、图层与变换共用一个保存栈；渲染器在 `OnRender` 结束后按栈计数恢复到本帧起点。

| 方法 | 签名 |
| --- | --- |
| `Width` / `Height` | `float`，逻辑单位 |
| `Scale` | `float`；每个逻辑单位对应的物理像素 |
| `Native` | `SKCanvas`；封装未覆盖的效果（颜色矩阵、text blob、纹理平铺）可用它直接画 |
| `Rect` | `Rect(x, y, width, height, UiColor)` 或 `(…, UiGradient)` |
| `RoundRect` | `RoundRect(x, y, width, height, radius, UiColor)` 或 `(…, UiGradient)` |
| `RectOutline` | `RectOutline(x, y, width, height, UiColor, thickness = 1, radius = 0)` 或 `(…, UiGradient, …)` |
| `Circle` | `Circle(centerX, centerY, radius, UiColor, filled = true)` 或 `(…, UiGradient)` |
| `Line` | `Line(x1, y1, x2, y2, UiColor, thickness = 1)` |
| `Arc` | `Arc(centerX, centerY, radius, startDegrees, sweepDegrees, UiColor, thickness = 1, roundCaps = false)`；角度以 +x 为 0 顺时针计，`-225, 270` 就是从右下到左下的旋钮行程 |
| `Path` | `Path(Action<SKPath> build, UiColor)` 或 `(…, UiGradient)`，填充程序构造的路径 |
| `PathOutline` | `PathOutline(Action<SKPath> build, UiColor, thickness = 1, roundCaps = false)` |
| `Image` | `Image(SKImage, x, y, width, height, opacity = 1, cornerRadius = 0)` |
| `Shadow` | `Shadow(x, y, width, height, radius, offsetX, offsetY, sigma, UiColor)` 或 `Shadow(Action<SKPath> build, …)`；只画投影，需画在形状之前；`sigma` 为高斯模糊半径，约为视觉模糊的一半 |
| `Text` | `Text(x, y, string, UiColor, size = 0)`，`y` 是文本框顶部而不是基线 |
| `MeasureText` | `Vector2 MeasureText(string, size = 0)`，返回宽度与字体行高 |
| `PushClip` / `PopClip` | `PushClip(x, y, width, height)` 或 `PushClip(Action<SKPath>, antialias = true)`，配 `PopClip()`，可嵌套 |
| `PushLayer` / `PopLayer` | `PushLayer(opacity = 1, blurSigma = 0)` 配 `PopLayer()`；区间内的绘制作为一个整体合成，重叠处不会叠加两次透明度，`blurSigma` 对该整体做一次高斯模糊 |
| `PushBlur` | `PushBlur(sigma)`，只做模糊的图层，等价于 `PushLayer(1, sigma)` |
| `Save` / `Restore` | 保存与恢复整个状态，包含变换 |
| `Translate` / `Rotate` / `ScaleBy` | `Translate(dx, dy)`、`Rotate(degrees)`、`Rotate(degrees, centerX, centerY)`、`ScaleBy(factor)` / `ScaleBy(sx, sy)`；叠加在 DPI 变换之上 |

`Path`、`PathOutline`、`PushClip(Action<SKPath>)` 与两个 `Shadow` 重载传入的是可复用的 `SKPath`：构造完几何后画布立即绘制或裁剪并重置它，下一次调用继续用同一块缓冲。不要保留该引用，需要留存时复制到自己的 `SKPath`。`SKPath` 与 `SKImage` 来自 SkiaSharp，编辑器程序集已引用，并会传递到插件工程。

`UiColor` 另有 `WithAlpha(byte)`、`Fade(float)`、`Lerp(UiColor, float)`，便于派生同色系。

`blurSigma` 先把区间内容画到离屏表面，按该半径做一次高斯模糊，再合成到父层。默认值 0 表示不滤波。

```csharp
ui.PushLayer(0.32f, 10.0f);   // 不透明度 0.32，高斯 sigma 10
ui.Circle(cx, cy, radius + 8, new UiColor(0, 190, 255, 220));
ui.PopLayer();
```

### UiGradient

两色渐变，坐标为逻辑单位。按值比较，相同参数共用同一份缓存的 shader。

| 工厂 | 签名 |
| --- | --- |
| `Linear` | `Linear(x0, y0, x1, y1, from, to, tile = Clamp)`，沿两点连线铺开 |
| `Vertical` | `Vertical(x, y, width, height, top, bottom)`，从上到下的 `Linear` 简写 |
| `Horizontal` | `Horizontal(x, y, width, height, left, right)`，从左到右的 `Linear` 简写 |
| `Radial` | `Radial(centerX, centerY, radius, inner, outer, tile = Clamp)` |
| `Sweep` | `Sweep(centerX, centerY, from, to)`，绕圆心扫过一圈，不平铺 |

```csharp
ui.RoundRect(x, y, w, h, 10.0f, UiGradient.Vertical(x, y, w, h, new UiColor(42, 42, 50), new UiColor(24, 24, 30)));
ui.Circle(cx, cy, 54.0f, UiGradient.Radial(cx - 18, cy - 20, 68, new UiColor(78, 78, 92), new UiColor(20, 20, 26)));
```

渐变坐标随画布变换。shader 缓存上限 64 条，满后整体清空。

### 输入

| `UiPointerEvent` | 说明 |
| --- | --- |
| `Action` | `UiPointerAction.Move` / `Down` / `Up` |
| `Button` | 发生变化的按键；Move 事件为 `None` |
| `X` / `Y` | 视区坐标 |
| `Modifiers` | `UiModifiers` 位标志 |
| `Position` | `Vector2` |

`UiWheelEvent`：`X`、`Y`、`Delta`（1 为一格向上）、`Modifiers`、`Position`。

`UiKeyEvent`：`Key`（`UiKey`）、`VirtualKey`、`IsDown`、`IsRepeat`、`Modifiers`。

`UiInput`：`MouseX`、`MouseY`、`MousePosition`、`Modifiers`、`WheelDelta`、`IsDown(UiMouseButton)`。

框架在按下至抬起期间保持鼠标捕获，拖出窗口后仍可接收 Move 事件。Move 事件不包含按键状态，按键状态通过 `Input.IsDown` 查询。框架不提供控件树，命中测试、布局与焦点管理由插件作者负责。键盘仅映射常用键，IME 尚未实现。

## 底层接口

不使用生成器时，`PluginDescriptor` 由插件自行构造，模块导出、`[UnmanagedCallersOnly]` 与 `Vst3Plugin.Configure` 也由插件提供。

| `PluginDescriptor` | 默认值 |
| --- | --- |
| `Name` | 必填 |
| `ClassId` | 必填；GUID 由插件保证稳定 |
| `Vendor` | `"Unknown"` |
| `Url` / `Email` | `""` |
| `Category` | `"Audio Module Class"` |
| `SubCategories` | `"Fx"` |
| `Version` | `"1.0.0"` |
| `Parameters` | `null` |
| `CreateProcessor` | `null` |
| `Kind` | `Effect` |
| `ViewFactory` | `null` |
| `CreatePlugin` | `null` |

| `ParameterDescriptor` | 默认值 |
| --- | --- |
| `Id` | 必填 |
| `Title` | 必填 |
| `ShortTitle` / `Units` | `""` |
| `Min` / `Max` / `Default` | `0` / `1.0` / `0` |
| `StepCount` | `0` |
| `Flags` | `ParameterFlags.CanAutomate` |

`AudioProcessor` 是更底层的 DSP 基类：

| 成员 | 签名 |
| --- | --- |
| `Parameters` | `ParameterCollection` |
| `SampleRate` | `double` |
| `MaxBlockSize` | `int` |
| `SymbolicSampleSize` | `int`；`SampleSizes.Sample32` / `Sample64` |
| `SupportsDoublePrecision` | `virtual bool`；默认 `false` |
| `SetupProcessing` | `virtual void SetupProcessing(double sampleRate, int maxBlockSize)` |
| `SetActive` | `virtual void SetActive(bool active)` |
| `Terminate` | `virtual void Terminate()` |
| `Process` | `abstract void Process(in ProcessContext context)` |

`ProcessContext` 直接暴露 `AudioBusBuffers*`、`Event*`、`InputBusCount`、`OutputBusCount`、`EventCount` 与 `SymbolicSampleSize`，另有 `Input(int)` / `Output(int)` 返回 `Vst3.Plugin.AudioBuffer`，`Input64(int)` / `Output64(int)` 返回 `Vst3.Plugin.AudioBuffer64`。该命名空间下的 `AudioBuffer` 类型仅提供 `ChannelCount` 和索引器，不提供 `Channels`。

`IPluginViewFactory.CreateView(PluginViewContext context)` 返回任意 `IPlugView*`；该方式下的窗口、输入与渲染由实现方处理。
