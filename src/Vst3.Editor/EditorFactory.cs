using Vst3.Plugin;

namespace Vst3.Editor;

/// <summary>Creates the default editor: one row per parameter, drawn on the shared canvas.</summary>
public sealed class EditorFactory : IPluginViewFactory
{
    public nint CreateView(PluginViewContext context) => PlugView.Create(context, new ParameterEditorView());
}

/// <summary>Hosts an author-provided <see cref="EditorView"/> in the shared window/renderer shell.</summary>
public sealed class EditorFactory<TView> : IPluginViewFactory
    where TView : EditorView, new()
{
    public nint CreateView(PluginViewContext context) => PlugView.Create(context, new TView());
}
