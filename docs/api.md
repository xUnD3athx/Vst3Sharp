# Plugin API

**English** | [简体中文](api-Zh-CN.md)

## Contents

- [Namespaces](#namespaces)
- [Type overview](#type-overview)
- [Vst3](#vst3)
  - [AudioPlugin](#audioplugin)
  - [AudioContext](#audiocontext)
  - [AudioBuffer / AudioChannel](#audiobuffer--audiochannel)
  - [FloatParameter](#floatparameter)
  - [MidiEvent](#midievent)
  - [Attributes](#attributes)
- [Bus layout](#bus-layout)
- [Parameter behavior](#parameter-behavior)
  - [ParameterCollection](#parametercollection)
- [Generator](#generator)
- [Editor](#editor)
  - [EditorView](#editorview)
  - [EditorFont](#editorfont)
  - [UiCanvas](#uicanvas)
  - [UiGradient](#uigradient)
  - [Input](#input)
- [Low-level API](#low-level-api)

## Namespaces

| Namespace | Contents | Use |
| --- | --- | --- |
| `Vst3` | Author API: `AudioPlugin`, `AudioContext`, `FloatParameter`, `MidiEvent`, attributes | Writing plugins |
| `Vst3.Plugin` | Framework internals: `AudioProcessor`, `PluginDescriptor`, `ParameterCollection` | Bypassing the generator, or using the lower-level base class directly |
| `Vst3.Editor` | Editor: `EditorView`, `UiCanvas`, input types (`Vst3.Editor` assembly) | Custom interfaces |
| `Vst3.Interop` | Raw VST3 ABI: structs, vtables, result codes | Implementing VST3 interfaces directly |

## Type overview

| Type | Namespace | Purpose |
| --- | --- | --- |
| `AudioPlugin` | `Vst3` | Plugin base class |
| `AudioContext` | `Vst3` | One audio block |
| `AudioBuffer`, `AudioChannel` | `Vst3` | 32-bit bus and channel views |
| `AudioBuffer64`, `AudioChannel64` | `Vst3` | 64-bit bus and channel views |
| `AudioSampleSize` | `Vst3` | `Float32` / `Float64` block format |
| `FloatParameter` | `Vst3` | Parameter field handle |
| `MidiEvent`, `MidiEventKind` | `Vst3` | MIDI events |
| `PluginKind` | `Vst3` | `Effect` / `Instrument` |
| `VstPluginAttribute`, `ParameterAttribute` | `Vst3` | Generator input |
| `EditorView` | `Vst3.Editor` | Editor base class |
| `EditorFont`, `EditorGlyphRange` | `Vst3.Editor` | TTF/OTF/TTC font configuration |
| `UiCanvas`, `UiColor`, `UiGradient` | `Vst3.Editor` | Drawing |
| `UiInput`, `UiPointerEvent`, `UiWheelEvent`, `UiKeyEvent` | `Vst3.Editor` | Input |
| `UiKey`, `UiMouseButton`, `UiModifiers`, `UiPointerAction` | `Vst3.Editor` | Input enums |
| `AudioProcessor`, `ProcessContext` | `Vst3.Plugin` | Lower-level DSP base class |
| `PluginDescriptor`, `ParameterDescriptor` | `Vst3.Plugin` | Hand-built descriptors |
| `ParameterCollection` | `Vst3.Plugin` | Parameter storage |
| `PluginViewContext`, `IPluginViewFactory` | `Vst3.Plugin` | Custom view factories |
| `Vst3Plugin` | `Vst3.Plugin` | Module entry points |

## Vst3

### AudioPlugin

| Member | Signature | Notes |
| --- | --- | --- |
| `Process` | `protected abstract void Process(AudioContext context)` | Abstract; runs on the audio thread |
| `OnSetup` | `virtual void OnSetup(double sampleRate, int maxBlockSize)` | Maps to `setupProcessing` |
| `OnActivated` | `virtual void OnActivated(bool active)` | Maps to `setActive` |
| `OnTerminate` | `virtual void OnTerminate()` | Called before destruction |
| `Parameters` | `protected ParameterCollection Parameters { get; }` | Parameters for this instance |
| `SampleSize` | `AudioSampleSize` | Format selected by the host for the current setup |
| `SupportsDoublePrecision` | `virtual bool` | `false`; return `true` to accept 64-bit blocks |
| `LatencySamples` | `virtual int` | `0`; delay reported to the host in samples (`getLatencySamples`) |
| `TailSamples` | `virtual int` | `0`; tail length, negative means an endless tail (`kInfiniteTail`) |
| `NotifyLatencyChanged` | `protected void NotifyLatencyChanged()` | Asks the host to re-read latency after a runtime change |
| `DeclareParameters` | `virtual IReadOnlyList<ParameterDescriptor>` | Implemented by the generator |
| `BindParameters` | `virtual void BindParameters()` | Implemented by the generator |

One VST3 instance corresponds to one plugin object. All callbacks except `Process` run on the host's main thread.

### Latency and tail

`LatencySamples` is the extra delay between input and output; the host compensates the track with it. Block-processing plugins (STFT, FFT convolution, look-ahead) return their hop or frame length:

```csharp
public override int LatencySamples => FftSize;
public override int TailSamples => FftSize;
```

The host reads it once after `setupProcessing`. If latency changes at runtime — a frame size driven by a parameter, say — call `NotifyLatencyChanged()` afterwards: the framework calls `IComponentHandler::restartComponent(kLatencyChanged)` and the host queries again. A negative `TailSamples` means an endless tail (`kInfiniteTail`). The low-level `AudioProcessor` exposes the same two virtual properties.

### AudioContext

| Member | Signature | Notes |
| --- | --- | --- |
| `SampleCount` | `int` | Samples in this block |
| `SampleSize` | `AudioSampleSize` | `Float32` or `Float64`, selected by the host |
| `IsDouble` | `bool` | `true` for a 64-bit block |
| `Input` | `AudioBuffer Input(int bus)` | 32-bit audio input bus |
| `Output` | `AudioBuffer Output(int bus)` | 32-bit audio output bus |
| `Input64` | `AudioBuffer64 Input64(int bus)` | 64-bit audio input bus |
| `Output64` | `AudioBuffer64 Output64(int bus)` | 64-bit audio output bus |
| `Events` | `ReadOnlySpan<MidiEvent>` | Events in this block, retaining the original `SampleOffset` |

A `ref struct`, valid only within the current `Process` call. A missing bus or an out-of-range index returns an empty buffer with `ChannelCount == 0`. In a 64-bit block the 32-bit accessors return empty buffers, and vice versa. The framework does not split audio blocks by event offset; the processing point of each event is decided by `Process`.

To accept 64-bit blocks, override `SupportsDoublePrecision` and branch on `IsDouble`:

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
    // 32-bit path
}
```

With the default `false`, `canProcessSampleSize(64)` returns false and the host converts to 32-bit before calling the plugin.

### AudioBuffer / AudioChannel

| `AudioBuffer` | Notes |
| --- | --- |
| `ChannelCount` | Number of channels |
| `this[int channel]` | `Span<float>`; out-of-range indexes return an empty span |
| `Channels` | `foreach`-enumerable; elements are `AudioChannel` |

| `AudioChannel` | Notes |
| --- | --- |
| `Index` | Channel index |
| `Length` | Sample count |
| `Samples` | `Span<float>` |
| `this[int i]` | Reads or writes a single sample |

| `AudioBuffer64` | Notes |
| --- | --- |
| `ChannelCount` | Number of channels |
| `this[int channel]` | `Span<double>`; out-of-range indexes return an empty span |
| `Channels` | `foreach`-enumerable; elements are `AudioChannel64` |

| `AudioChannel64` | Notes |
| --- | --- |
| `Index` | Channel index |
| `Length` | Sample count |
| `Samples` | `Span<double>` |
| `this[int i]` | Reads or writes a single sample |

The framework supports both 32-bit float and 64-bit double process blocks. A plugin opts into 64-bit with `SupportsDoublePrecision`; `AudioContext.SampleSize` (or `IsDouble`) selects the matching buffer type.

### FloatParameter

| Member | Signature | Notes |
| --- | --- | --- |
| `Normalized` | `double` | 0–1; the value used by automation and the host |
| `Value` | `double` | Plain value, mapped through `Min`/`Max` |
| `Linear` | `float` | `(float)Value`, for use as a multiplier |

Created when the field is initialized and bound by the generator after construction; reads return 0 before binding.

### MidiEvent

| Member | Signature | Notes |
| --- | --- | --- |
| `Kind` | `MidiEventKind` | `Other` / `NoteOn` / `NoteOff` |
| `SampleOffset` | `int` | Offset within the block |
| `Channel` | `int` | MIDI channel |
| `Pitch` | `int` | 0–127 |
| `Velocity` | `float` | 0–1 |
| `IsNoteOn` / `IsNoteOff` | `bool` | Convenience checks on `Kind` |

Only note on/off are parsed; other events appear as `Other` with `Pitch` and `Velocity` set to 0.

### Attributes

`[VstPlugin(name)]`:

| Field | Notes | Default |
| --- | --- | --- |
| `Vendor` | Vendor | `"Unknown"` |
| `Version` | Version | `"1.0.0"` |
| `Url` | Website | `""` |
| `Email` | Contact email | `""` |
| `SubCategories` | Categories | `Fx` for Effect, `Instrument\|Synth` for Instrument |
| `Kind` | Plugin kind | `PluginKind.Effect` |
| `Editor` | Custom `EditorView` type | `null` (default panel) |

`[Parameter(name)]`:

| Field | Notes | Default |
| --- | --- | --- |
| `ShortTitle` | Short title | `null` (uses the name) |
| `Unit` | Unit; display only | `""` |
| `Min` | Minimum value | `0` |
| `Max` | Maximum value | `1.0` |
| `Default` | Default value | `0` |
| `Steps` | Step count; metadata only | `0` (continuous) |
| `CanAutomate` | Automatable | `true` |

The generator handles `partial`, non-generic, non-nested classes; each assembly exposes one `[VstPlugin]` class; `[Parameter]` fields are instance `FloatParameter`s.

## Bus layout

| `Kind` | Audio input | Audio output | Event input |
| --- | --- | --- | --- |
| `Effect` | 0 Input, 1 Sidechain (stereo, Aux, inactive by default) | 0 Output (stereo) | None |
| `Instrument` | None | 0 Output (stereo) | 0 MIDI In (16 channels) |

Stereo arrangements only.

## Parameter behavior

- Parameter IDs are assigned in field declaration order (0, 1, …). Changing field order after release misaligns the parameters of existing projects.
- `Steps` and `Unit` affect host display only; they do not quantize values.
- Automation applies per audio block: each parameter takes only the last point in its queue, written before `Process`.
- State stores normalized values only (magic + parameter count + one double per parameter). When the parameter count changes, the old state is rejected and `setState` returns false.
- UI and automation write the parameter array directly, without locking.

### ParameterCollection

| Member | Signature |
| --- | --- |
| `Count` | `int` |
| `GetDescriptor` | `ParameterDescriptor GetDescriptor(int index)` |
| `IndexOf` | `int IndexOf(uint id)` |
| `GetNormalized` | `double GetNormalized(int index)` / `(uint id)` |
| `SetNormalized` | `void SetNormalized(int index, double value)` / `(uint id, double)` |
| `ToPlain` | `double ToPlain(int index, double normalized)` |
| `ToNormalized` | `double ToNormalized(int index, double plain)` |

## Generator

The generator produces `DeclareParameters` and `BindParameters` for the `partial` class and emits `<ClassName>.Vst3.g.cs`:

- `Vst3Module` exports `GetPluginFactory`, `InitDll`, and `ExitDll`.
- The class GUID is the first 16 bytes of `SHA-256("Vst3Sharp/" + Vendor + "/" + Name)`; changing `Vendor` or `Name` changes the GUID.
- With a reference to `Vst3.Editor`, the default panel is attached automatically; `Editor = typeof(...)` selects the custom editor instead.
- Parameter IDs follow field declaration order.

Diagnostics:

| ID | Cause |
| --- | --- |
| VST3001 | More than one `[VstPlugin]` in the assembly |
| VST3002 | Class does not derive from `AudioPlugin` |
| VST3003 | `[Parameter]` field is not a `FloatParameter` |
| VST3004 | Class is not marked `partial` |
| VST3005 | Generic or nested class |
| VST3006 | `[Parameter]` field is static |
| VST3007 | Type named by `Editor` does not derive from `EditorView` |
| VST3008 | Type named by `Editor` has no public parameterless constructor |

## Editor

Without `Editor`, the default panel shows one row per parameter with a title, slider, and plain value, and supports wheel adjustment.

A custom editor derives from `EditorView` and is specified through `[VstPlugin]`:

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

    public override void OnPointerDown(in UiPointerEvent e) { /* hit testing */ }
}
```

### EditorView

| Member | Signature |
| --- | --- |
| `Context` | `PluginViewContext` |
| `Input` | `UiInput` |
| `Width` / `Height` | `int` |
| `Parameters` | `protected ParameterCollection` |
| `SetParameter` | `protected void SetParameter(uint id, double normalized)`; notifies the host |
| `BeginEdit` / `EndEdit` | `protected void BeginEdit(uint id)` / `EndEdit(uint id)` |
| `OnAttach` / `OnDetach` | `protected internal virtual` |
| `OnRender` | `virtual void OnRender(UiCanvas canvas)` |
| `OnPointerDown` / `OnPointerUp` / `OnPointerMove` | `virtual void ... (in UiPointerEvent e)` |
| `OnWheel` | `virtual void OnWheel(in UiWheelEvent e)` |
| `OnKey` | `virtual void OnKey(in UiKeyEvent e)` |
| `OnText` | `virtual void OnText(char c)` |
| `OnFocusChanged` | `virtual void OnFocusChanged(bool focused)` |
| `OnResize` | `virtual void OnResize(int width, int height)` |

### DPI and content scaling

The view implements `IPlugViewContentScaleSupport`: a host may call `setContentScaleFactor` right before or after attaching, and again when the window moves to a monitor with a different scale. The plugin replies `kResultTrue`, reports the scaled size from `getSize`, and asks for the new window size through `IPlugFrame::resizeView`; when the host never calls it, the factor comes from `GetDpiForWindow` (Windows 10 1607+; older systems fall back to the device caps value).

Everything the editor sees is in **logical units** (device-independent pixels):

| Surface | Unit |
| --- | --- |
| `EditorView.Width` / `Height`, `OnResize` | logical |
| `UiPointerEvent`, `UiWheelEvent`, `UiInput` positions | logical |
| `UiCanvas` arguments, `Width` / `Height`, `MeasureText` | logical |
| `UiCanvas.Text(size)` | logical; 0 uses the current font size |
| `EditorFont.PixelSize` | logical; used directly as the font size |

One layout therefore renders correctly at 100 %, 150 %, 200 %, or a host zoom factor. The framework maps logical units to physical pixels by applying the factor as a canvas transform, so text and geometry are rasterised at device resolution instead of being stretched. `UiCanvas.Scale` exposes the factor for the rare cases that need it; sizes exchanged with the host (`getSize`, `onSize`) stay physical pixels.

For offline snapshots, the `VST3SHARP_EDITOR_SCALE` environment variable forces the factor and skips the DPI query (for example `1.5`).

### EditorFont

The editor uses the bundled **Noto Sans** (`Fonts/NotoSans-Regular.ttf`) by default; CJK ranges select the bundled **Noto Sans SC** (`Fonts/NotoSansSC-Regular.ttf`) instead, which also covers Latin. Both are SIL OFL 1.1 and may ship with the plugin. To pick another file, size, or range, configure it before the first editor opens:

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

| Member | Notes |
| --- | --- |
| `UseFile(path, pixelSize = 16, glyphRange = Default, faceIndex = 0)` | Selects a font file and sets size, glyph range, and TTC face index |
| `FilePath` | Font path; relative paths resolve against the plugin module directory; empty uses the bundled fonts |
| `PixelSize` | Base size in logical pixels; defaults to 16 |
| `GlyphRange` | `EditorGlyphRange`: `Default`, `Latin`, `Greek`, `Cyrillic`, `ChineseSimplified`, `ChineseFull`, `Japanese`, `Korean`, `Thai`, `Vietnamese`; selects which bundled face is loaded |
| `FaceIndex` | Face index inside a TTC collection; 0 for single-face files |
| `UseBundledFont` | Whether to use the bundled fonts when `FilePath` is unset; defaults to `true`; set `false` to use the system font |
| `Reset()` | Restores the defaults: bundled fonts, 16 px, `Default` range |

- An explicitly configured file that is missing, has an unsupported extension, or has an invalid header falls back to the system font instead of bringing the host down; the same applies when the bundled fonts are absent.
- `EditorGlyphRange` no longer limits what can be drawn: Skia rasterises glyphs on demand, so any character the face carries renders. The range only decides which bundled face is loaded — a CJK range picks the Noto Sans SC file.
- Characters the loaded face does not carry render as blank boxes; use `UseFile` with a font that covers them.
- Fonts ship with the plugin: the `Fonts/` directory (including the `OFL-*.txt` licenses) is copied into the `.vst3` bundle, along with any `.ttf` / `.otf` / `.ttc` files in the publish root.
- Licensing: Noto Sans © Google LLC, Noto Sans SC © Adobe, both SIL OFL 1.1. The Reserved Font Name is `Source`; the subsets do not use it.
- Offline diagnostics: the `VST3SHARP_FONT` environment variable overrides the path, and `VST3SHARP_FONT_RANGE` overrides the glyph range (for example `ChineseSimplified`).

### UiCanvas

Valid only inside `OnRender`; coordinates and sizes are logical (device-independent) units. The canvas already carries the DPI/zoom transform, so values are passed through untouched.

Shapes take either a solid `UiColor` or a `UiGradient`. Clips, layers and transforms share one save stack; the renderer restores it to the frame's starting count after `OnRender`.

| Method | Signature |
| --- | --- |
| `Width` / `Height` | `float`, logical units |
| `Scale` | `float`; physical pixels per logical unit |
| `Native` | `SKCanvas`; escape hatch for effects the wrapper does not cover (colour matrices, text blobs, tiled textures) |
| `Rect` | `Rect(x, y, width, height, UiColor)` or `(…, UiGradient)` |
| `RoundRect` | `RoundRect(x, y, width, height, radius, UiColor)` or `(…, UiGradient)` |
| `RectOutline` | `RectOutline(x, y, width, height, UiColor, thickness = 1, radius = 0)` or `(…, UiGradient, …)` |
| `Circle` | `Circle(centerX, centerY, radius, UiColor, filled = true)` or `(…, UiGradient)` |
| `Line` | `Line(x1, y1, x2, y2, UiColor, thickness = 1)` |
| `Arc` | `Arc(centerX, centerY, radius, startDegrees, sweepDegrees, UiColor, thickness = 1, roundCaps = false)`; degrees run clockwise from +x, so `-225, 270` is a dial from lower-left to lower-right |
| `Path` | `Path(Action<SKPath> build, UiColor)` or `(…, UiGradient)`; fills a procedural path |
| `PathOutline` | `PathOutline(Action<SKPath> build, UiColor, thickness = 1, roundCaps = false)` |
| `Image` | `Image(SKImage, x, y, width, height, opacity = 1, cornerRadius = 0)` |
| `Shadow` | `Shadow(x, y, width, height, radius, offsetX, offsetY, sigma, UiColor)` or `Shadow(Action<SKPath> build, …)`; draws only the shadow, so call it before the shape; `sigma` is the Gaussian sigma, roughly half the visual blur |
| `Text` | `Text(x, y, string, UiColor, size = 0)`; `y` is the top of the text box, not the baseline |
| `MeasureText` | `Vector2 MeasureText(string, size = 0)`; returns width and the face's line height |
| `PushClip` / `PopClip` | `PushClip(x, y, width, height)` or `PushClip(Action<SKPath>, antialias = true)`, then `PopClip()`; nests |
| `PushLayer` / `PopLayer` | `PushLayer(opacity = 1, blurSigma = 0)`, then `PopLayer()`; everything in between is composited as one group, so overlap does not double up, and an optional Gaussian blur is applied to the finished group |
| `PushBlur` | `PushBlur(sigma)`; shorthand for a blur-only layer, equivalent to `PushLayer(1, sigma)` |
| `Save` / `Restore` | Saves and restores the whole state, transforms included |
| `Translate` / `Rotate` / `ScaleBy` | `Translate(dx, dy)`, `Rotate(degrees)`, `Rotate(degrees, centerX, centerY)`, `ScaleBy(factor)` / `ScaleBy(scaleX, scaleY)`; applied on top of the DPI transform |

`Path`, `PathOutline`, `PushClip(Action<SKPath>)` and both `Shadow` overloads hand you a recycled `SKPath`: build the geometry, the canvas draws or clips with it, and the same buffer is reset for the next call. Do not keep the reference; copy into your own `SKPath` if you need to. `SKPath` and `SKImage` come from SkiaSharp, which the editor assembly references and which flows transitively to your plugin project.

`UiColor` also offers `WithAlpha(byte)`, `Fade(float)` and `Lerp(UiColor, float)` for derived shades.

`blurSigma` draws the group into an offscreen surface, blurs it with a Gaussian of that radius, then composites the result. The default, 0, composites without filtering.

```csharp
ui.PushLayer(0.32f, 10.0f);   // opacity 0.32, Gaussian sigma 10
ui.Circle(cx, cy, radius + 8, new UiColor(0, 190, 255, 220));
ui.PopLayer();
```

### UiGradient

Two-stop gradient in logical units. Compared by value; identical gradients share one cached shader per renderer.

| Factory | Signature |
| --- | --- |
| `Linear` | `Linear(x0, y0, x1, y1, from, to, tile = Clamp)`; the gradient runs along the line |
| `Vertical` | `Vertical(x, y, width, height, top, bottom)`; shorthand for a top-to-bottom `Linear` |
| `Horizontal` | `Horizontal(x, y, width, height, left, right)`; shorthand for a left-to-right `Linear` |
| `Radial` | `Radial(centerX, centerY, radius, inner, outer, tile = Clamp)` |
| `Sweep` | `Sweep(centerX, centerY, from, to)`; sweeps around the centre, no repeat |

```csharp
ui.RoundRect(x, y, w, h, 10.0f, UiGradient.Vertical(x, y, w, h, new UiColor(42, 42, 50), new UiColor(24, 24, 30)));
ui.Circle(cx, cy, 54.0f, UiGradient.Radial(cx - 18, cy - 20, 68, new UiColor(78, 78, 92), new UiColor(20, 20, 26)));
```

Gradient coordinates are logical and are transformed with the rest of the drawing. The shader cache holds 64 entries; it is cleared when full.


### Input

| `UiPointerEvent` | Notes |
| --- | --- |
| `Action` | `UiPointerAction.Move` / `Down` / `Up` |
| `Button` | The button that changed; `None` for move events |
| `X` / `Y` | View coordinates |
| `Modifiers` | `UiModifiers` flags |
| `Position` | `Vector2` |

`UiWheelEvent`: `X`, `Y`, `Delta` (1 is one notch up), `Modifiers`, `Position`.

`UiKeyEvent`: `Key` (`UiKey`), `VirtualKey`, `IsDown`, `IsRepeat`, `Modifiers`.

`UiInput`: `MouseX`, `MouseY`, `MousePosition`, `Modifiers`, `WheelDelta`, `IsDown(UiMouseButton)`.

The framework keeps mouse capture from press to release, so Move events still arrive outside the window. Move events carry no button state; button state is available through `Input.IsDown`. The framework provides no widget tree; hit testing, layout, and focus management are the plugin author's responsibility. The keyboard maps common keys only; IME is not implemented.

## Low-level API

Without the generator, the plugin constructs `PluginDescriptor` itself and also supplies the module exports, `[UnmanagedCallersOnly]`, and `Vst3Plugin.Configure`.

| `PluginDescriptor` | Default |
| --- | --- |
| `Name` | Required |
| `ClassId` | Required; stable GUID is the plugin's responsibility |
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

| `ParameterDescriptor` | Default |
| --- | --- |
| `Id` | Required |
| `Title` | Required |
| `ShortTitle` / `Units` | `""` |
| `Min` / `Max` / `Default` | `0` / `1.0` / `0` |
| `StepCount` | `0` |
| `Flags` | `ParameterFlags.CanAutomate` |

`AudioProcessor` is the lower-level DSP base class:

| Member | Signature |
| --- | --- |
| `Parameters` | `ParameterCollection` |
| `SampleRate` | `double` |
| `MaxBlockSize` | `int` |
| `SymbolicSampleSize` | `int`; `SampleSizes.Sample32` / `Sample64` |
| `SupportsDoublePrecision` | `virtual bool`; `false` by default |
| `SetupProcessing` | `virtual void SetupProcessing(double sampleRate, int maxBlockSize)` |
| `SetActive` | `virtual void SetActive(bool active)` |
| `Terminate` | `virtual void Terminate()` |
| `Process` | `abstract void Process(in ProcessContext context)` |

`ProcessContext` exposes `AudioBusBuffers*`, `Event*`, `InputBusCount`, `OutputBusCount`, `EventCount`, and `SymbolicSampleSize` directly, plus `Input(int)` / `Output(int)` returning `Vst3.Plugin.AudioBuffer` and `Input64(int)` / `Output64(int)` returning `Vst3.Plugin.AudioBuffer64`. The `AudioBuffer` types in this namespace provide only `ChannelCount` and an indexer; they have no `Channels`.

`IPluginViewFactory.CreateView(PluginViewContext context)` returns an arbitrary `IPlugView*`; window, input, and rendering are handled by the implementation.
