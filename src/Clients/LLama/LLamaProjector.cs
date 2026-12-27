using LLama;
using LLama.Native;

namespace Simulacrum.AI.Clients.LLama;

/// <summary>
/// Owns a loaded multimodal projector and exposes its native vision and audio support.
/// </summary>
internal interface ILLamaProjector : IDisposable
{
    /// <summary>
    /// Gets whether the loaded projector supports vision.
    /// </summary>
    bool SupportsVision { get; }

    /// <summary>
    /// Gets whether the loaded projector supports audio.
    /// </summary>
    bool SupportsAudio { get; }
}

/// <summary>
/// Owns LLamaSharp multimodal projector weights and exposes their capabilities.
/// </summary>
internal sealed class LLamaProjector(MtmdWeights weights) : ILLamaProjector
{
    /// <summary>
    /// Gets the loaded multimodal projector weights.
    /// </summary>
    public MtmdWeights Weights => weights;

    /// <summary>
    /// Gets whether the native projector weights support vision.
    /// </summary>
    public bool SupportsVision => weights.SupportsVision;

    /// <summary>
    /// Gets whether the native projector weights support audio.
    /// </summary>
    public bool SupportsAudio => weights.SupportsAudio;

    /// <summary>
    /// Releases the loaded projector weights.
    /// </summary>
    public void Dispose() => weights.Dispose();

    /// <summary>
    /// Loads a configured projector against the native model weights.
    /// </summary>
    internal static ILLamaProjector? Load(ModelInfo model, LLamaWeights weights, int gpuLayerCount) =>
        Load(model, path =>
        {
            MtmdContextParams parameters = MtmdContextParams.Default();
            parameters.UseGpu = gpuLayerCount != 0;
            parameters.Warmup = false;
            return new LLamaProjector(MtmdWeights.LoadFromFile(path, weights, parameters));
        });

    /// <summary>
    /// Loads and verifies a configured vision projector, returning null when vision is disabled or unconfigured.
    /// </summary>
    internal static ILLamaProjector? Load(ModelInfo model, Func<string, ILLamaProjector> load)
    {
        string? path = ValidateOptions(model);
        if (path is null)
        {
            return null;
        }

        ILLamaProjector? projector = null;
        try
        {
            if (!File.Exists(path))
            {
                throw new FileNotFoundException("The configured projector GGUF is missing.", path);
            }

            projector = load(path);
            if (!projector.SupportsVision)
            {
                throw new NotSupportedException("The loaded projector does not support vision.");
            }

            return projector;
        }
        catch (Exception exception)
        {
            projector?.Dispose();
            throw ConfigurationError(model,
                $"Cannot load vision projector '{path}' for model '{model.Id}'. Verify that projectorPath identifies the matching model/projector pair. {exception.Message}", exception);
        }
    }

    /// <summary>
    /// Checks projector configuration before loading model weights or native libraries.
    /// </summary>
    internal static string? ValidateOptions(ModelInfo model)
    {
        LLamaModelOptions? options = model.Properties?.GetValueOrDefault("llama.options") as LLamaModelOptions;
        if (options?.EnableVision == false)
        {
            return null;
        }

        if (options?.ProjectorPath is not { } path)
        {
            if (options?.EnableVision == true)
            {
                throw ConfigurationError(model, "enableVision=true requires a configured projectorPath.");
            }

            return null;
        }

        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            throw ConfigurationError(model, $"Cannot load vision projector '{path}' for model '{model.Id}'. Verify that projectorPath identifies the matching model/projector pair.",
                new FileNotFoundException("The configured projector GGUF is missing.", path));
        }

        return path;
    }

    private static SimulacrumException ConfigurationError(ModelInfo model, string message, Exception? cause = null) =>
        model.Supports(ModelOperations.Embeddings) == true || model.Supports(ModelOperations.Reranking) == true
            ? new SimulacrumException(Provider.LLama, message, cause)
            : new SimulacrumChatException(model, message, cause, Provider.LLama);
}

/// <summary>
/// Requests release chunks and contexts before this client-owned pair, projector before text weights.
/// </summary>
internal sealed class LLamaModelResources(IDisposable weights, IDisposable? projector) : IDisposable
{
    /// <summary>
    /// Releases the projector before the model weights, ensuring the weights are released if projector disposal fails.
    /// </summary>
    public void Dispose()
    {
        try
        {
            projector?.Dispose();
        }
        finally
        {
            weights.Dispose();
        }
    }
}
