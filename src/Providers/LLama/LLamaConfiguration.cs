using System.Text.Json;
using System.Text.Json.Serialization;
using Simulacrum.AI.Clients.LLama;

namespace Simulacrum.AI.Providers.LLama;

/// <summary>
/// Describes a GGUF file and the metadata retained during discovery.
/// </summary>
/// <param name="Path">The full path to the GGUF file.</param>
/// <param name="Metadata">The discovery-relevant metadata read from the file.</param>
internal sealed record GgufModelFile(string Path, IReadOnlyDictionary<string, string> Metadata)
{
    /// <summary>
    /// Gets whether the metadata identifies a vision or audio projector.
    /// </summary>
    public bool IsProjector =>
        this.Metadata.GetValueOrDefault("general.architecture") == "clip" ||
        this.Metadata.GetValueOrDefault("general.type") is "projector" or "mmproj" ||
        this.Metadata.ContainsKey("clip.has_vision_encoder") ||
        this.Metadata.ContainsKey("clip.has_audio_encoder");

    /// <summary>
    /// Gets whether the metadata declares a vision encoder.
    /// </summary>
    public bool HasVision => bool.TryParse(this.Metadata.GetValueOrDefault("clip.has_vision_encoder"), out bool value) && value;
}

/// <summary>
/// Contains resolved model options, the selected projector, and the sources of configuration choices.
/// </summary>
/// <param name="Options">The effective model options after applying overrides, sidecar settings, and defaults.</param>
/// <param name="Projector">The selected vision projector, or null when none is selected.</param>
/// <param name="ProjectorSource">The source of the projector selection, or null when none is selected.</param>
/// <param name="ToolSource">The source of the tool profile selection.</param>
/// <param name="VisionSource">The source of an explicit vision setting, or null when none is specified.</param>
/// <param name="RerankingDetection">The evidence for reranking classification, or null for other operations.</param>
internal sealed record LLamaModelConfiguration(
    LLamaModelOptions Options,
    GgufModelFile? Projector,
    string? ProjectorSource,
    string ToolSource,
    string? VisionSource,
    string? RerankingDetection = null);

/// <summary>
/// Validates and resolves local model configuration from overrides, JSON sidecars, and discovered metadata.
/// </summary>
internal static class LLamaConfiguration
{
    /// <summary>
    /// Gets the path comparer that uses case-insensitive comparison on Windows and ordinal comparison elsewhere.
    /// </summary>
    public static StringComparer PathComparer { get; } =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// <summary>
    /// Resolves a model or projector path to a full path relative to the specified directory.
    /// </summary>
    public static string CanonicalPath(string path, string directory) => Path.GetFullPath(path, directory);

    /// <summary>
    /// Validates input limits and copies model overrides into a dictionary keyed by canonical paths.
    /// </summary>
    public static IReadOnlyDictionary<string, LLamaModelOptions> SnapshotOverrides(LLamaProviderOptions options, string directory)
    {
        ArgumentNullException.ThrowIfNull(options.ModelOverrides);
        ArgumentNullException.ThrowIfNull(options.Input);
        LLamaInputOptions input = options.Input;

        if (!Enum.IsDefined(input.PdfMode) ||
            input.MaxAttachmentBytes <= 0 ||
            input.MaxImages <= 0 ||
            input.MaxPdfPages <= 0 ||
            input.MaxImagePixels <= 0 ||
            input.PdfRenderDpi <= 0 ||
            input.PdfMaxEdgePixels <= 0)
        {
            throw new ArgumentException("LLaMA input limits must be positive and PdfMode must be a defined value.", nameof(options));
        }

        Dictionary<string, LLamaModelOptions> result = new(PathComparer);
        foreach ((string key, LLamaModelOptions value) in options.ModelOverrides)
        {
            if (string.IsNullOrWhiteSpace(key) || value is null)
            {
                throw new ArgumentException("LLaMA model overrides require nonblank model paths and non-null options.", nameof(options));
            }

            string path = CanonicalPath(key, directory);
            if (!result.TryAdd(path, value with { }))
            {
                throw new ArgumentException($"Multiple LLaMA overrides identify the same canonical model path '{path}'.", nameof(options));
            }
        }

        return result;
    }

