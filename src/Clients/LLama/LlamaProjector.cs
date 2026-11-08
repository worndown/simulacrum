using LLama;

namespace Simulacrum.AI.Clients.LLama;

internal interface ILlamaProjector : IDisposable
{
    bool SupportsVision { get; }
    bool SupportsAudio { get; }
}

internal sealed class LlamaProjector(MtmdWeights weights) : ILlamaProjector
{
    public MtmdWeights Weights => weights;
    public bool SupportsVision => weights.SupportsVision;
    public bool SupportsAudio => weights.SupportsAudio;
    public void Dispose() => weights.Dispose();

    internal static ILlamaProjector? Load(IModelInfo model, Func<string, ILlamaProjector> load)
    {
        LLamaModelOptions? options = model.Properties?.GetValueOrDefault("llama.options") as LLamaModelOptions;
        if (options?.EnableVision == false) return null;
        if (options?.ProjectorPath is not { } path)
        {
            if (options?.EnableVision == true)
            {
                throw new SimulacrumChatException(model, "enableVision=true requires a configured projectorPath.", null, Provider.LLama);
            }

            return null;
        }

        ILlamaProjector? projector = null;
        try
        {
            if (!File.Exists(path)) throw new FileNotFoundException("The configured projector GGUF is missing.", path);
            projector = load(path);
            if (!projector.SupportsVision)
                throw new NotSupportedException("The loaded projector does not support vision.");
            return projector;
        }
        catch (Exception exception)
        {
            projector?.Dispose();
            throw new SimulacrumChatException(model,
                $"Cannot load vision projector '{path}' for model '{model.Id}'. Verify that projectorPath identifies the matching model/projector pair. {exception.Message}", exception, Provider.LLama);
        }
    }
}

/// <summary>Requests release chunks and contexts before this client-owned pair, projector before text weights.</summary>
internal sealed class LlamaModelResources(IDisposable weights, IDisposable? projector) : IDisposable
{
    public void Dispose()
    {
        try { projector?.Dispose(); }
        finally { weights.Dispose(); }
    }
}
