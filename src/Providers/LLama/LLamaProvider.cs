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
    private readonly Func<IModelInfo, int, int, LLamaChatClient> createClient;
    private readonly LLamaCatalogCache modelCatalogCache;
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
        : this(LLamaCatalogCache.Create(options, cacheDirectory), createClient)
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
    private LLamaProvider(LLamaCatalogCache cache, Func<IModelInfo, int, int, LLamaChatClient> createClient)
        : base(Provider.LLama, cache.Cache)
    {
        this.createClient = createClient ?? throw new ArgumentNullException(nameof(createClient));
        this.options = cache.Options;
        this.modelCatalogCache = cache;
        this.InitializeModels(this.RefreshModelsAsync);
    }

    /// <summary>
    /// Completes provider disposal; native resources belong to the clients created by the provider.
    /// </summary>
    /// <remarks>
    /// Chat clients, embedding generators, and rerankers remain usable after provider disposal.
    /// The caller owns each client's lifetime and must dispose it independently.
    /// </remarks>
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

        LLamaChatClient client = this.createClient(modelInfo, contextSize, gpuLayerCount);
        IModelInfo effective = client.ModelInfo;
        if (effective.Properties?.GetValueOrDefault("path") is string path)
        {
            // Replace chat entries under the refresh gate, preserving old snapshots, embeddings, and rerankers.
            this.UpdateChatModels(models => Array.AsReadOnly(
                models.Select(model =>
                    model.Properties?.GetValueOrDefault("path") is string modelPath &&
                    LLamaConfiguration.PathComparer.Equals(modelPath, path)
                        ? effective
                        : model).ToArray()));
        }

        return client;
    }

    /// <summary>
    /// Creates an embedding generator for the specified model.
    /// </summary>
    /// <param name="modelInfo">Embedding model information.</param>
    /// <returns>An embedding generator that produces one vector per input string.</returns>
    public IEmbeddingGenerator<string, Embedding<float>> GetEmbeddingGenerator(IEmbeddingModelInfo modelInfo)
    {
        return new LLamaEmbeddingGenerator(modelInfo, null);
    }

    /// <summary>
    /// Creates a local LLaMA embedding generator with the specified execution options.
    /// </summary>
    /// <param name="modelInfo">Discovered embedding model information.</param>
    /// <param name="options">Local embedding execution options.</param>
    /// <returns>An embedding generator that produces one vector per input string.</returns>
    public IEmbeddingGenerator<string, Embedding<float>> GetEmbeddingGenerator(
        IEmbeddingModelInfo modelInfo, LLamaEmbeddingOptions options)
    {
        return new LLamaEmbeddingGenerator(modelInfo, options);
    }

    /// <summary>
    /// Creates a local text reranker using the model's context length and default execution settings.
    /// </summary>
    /// <param name="modelInfo">Reranking model information with an existing GGUF path and supported profile metadata.</param>
    /// <returns>A ready to use reranker whose lifetime is owned by the caller.</returns>
    /// <remarks>
    /// Catalog membership is not required. Model metadata and execution settings are validated before native loading.
    /// Disposing this provider does not dispose the reranker.
    /// </remarks>
    public IReranker GetReranker(IRerankingModelInfo modelInfo)
    {
        return new LLamaRerankerClient(modelInfo);
    }

    /// <summary>
    /// Creates a local text reranker with the specified execution options.
    /// </summary>
    /// <param name="modelInfo">Reranking model information with an existing GGUF path and supported profile metadata.</param>
    /// <param name="options">Local reranking execution options.</param>
    /// <returns>A ready to use reranker whose lifetime is owned by the caller.</returns>
    /// <remarks>
    /// Catalog membership is not required. Model metadata and execution settings are validated before native loading.
    /// Disposing this provider does not dispose the reranker.
    /// </remarks>
    public IReranker GetReranker(IRerankingModelInfo modelInfo, LLamaRerankingOptions options)
    {
        return new LLamaRerankerClient(modelInfo, options);
    }

    /// <summary>
    /// Classifies local models, resolves projector and chat settings, and builds a metadata-only cache payload.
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
        foreach (string path in overrides.Keys)
        {
            if (!paths.Contains(path, LLamaConfiguration.PathComparer))
            {
                throw LLamaConfiguration.Error(path, "Overrides must identify a readable, non-projector GGUF in the models directory.");
            }
        }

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

        foreach (string path in overrides.Keys)
        {
            if (!files.Any(m => !m.IsProjector && LLamaConfiguration.PathComparer.Equals(m.Path, path)))
            {
                throw new InvalidOperationException($"LLaMA override '{path}' must identify a readable, non-projector GGUF. Check its path and metadata.");
            }
        }

        List<LLamaCatalogCache.CachedModel> classified = [];
        foreach (GgufModelFile file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            classified.Add(new LLamaCatalogCache.CachedModel(file,
                LLamaConfiguration.Classify(file, overrides.GetValueOrDefault(file.Path))));
        }

        GgufModelFile[] chatModels = classified.Where(m => m.Configuration.Options.Operations == ModelOperations.Chat)
            .Select(m => m.Model).ToArray();
        // A sibling projector in a mixed directory may belong to a chat model.
        GgufModelFile[] projectorModels = classified
            .Where(m => m.Configuration.Options.Operations is ModelOperations.Chat or ModelOperations.Embeddings)
            .Select(m => m.Model).ToArray();
        List<IModelInfo> catalog = [];
        List<LLamaCatalogCache.CachedModel> cachedModels = [];
        foreach (LLamaCatalogCache.CachedModel entry in classified)
        {
            cancellationToken.ThrowIfCancellationRequested();
            GgufModelFile model = entry.Model;
            LLamaModelConfiguration configuration = entry.Configuration;
            if (configuration.Options.Operations == ModelOperations.None)
            {
                continue;
            }

            configuration = configuration.Options.Operations switch
            {
                ModelOperations.Chat => LLamaConfiguration.ResolveChat(model, directory, configuration, files, chatModels),
                ModelOperations.Embeddings => LLamaConfiguration.ResolveProjector(model, directory, configuration, files, projectorModels),
                _ => configuration
            };

            catalog.Add(LLamaModel.Discover(model, configuration, this.options.Input with { }));
            cachedModels.Add(new LLamaCatalogCache.CachedModel(model, configuration));
        }

        return new ModelCatalog(catalog.AsReadOnly(), this.modelCatalogCache.Payload(cachedModels));
    }
}