    /// <summary>
    /// Resolves operation configuration before projector selection and chat-specific validation.
    /// </summary>
    public static LLamaModelConfiguration Classify(
        GgufModelFile model,
        LLamaModelOptions? programmatic)
    {
        string sidecarPath = model.Path + ".simulacrum.json";
        Sidecar? sidecar = ReadSidecar(sidecarPath);
        string? projectorPath = programmatic?.ProjectorPath ?? sidecar?.ProjectorPath;
        string? projectorSource = programmatic?.ProjectorPath is not null
            ? "programmatic override"
            : sidecar?.ProjectorPath is not null
                ? $"sidecar '{sidecarPath}'"
                : null;

        bool? enableVision = programmatic?.EnableVision ?? sidecar?.EnableVision;
        string? visionSource = programmatic?.EnableVision is not null
            ? "programmatic override"
            : sidecar?.EnableVision is not null
                ? $"sidecar '{sidecarPath}'"
                : null;
        string profile = programmatic?.ToolProfile ?? sidecar?.ToolProfile ?? "auto";
        string toolSource = programmatic?.ToolProfile is not null
            ? "programmatic override"
            : sidecar?.ToolProfile is not null
                ? $"sidecar '{sidecarPath}'"
                : "default";

        ModelOperations? operation = programmatic?.Operations ?? sidecar?.Operations;
        LLamaModelOptions options = LLamaModel.Classify(model, new LLamaModelOptions
        {
            Operations = operation,
            EmbeddingDimensions = programmatic?.EmbeddingDimensions ?? sidecar?.EmbeddingDimensions,
            ProjectorPath = projectorPath,
            ToolProfile = profile,
            EnableVision = enableVision
        });
        return new LLamaModelConfiguration(options, null, projectorSource, toolSource, visionSource,
            options.Operations == ModelOperations.Reranking
                ? LLamaModel.RerankingDetection(model, operation == ModelOperations.Reranking)
                : null);
    }

    /// <summary>
    /// Resolves chat settings after classification, counting only eligible chat models for automatic pairing.
    /// </summary>
    public static LLamaModelConfiguration ResolveChat(
        GgufModelFile model,
        string directory,
        LLamaModelConfiguration configuration,
        IReadOnlyList<GgufModelFile> files,
        IReadOnlyList<GgufModelFile> chatModels)
    {
        LLamaModelConfiguration resolved = ResolveProjector(model, directory, configuration, files, chatModels);
        try
        {
            _ = LLamaToolProfile.Select(resolved.Options.ToolProfile!, model.Metadata);
        }
        catch (InvalidOperationException exception)
        {
            throw Error(model.Path, exception.Message);
        }

        return resolved;
    }

