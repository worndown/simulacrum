using Microsoft.Extensions.AI;
using Simulacrum.AI.Utilities;

namespace Simulacrum.AI.Providers;

/// <summary>Local GGUF provider with managed, metadata-only discovery.</summary>
internal class LLamaProvider : AIProvider, IAIProvider
{
    public const string ModelsPathEnvVar = "LLAMA_MODELS_PATH";
    private readonly object catalogGate = new();
    private readonly Func<IModelInfo, int, int, LLamaChatClient> createClient;
    private readonly LLamaProviderOptions options;

    public LLamaProvider()
        : this(new LLamaProviderOptions())
    {
    }

    public LLamaProvider(string modelsDirectoryPath)
        : this(new LLamaProviderOptions
        {
            ModelsDirectoryPath = modelsDirectoryPath ?? throw new ArgumentException("A models directory path is required.", nameof(modelsDirectoryPath))
        })
    {
    }

    public LLamaProvider(LLamaProviderOptions options)
        : this(options, (model, context, layers) => new(model, context, layers))
    {
    }

    internal LLamaProvider(LLamaProviderOptions options, Func<IModelInfo, int, int, LLamaChatClient> createClient)
        : base(Provider.LLama)
    {
        ArgumentNullException.ThrowIfNull(options);
        this.createClient = createClient ?? throw new ArgumentNullException(nameof(createClient));
        this.options = options;

        this.RefreshModelsAsync(CancellationToken.None);
    }

    public void Dispose()
    {
    }

    public Task RefreshModelsAsync(CancellationToken cancellationToken)
    {
        string? directory = this.options.ModelsDirectoryPath ?? SystemUtil.GetEnvironmentVariableValue(ModelsPathEnvVar);
        if (string.IsNullOrWhiteSpace(directory))
            throw new ArgumentException($"The {ModelsPathEnvVar} environment variable or ModelsDirectoryPath must identify a valid directory.", nameof(options));

        directory = Path.GetFullPath(directory);
        if (!Directory.Exists(directory))
            throw new DirectoryNotFoundException($"The LLaMA models directory '{directory}' does not exist.");


        IReadOnlyDictionary<string, LLamaModelOptions> overrides = LlamaConfiguration.SnapshotOverrides(this.options, directory);
        string[] paths = Directory.EnumerateFiles(directory, "*.gguf", new EnumerationOptions
        {
            RecurseSubdirectories = true,
            MatchCasing = MatchCasing.CaseInsensitive,
            MatchType = MatchType.Simple,
            ReturnSpecialDirectories = false
        }).Select(Path.GetFullPath).Order(LlamaConfiguration.PathComparer).ToArray();
            
        if (paths.Length == 0)
            throw new InvalidOperationException("No local LLaMA models found in the specified directory.");

        List<GgufModelFile> files = [];
        foreach (string path in paths)
        {
            try { files.Add(new(path, GgufMetadataReader.Read(path))); }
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
                throw new InvalidOperationException($"LLaMA override '{path}' does not identify a discoverable text-model GGUF. Check its path and metadata.");
        }

        List<IModelInfo> catalog = [];
        foreach (GgufModelFile model in models)
        {
            LlamaModelConfiguration configuration = LlamaConfiguration.Resolve(model, directory, overrides.GetValueOrDefault(model.Path), files);
            catalog.Add(LlamaModelCapabilities.Discover(model, configuration, this.options.Input with { }));
        }

        this.SupportedModels = catalog.AsReadOnly();
        return Task.CompletedTask;
    }

    public IChatClient GetChatClient(IModelInfo modelInfo) => this.GetChatClient(modelInfo, modelInfo.ContextLength);
    public IChatClient GetChatClient(IModelInfo modelInfo, int contextSize) => this.GetChatClient(modelInfo, contextSize, -1);

    public IChatClient GetChatClient(IModelInfo modelInfo, int contextSize, int gpuLayerCount)
    {
        ArgumentNullException.ThrowIfNull(modelInfo);
        if (modelInfo.Provider != Provider.LLama)
            throw new ArgumentException("The model must belong to the LLaMA provider.", nameof(modelInfo));

        LLamaChatClient client = this.createClient(modelInfo, contextSize, gpuLayerCount);
        IModelInfo effective = client.ModelInfo;
        if (effective.Properties?.GetValueOrDefault("path") is string path)
        {
            lock (this.catalogGate)
            {
                // Replace the list and its entry, preserving previously returned snapshots.
                this.SupportedModels = Array.AsReadOnly(this.SupportedModels.Select(model =>
                    model.Properties?.GetValueOrDefault("path") is string modelPath &&
                    LlamaConfiguration.PathComparer.Equals(modelPath, path) ? effective : model).ToArray());
            }
        }
        return client;
    }
}
