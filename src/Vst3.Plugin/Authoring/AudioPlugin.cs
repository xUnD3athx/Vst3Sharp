using System.ComponentModel;
using Vst3.Plugin;

namespace Vst3;

/// <summary>Author-facing plugin base class. Implement <see cref="Process"/> and declare parameters with attributes.</summary>
public abstract class AudioPlugin
{
    internal ParameterCollection ParameterStore { get; private set; } = null!;

    protected ParameterCollection Parameters => ParameterStore;

    /// <summary>Sample format selected by the host for the current setup.</summary>
    public AudioSampleSize SampleSize { get; private set; } = AudioSampleSize.Float32;

    /// <summary>
    /// Return <c>true</c> to accept 64-bit (double) process blocks. Keep the default <c>false</c>
    /// to advertise 32-bit only, in which case the host converts for the plugin.
    /// </summary>
    /// <remarks>
    /// When enabled, <see cref="Process"/> must branch on <see cref="AudioContext.IsDouble"/>
    /// and use <see cref="AudioContext.Input64"/> / <see cref="AudioContext.Output64"/> for the
    /// 64-bit path. Calling the 32-bit accessors in a 64-bit block returns empty buffers.
    /// </remarks>
    public virtual bool SupportsDoublePrecision => false;

    protected abstract void Process(AudioContext context);

    public virtual void OnSetup(double sampleRate, int maxBlockSize)
    {
    }

    public virtual void OnActivated(bool active)
    {
    }

    public virtual void OnTerminate()
    {
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public virtual IReadOnlyList<ParameterDescriptor> DeclareParameters() =>
        Array.Empty<ParameterDescriptor>();

    [EditorBrowsable(EditorBrowsableState.Never)]
    public virtual void BindParameters()
    {
    }

    protected void Bind(int index, FloatParameter parameter) => parameter.Attach(ParameterStore, index);

    internal void Initialize(ParameterCollection parameters)
    {
        ParameterStore = parameters;
        BindParameters();
    }

    internal void Prepare(AudioSampleSize sampleSize) => SampleSize = sampleSize;

    internal void Run(in AudioContext context) => Process(context);
}