    /// <summary>
    /// Resolves an explicit vision projector or selects an unambiguous sibling.
    /// </summary>
    public static LLamaModelConfiguration ResolveProjector(
        GgufModelFile model,
        string directory,
        LLamaModelConfiguration configuration,
        IReadOnlyList<GgufModelFile> files,
        IReadOnlyList<GgufModelFile> eligibleModels)
    {
        string? projectorPath = configuration.Options.ProjectorPath;
        string? projectorSource = configuration.ProjectorSource;
        GgufModelFile? projector = null;
        if (projectorPath is not null)
        {
            if (string.IsNullOrWhiteSpace(projectorPath))
            {
                throw Error(model.Path, "projectorPath must be a nonblank GGUF path.");
            }

            projectorPath = CanonicalPath(projectorPath, projectorSource == "programmatic override"
                ? directory
                : Path.GetDirectoryName(model.Path)!);

            projector = files.FirstOrDefault(f => PathComparer.Equals(f.Path, projectorPath));
            if (projector is null)
            {
                try
                {
                    projector = new GgufModelFile(projectorPath, GgufMetadataReader.Read(projectorPath));
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
                {
                    throw Error(model.Path, $"Cannot read projectorPath '{projectorPath}': {ex.Message}");
                }
            }

            if (projector is null || !projector.IsProjector || !projector.HasVision)
            {
                throw Error(model.Path, $"projectorPath '{projectorPath}' must identify a readable GGUF with clip.has_vision_encoder=true.");
            }
        }
        else
        {
            string modelDirectory = Path.GetDirectoryName(model.Path)!;
            GgufModelFile[] siblings = files.Where(f => PathComparer.Equals(Path.GetDirectoryName(f.Path), modelDirectory)).ToArray();
            GgufModelFile[] projectors = siblings.Where(f => f is { IsProjector: true, HasVision: true }).ToArray();
            if (projectors.Length == 1 &&
                eligibleModels.Count(f => PathComparer.Equals(Path.GetDirectoryName(f.Path), modelDirectory)) == 1)
            {
                projectorPath = projectors[0].Path;
                projector = projectors[0];
                projectorSource = "unique model/projector pair in the same directory";
            }
        }

        if (configuration.Options.EnableVision == true && projectorPath is null)
        {
            throw Error(model.Path, "enableVision=true requires projectorPath or exactly one text model and one vision projector in the same directory. Configure projectorPath explicitly for ambiguous directories.");
        }

        return configuration with
        {
            Options = configuration.Options with
            {
                ProjectorPath = projectorPath
            },
            Projector = projector,
            ProjectorSource = projectorSource
        };
    }

    /// <summary>
    /// Reads and validates a model's JSON sidecar, returning null when the file does not exist.
    /// </summary>
    private static Sidecar? ReadSidecar(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            using FileStream stream = File.OpenRead(path);
            if (stream.Length > 64 * 1024)
            {
                throw new InvalidDataException("Sidecar exceeds the 64 KiB configuration limit.");
            }

            Sidecar sidecar = JsonSerializer.Deserialize<Sidecar>(
                stream,
                new JsonSerializerOptions
                {
                    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                    Converters = { new JsonStringEnumConverter<ModelOperations>(allowIntegerValues: false) },
                    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
                    MaxDepth = 16
                }) ?? throw new InvalidDataException("Sidecar must contain a JSON object.");

            if (sidecar.SchemaVersion != 1)
            {
                throw new InvalidDataException($"Unsupported schemaVersion '{sidecar.SchemaVersion}'; expected 1.");
            }

            return sidecar;
        }
        catch (Exception ex) when (ex is JsonException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException($"Invalid LLaMA sidecar '{path}': {ex.Message}", ex);
        }
    }

    /// <summary>
    /// Creates a configuration error that identifies the affected model path.
    /// </summary>
    internal static InvalidOperationException Error(string modelPath, string message) =>
        new($"Invalid LLaMA configuration for '{modelPath}': {message}");

    /// <summary>
    /// Contains the model settings read from a Simulacrum JSON sidecar.
    /// </summary>
    private sealed record Sidecar
    {
        /// <summary>
        /// Gets the sidecar schema version, which must be 1.
        /// </summary>
        public int? SchemaVersion { get; init; }

        /// <summary>
        /// Gets the operation override, expressed as a string enum name in JSON.
        /// </summary>
        public ModelOperations? Operations { get; init; }

        /// <summary>
        /// Gets a positive explicit embedding vector width.
        /// </summary>
        public int? EmbeddingDimensions { get; init; }

        /// <summary>
        /// Gets the projector path, resolved relative to the sidecar's directory.
        /// </summary>
        public string? ProjectorPath { get; init; }

        /// <summary>
        /// Gets the requested tool profile name.
        /// </summary>
        public string? ToolProfile { get; init; }

        /// <summary>
        /// Gets whether vision is explicitly enabled or disabled, or null to use the inferred setting.
        /// </summary>
        public bool? EnableVision { get; init; }
    }
}
