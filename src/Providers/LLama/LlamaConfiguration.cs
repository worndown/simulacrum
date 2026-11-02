using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using Simulacrum.AI.Clients.LLama;

namespace Simulacrum.AI.Providers;

internal sealed record GgufModelFile(string Path, IReadOnlyDictionary<string, string> Metadata)
{
    public bool IsProjector =>
        this.Metadata.GetValueOrDefault("general.architecture") == "clip" ||
        this.Metadata.GetValueOrDefault("general.type") == "projector" ||
        this.Metadata.ContainsKey("clip.has_vision_encoder") ||
        this.Metadata.ContainsKey("clip.has_audio_encoder");

    public bool HasVision => bool.TryParse(this.Metadata.GetValueOrDefault("clip.has_vision_encoder"), out bool value) && value;
}

internal sealed record LlamaModelConfiguration(
    LLamaModelOptions Options, GgufModelFile? Projector, string? ProjectorSource, string ToolSource, string? VisionSource);

internal static class LlamaConfiguration
{
    public static StringComparer PathComparer { get; } =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    public static string CanonicalPath(string path, string directory) => Path.GetFullPath(path, directory);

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

        Dictionary<string, LLamaModelOptions> result = new Dictionary<string, LLamaModelOptions>(PathComparer);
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

    public static LlamaModelConfiguration Resolve(
        GgufModelFile model,
        string directory,
        LLamaModelOptions? programmatic,
        IReadOnlyList<GgufModelFile> files)
    {
        string sidecarPath = model.Path + ".simulacrum.json";
        Sidecar? sidecar = ReadSidecar(sidecarPath);
        string? projectorPath = programmatic?.ProjectorPath ?? sidecar?.ProjectorPath;
        string? projectorSource = programmatic?.ProjectorPath is not null
            ? "programmatic override"
            : sidecar?.ProjectorPath is not null
                ? $"sidecar '{sidecarPath}'"
                : null;

        GgufModelFile? projector = null;
        if (projectorPath is not null)
        {
            if (string.IsNullOrWhiteSpace(projectorPath))
            {
                throw Error(model.Path, "projectorPath must be a nonblank GGUF path.");
            }

            projectorPath = CanonicalPath(projectorPath, programmatic?.ProjectorPath is not null
                ? directory
                : Path.GetDirectoryName(sidecarPath)!);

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
            if (siblings.Count(f => !f.IsProjector && LlamaModelCapabilities.IsTextModel(f.Metadata)) == 1 && projectors.Length == 1)
            {
                projectorPath = projectors[0].Path;
                projector = projectors[0];
                projectorSource = "unique model/projector pair in the same directory";
            }
        }

        bool? enableVision = programmatic?.EnableVision ?? sidecar?.EnableVision;
        string? visionSource = programmatic?.EnableVision is not null 
            ? "programmatic override"
            : sidecar?.EnableVision is not null
                ? $"sidecar '{sidecarPath}'"
                : null;

        if (enableVision == true && projectorPath is null)
        {
            throw Error(model.Path, "enableVision=true requires projectorPath or exactly one text model and one vision projector in the same directory. Configure projectorPath explicitly for ambiguous directories.");
        }

        string profile = programmatic?.ToolProfile ?? sidecar?.ToolProfile ?? "auto";
        string toolSource = programmatic?.ToolProfile is not null
            ? "programmatic override"
            : sidecar?.ToolProfile is not null
                ? $"sidecar '{sidecarPath}'"
                : "default";

        try
        {
            _ = LlamaToolProfile.Select(profile, model.Metadata);
        }
        catch (InvalidOperationException exception)
        {
            throw Error(model.Path, exception.Message);
        }

        return new LlamaModelConfiguration(
            new LLamaModelOptions
            {
                ProjectorPath = projectorPath,
                ToolProfile = profile,
                EnableVision = enableVision
            },
            projector,
            projectorSource,
            toolSource,
            visionSource);
    }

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

    private static InvalidOperationException Error(string modelPath, string message) =>
        new ChannelClosedException($"Invalid LLaMA configuration for '{modelPath}': {message}");

    private sealed record Sidecar
    {
        public int? SchemaVersion { get; init; }
        public string? ProjectorPath { get; init; }
        public string? ToolProfile { get; init; }
        public bool? EnableVision { get; init; }
    }
}
