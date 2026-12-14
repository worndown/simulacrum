using System.Collections.ObjectModel;
using System.Text.Json;
using Simulacrum.AI.Core.Utilities;

namespace Simulacrum.AI.Providers.LLama;

/// <summary>
/// Validated constructor inputs and metadata-only discovery snapshots.
/// </summary>
internal sealed class LLamaCatalogCache
{
    // Rediscover older snapshots that omitted reranking projectors or used operation-specific pairing.
    private const int MetadataVersion = 7;

    private static readonly EnumerationOptions Enumeration = new()
    {
        RecurseSubdirectories = true,
        MatchCasing = MatchCasing.CaseInsensitive,
        MatchType = MatchType.Simple,
        ReturnSpecialDirectories = false
    };

    /// <summary>
    /// Initializes a cache scoped to validated model paths, overrides, and input options.
    /// </summary>
    private LLamaCatalogCache(LLamaProviderOptions options, string? cacheDirectory)
    {
        this.Options = options;
        string scope = JsonSerializer.Serialize(new
        {
            directory = ScopePath(options.ModelsDirectoryPath!),
            overrides = options.ModelOverrides.OrderBy(pair => pair.Key, LLamaConfiguration.PathComparer)
                .Select(pair => new
                {
                    path = ScopePath(pair.Key),
                    // Serialize all override fields, including operations and embedding dimensions.
                    options = pair.Value with
                    {
                        ProjectorPath = pair.Value.ProjectorPath is { } path &&
                                        !string.IsNullOrWhiteSpace(path)
                            ? ScopePath(LLamaConfiguration.CanonicalPath(path, options.ModelsDirectoryPath!))
                            : pair.Value.ProjectorPath
                    }
                }),
            options.Input
        }, ModelCatalogCache.JsonOptions);
        this.Cache = new ModelCatalogCache(Provider.LLama, scope, this.Decode, cacheDirectory);
    }

    /// <summary>
    /// Gets the validated provider options captured for discovery and cache restoration.
    /// </summary>
    public LLamaProviderOptions Options { get; }

    /// <summary>
    /// Gets the persistent model catalog cache for this configuration.
    /// </summary>
    public ModelCatalogCache Cache { get; }

    /// <summary>
    /// Enumerates full GGUF paths recursively in a stable order using the platform's path comparer.
    /// </summary>
    public string[] ModelPaths() => Directory.EnumerateFiles(this.Options.ModelsDirectoryPath!, "*.gguf", Enumeration)
        .Select(Path.GetFullPath).Order(LLamaConfiguration.PathComparer).ToArray();

    /// <summary>
    /// Validates the models directory and provider options, then creates a cache with copied configuration.
    /// </summary>
    internal static LLamaCatalogCache Create(LLamaProviderOptions options, string? cacheDirectory)
    {
        ArgumentNullException.ThrowIfNull(options);
        string? directory = options.ModelsDirectoryPath ?? SystemUtil.GetEnvironmentVariableValue(LLamaProvider.ModelsPathEnvVar);
        if (string.IsNullOrWhiteSpace(directory))
        {
            throw new ArgumentException($"The {LLamaProvider.ModelsPathEnvVar} environment variable or ModelsDirectoryPath must identify a valid directory.", nameof(options));
        }

        directory = Path.GetFullPath(directory);
        if (!Directory.Exists(directory))
        {
            throw new DirectoryNotFoundException($"The LLaMA models directory '{directory}' does not exist.");
        }

        IReadOnlyDictionary<string, LLamaModelOptions> overrides = LLamaConfiguration.SnapshotOverrides(options, directory);

        return new LLamaCatalogCache(
            options with
            {
                ModelsDirectoryPath = directory,
                ModelOverrides = new ReadOnlyDictionary<string, LLamaModelOptions>(overrides.ToDictionary(LLamaConfiguration.PathComparer)),
                Input = options.Input with { }
            },
            cacheDirectory);
    }

    /// <summary>
    /// Captures file stamps for GGUF models, their sidecars, and external projector paths.
    /// </summary>
    internal FileStamp[] Manifest(IEnumerable<string> externalPaths)
    {
        string[] paths = this.ModelPaths();
        return paths.Concat(paths.Select(path => path + ".simulacrum.json")).Concat(externalPaths)
            .Distinct(LLamaConfiguration.PathComparer).Order(LLamaConfiguration.PathComparer)
            .Select(path =>
            {
                FileInfo file = new(path);
                return new FileStamp(path, file.Exists, file.Exists ? file.Length : 0,
                    file.Exists ? file.LastWriteTimeUtc.Ticks : 0);
            }).ToArray();
    }

