# 已知缺口

## 音频处理

- 默认按 32-bit float 处理。插件在 `AudioPlugin` 中 override `SupportsDoublePrecision => true` 后，可按 64-bit double 处理（`AudioContext.IsDouble` + `Input64`/`Output64`）；低层 `AudioProcessor` 同样通过 `SupportsDoublePrecision` 与 `ProcessContext.SymbolicSampleSize` 支持。未开启时由宿主转换。
- 不支持采样级自动化，自动化按音频块生效。
- 事件仅解析 note on/off，不包含 MIDI CC 等语义。
- `getParamStringByValue` 仅返回数字，单位由宿主显示。

## 线程与内存

- 编辑器回调与音频线程之间未做同步。
- 播放路径不分配，但 GC 不是硬实时；长时间运行与 UI 压力测试尚未完成。
- 每个插件实例包含独立的 .NET 运行时，内存占用高于等价的 C++ 插件。

## 编辑器

- 默认使用随包 Noto Sans（拉丁）与 Noto Sans SC（中文）；`EditorFont` 可换成任意 TTF/OTF/TTC，或关闭随包字体改用系统字体。没有主题系统，颜色逐次传给 `UiCanvas`。
- DPI 缩放已支持：视图实现 `IPlugViewContentScaleSupport`（宿主倍率优先），否则按 `GetDpiForWindow` 取窗口 DPI；编辑器内部使用逻辑单位，倍率作为画布变换应用。窗口尺寸仍固定（`canResize` 返回 false），缩放只随 DPI 与宿主倍率变化。
- 绘制原语覆盖矩形、圆角矩形、描边、圆、弧、任意路径（填充/描边）、图片、文字、圆角投影与路径投影，另有渐变填充（线性/径向/扫描）、任意路径裁剪、带高斯模糊的透明度图层与变换栈；未封装的效果可直接用 `UiCanvas.Native` 拿 `SKCanvas`。
- 渐变只支持两色，不支持多色标与颜色插值模式；纹理平铺、`SKColorFilter`、文字排版（text blob、路径文字）仍需自己用 `Native` 画。
- 没有图片解码与缓存：`Image` 接收调用方持有的 `SKImage`，加载与生命周期由作者管理。
- 界面没有脏区重绘，仍是定时整帧重画，这放大了 `SaveLayer` 类原语的代价：模糊层要额外分配一张离屏表面再做一次高斯，投影同样走 `SaveLayer`，大面积或叠多层时会掉帧。
- IME 未实现。

## 平台与工具链

- 仅支持 Windows x64。
- 无 NuGet 包与 `dotnet new` 模板，只能通过项目引用使用。
- 无独立托管 API（仅有测试宿主）、无预设格式。
- Cubase / Nuendo 未测试。
