using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients.LLama;
using Simulacrum.AI.Core;
using Simulacrum.AI.Core.Utilities;

namespace Simulacrum.AI.Providers.LLama;

/// <summary>
/// Local GGUF provider with managed, metadata-only discovery.
/// </summary>
internal class LLamaProvider : AIProvider, IAIProvider
{
    public const string ModelsPathEnvVar = "LLAMA_MODELS_PATH";
    private readonly Lock catalogGate = new();
    private readonly Func<IModelInfo, int, int, LLamaChatClient> createClient;
    private readonly LlamaCatalogCache modelCatalogCache;
    private readonly LLamaProviderOptions options;

    /// <summary>
    /// Initializes a local provider using the models directory from the environment and default options.
    /// </summary>
    public LLamaProvider()
        : this(new LLamaProviderOptions())
    {
    }

    /// <summary>
    /// Initializes a local provider for the specified models directory with default model and input options.
    /// </summary>
    public LLamaProvider(string modelsDirectoryPath)
        : this(new LLamaProviderOptions
        {
            ModelsDirectoryPath = modelsDirectoryPath ?? throw new ArgumentException("A models directory path is required.", nameof(modelsDirectoryPath))
        })
    {
    }

    /// <summary>
    /// Initializes a local provider with explicit models and cache directories.
    /// </summary>
    internal LLamaProvider(string modelsDirectoryPath, string cacheDirectory)
        : this(new LLamaProviderOptions { ModelsDirectoryPath = modelsDirectoryPath }, cacheDirectory)
    {
    }

    /// <summary>
    /// Initializes a local provider with the specified discovery and input options.
    /// </summary>
    public LLamaProvider(LLamaProviderOptions options)
        : this(options, (model, context, layers) => new LLamaChatClient(model, context, layers))
    {
    }

    /// <summary>
    /// Initializes a local provider with a custom chat client factory and an optional cache directory.
    /// </summary>
    internal LLamaProvider(LLamaProviderOptions options, Func<IModelInfo, int, int, LLamaChatClient> createClient,
        string? cacheDirectory = null)
        : this(LlamaCatalogCache.Create(options, cacheDirectory), createClient)
    {
    }

    /// <summary>
    /// Initializes a local provider with the specified options and cache directory.
    /// </summary>
    internal LLamaProvider(LLamaProviderOptions options, string cacheDirectory)
        : this(options, (model, context, layers) => new LLamaChatClient(model, context, layers), cacheDirectory)
    {
    }

    /// <summary>
    /// Initializes a local provider from a validated cache configuration and chat client factory.
    /// </summary>
    private LLamaProvider(LlamaCatalogCache cache, Func<IModelInfo, int, int, LLamaChatClient> createClient)
        : base(Provider.LLama, cache.Cache)
    {
        this.createClient = createClient ?? throw new ArgumentNullException(nameof(createClient));
        this.options = cache.Options;
        this.modelCatalogCache = cache;
        this.InitializeModels(this.RefreshModelsAsync);
    }

    /// <summary>
    /// Completes provider disposal; native resources belong to the chat clients created by the provider.
    /// </summary>
    public void Dispose()
    {
    }

    /// <summary>
    /// Refreshes the local model catalog and cache synchronously, returning a completed task.
    /// </summary>
    public Task RefreshModelsAsync(CancellationToken cancellationToken)
    {
        this.RefreshModelCatalog(() => this.EnumerateModels(cancellationToken), cancellationToken);
        return Task.CompletedTask;
    }

    /// <summary>
    /// Creates a chat client using the model's context length and the default GPU offload setting.
    /// </summary>
    public IChatClient GetChatClient(IModelInfo modelInfo) => this.GetChatClient(modelInfo, modelInfo.ContextLength);

    /// <summary>
    /// Creates a chat client with the specified context size and the default GPU offload setting.
    /// </summary>
    public IChatClient GetChatClient(IModelInfo modelInfo, int contextSize) => this.GetChatClient(modelInfo, contextSize, -1);

    /// <summary>
    /// Creates a chat client with the specified context size and GPU layer count, then updates the catalog with verified capabilities.
    /// </summary>
    public IChatClient GetChatClient(IModelInfo modelInfo, int contextSize, int gpuLayerCount)
    {
        ArgumentNullException.ThrowIfNull(modelInfo);
        ArgumentNullException.ThrowIfNull(modelInfo);

        LLamaChatClient client = this.createClient(modelInfo, contextSize, gpuLayerCount);
        IModelInfo effective = client.ModelInfo;
        if (effective.Properties?.GetValueOrDefault("path") is string path)
        {
            lock (this.catalogGate)
            {
                // Replace the list and its entry, preserving previously returned snapshots.
                this.SupportedModels = Array.AsReadOnly(
                    this.SupportedModels.Select(model =>
                        model.Properties?.GetValueOrDefault("path") is string modelPath &&
                        LlamaConfiguration.PathComparer.Equals(modelPath, path)
                            ? effective
                            : model).ToArray());
            }
        }

        return client;
    }

    /// <summary>
    /// Discovers local text models, resolves their configurations, and builds a metadata-only cache payload.
    /// </summary>
    private ModelCatalog EnumerateModels(CancellationToken cancellationToken)
    {
        string directory = this.options.ModelsDirectoryPath!;
        if (!Directory.Exists(directory))
        {
            throw new DirectoryNotFoundException($"The LLaMA models directory '{directory}' does not exist.");
        }

        IReadOnlyDictionary<string, LLamaModelOptions> overrides = this.options.ModelOverrides;
        string[] paths = this.modelCatalogCache.ModelPaths();
        if (paths.Length == 0)
        {
            throw new InvalidOperationException("No local LLaMA models found in the specified directory.");
        }

        List<GgufModelFile> files = [];
        foreach (string path in paths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                files.Add(new GgufModelFile(path, GgufMetadataReader.Read(path)));
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                // Invalid/unsupported GGUF files retain the previous discovery behavior: skip them.
                Console.WriteLine($"Skipping GGUF '{path}': {ex.Message}");
            }
        }

        GgufModelFile[] models = files.Where(f => !f.IsProjector && LlamaModelCapabilities.IsTextModel(f.Metadata)).ToArray();
        foreach (string path in overrides.Keys)
        {
            if (!models.Any(m => LlamaConfiguration.PathComparer.Equals(m.Path, path)))
            {
                throw new InvalidOperationException($"LLaMA override '{path}' does not identify a discoverable text-model GGUF. Check its path and metadata.");
            }
        }

        List<IModelInfo> catalog = [];
        List<LlamaCatalogCache.CachedModel> cachedModels = [];
        foreach (GgufModelFile model in models)
        {
            cancellationToken.ThrowIfCancellationRequested();
            LlamaModelConfiguration configuration = LlamaConfiguration.Resolve(model, directory, overrides.GetValueOrDefault(model.Path), files);
            catalog.Add(LlamaModel.Discover(model, configuration, this.options.Input with { }));
            cachedModels.Add(new LlamaCatalogCache.CachedModel(model, configuration));
        }

        return new ModelCatalog(catalog.AsReadOnly(), this.modelCatalogCache.Payload(cachedModels));
    }
}