    /// <summary>
    /// Serializes discovered models and their input file manifest into a versioned cache snapshot.
    /// </summary>
    internal JsonElement Payload(IReadOnlyList<CachedModel> models)
    {
        string[] externalPaths = models.Select(model => model.Configuration.Projector?.Path)
            .OfType<string>().Distinct(LLamaConfiguration.PathComparer).ToArray();
        return JsonSerializer.SerializeToElement(new Snapshot(MetadataVersion, this.Manifest(externalPaths), models.ToArray()), ModelCatalogCache.JsonOptions);
    }

    /// <summary>
    /// Normalizes path casing for cache scope identity on Windows.
    /// </summary>
    private static string ScopePath(string path) => OperatingSystem.IsWindows() ? path.ToUpperInvariant() : path;

    /// <summary>
    /// Validates a cached snapshot against current files and restores models from its metadata and configuration.
    /// </summary>
    private IReadOnlyList<IModelInfo> Decode(JsonElement payload)
    {
        Snapshot snapshot = payload.Deserialize<Snapshot>(ModelCatalogCache.JsonOptions)
                            ?? throw new JsonException("Missing local model snapshot.");
        if (snapshot.Version != MetadataVersion || snapshot.Manifest is null || snapshot.Manifest.Any(stamp => stamp is null) || snapshot.Models is null || snapshot.Models.Any(model =>
                model is null || model.Model is null || model.Model.Metadata is null ||
                string.IsNullOrWhiteSpace(model.Model.Path) || !Path.IsPathFullyQualified(model.Model.Path) ||
                model.Configuration is null || model.Configuration.Options is null ||
                (model.Configuration.Projector is { } projector && (projector.Metadata is null || string.IsNullOrWhiteSpace(projector.Path))) ||
                model.Configuration.Options.ToolProfile is null ||
                model.Configuration.Options.Operations is not (ModelOperations.Chat or ModelOperations.Embeddings or ModelOperations.Reranking) ||
                (model.Configuration.Options.Operations == ModelOperations.Reranking
                    ? model.Configuration.RerankingDetection is not ("rank-pooling" or "template-and-name" or "explicit-override")
                    : model.Configuration.RerankingDetection is not null) ||
                LLamaModel.Classify(model.Model, model.Configuration.Options) != model.Configuration.Options))
        {
            throw new JsonException("Invalid local model snapshot.");
        }

        string[] externalPaths = snapshot.Models.Select(model => model.Configuration.Projector?.Path).OfType<string>().ToArray();
        FileStamp[] current = this.Manifest(externalPaths);

        // Model IDs preserve filename casing, even on case-insensitive filesystems.
        if (snapshot.Manifest.Length != current.Length || snapshot.Manifest.Zip(current).Any(pair =>
                !StringComparer.Ordinal.Equals(pair.First.Path, pair.Second.Path) ||
                pair.First.Exists != pair.Second.Exists || pair.First.Length != pair.Second.Length ||
                pair.First.LastWriteUtcTicks != pair.Second.LastWriteUtcTicks))
        {
            throw new JsonException("Local model inputs have changed.");
        }

        return Array.AsReadOnly(snapshot.Models.Select(model => LLamaModel.Discover(
            model.Model, model.Configuration, this.Options.Input)).ToArray());
    }

    /// <summary>
    /// Stores discovered GGUF metadata and the resolved configuration needed to restore a model.
    /// </summary>
    /// <param name="Model">The GGUF file path and retained metadata.</param>
    /// <param name="Configuration">The resolved model options and projector selection.</param>
    internal sealed record CachedModel(GgufModelFile Model, LLamaModelConfiguration Configuration);

    /// <summary>
    /// Captures file identity and change indicators used to invalidate a cached catalog.
    /// </summary>
    /// <param name="Path">The full path to the model, sidecar, or projector file.</param>
    /// <param name="Exists">Whether the file existed when the stamp was captured.</param>
    /// <param name="Length">The file size in bytes, or zero when the file does not exist.</param>
    /// <param name="LastWriteUtcTicks">The last write time in UTC ticks, or zero when the file does not exist.</param>
    internal sealed record FileStamp(string Path, bool Exists, long Length, long LastWriteUtcTicks);

    /// <summary>
    /// Contains a versioned discovery snapshot and the file manifest used to validate it.
    /// </summary>
    /// <param name="Version">The metadata snapshot format version.</param>
    /// <param name="Manifest">The file stamps for all discovery inputs.</param>
    /// <param name="Models">The discovered models and their resolved configurations.</param>
    private sealed record Snapshot(int Version, FileStamp[] Manifest, CachedModel[] Models);
}
