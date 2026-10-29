namespace Simulacrum.AI;

/// <summary>Configuration for local GGUF discovery and request preparation.</summary>
public sealed record LLamaProviderOptions
{
    /// <summary>Directory searched recursively for models. Null uses LLAMA_MODELS_PATH.</summary>
    public string? ModelsDirectoryPath { get; init; }

    /// <summary>Overrides keyed by absolute paths or paths relative to the model directory.</summary>
    public IReadOnlyDictionary<string, LLamaModelOptions> ModelOverrides { get; init; } =
        new Dictionary<string, LLamaModelOptions>();

    /// <summary>Attachment processing defaults.</summary>
    public LLamaInputOptions Input { get; init; } = new();
}

/// <summary>Non-null values override the corresponding model sidecar values.</summary>
public sealed record LLamaModelOptions
{
    /// <summary>Projector GGUF path; relative programmatic paths use the model directory.</summary>
    public string? ProjectorPath { get; init; }

    /// <summary>auto, none, generic-json, or an implemented native profile identifier.</summary>
    public string? ToolProfile { get; init; }

    /// <summary>False prevents projector loading; null inherits discovery configuration.</summary>
    public bool? EnableVision { get; init; }
}

/// <summary>PDF preprocessing mode.</summary>
public enum PdfMode
{
    Auto,
    TextOnly,
    TextAndImages
}

/// <summary>Bounded attachment and PDF rendering settings.</summary>
public sealed record LLamaInputOptions
{
    public PdfMode PdfMode { get; init; } = PdfMode.Auto;
    public long MaxAttachmentBytes { get; init; } = 64L * 1024 * 1024;
    public int MaxImages { get; init; } = 32;
    public int MaxPdfPages { get; init; } = 20;
    public int MaxImagePixels { get; init; } = 16_000_000;
    public int PdfRenderDpi { get; init; } = 144;
    public int PdfMaxEdgePixels { get; init; } = 2048;
}
