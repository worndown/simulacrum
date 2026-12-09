namespace Simulacrum.AI;

/// <summary>
/// Configuration for local GGUF discovery and request preparation.
/// </summary>
public sealed record LLamaProviderOptions
{
    /// <summary>
    /// Directory searched recursively for models. Null uses LLAMA_MODELS_PATH.
    /// </summary>
    public string? ModelsDirectoryPath { get; init; }

    /// <summary>
    /// Overrides keyed by absolute paths or paths relative to the model directory.
    /// </summary>
    public IReadOnlyDictionary<string, LLamaModelOptions> ModelOverrides { get; init; } = new Dictionary<string, LLamaModelOptions>();

    /// <summary>
    /// Attachment processing defaults.
    /// </summary>
    public LLamaInputOptions Input { get; init; } = new();
}

/// <summary>
/// Non-null values override the corresponding model sidecar values.
/// </summary>
public sealed record LLamaModelOptions
{
    /// <summary>
    /// Selects None, Chat, Embeddings, or Reranking; null uses metadata classification.
    /// Combined operations are not supported.
    /// </summary>
    public ModelOperations? Operations { get; init; }

    /// <summary>
    /// Positive embedding vector width; null uses the declared output or hidden width.
    /// This setting alone does not identify an embedding model. Reranking does not consume it;
    /// a supplied value must still be positive.
    /// </summary>
    public int? EmbeddingDimensions { get; init; }

    /// <summary>
    /// Projector GGUF path; relative programmatic paths use the model directory.
    /// </summary>
    public string? ProjectorPath { get; init; }

    /// <summary>
    /// auto, none, generic-json, or an implemented native profile identifier.
    /// </summary>
    public string? ToolProfile { get; init; }

    /// <summary>
    /// False prevents projector loading; null inherits discovery configuration.
    /// </summary>
    public bool? EnableVision { get; init; }
}

/// <summary>
/// PDF preprocessing mode.
/// </summary>
public enum PdfMode
{
    /// <summary>
    /// Extracts text and renders pages for verified vision clients; otherwise extracts text only.
    /// </summary>
    Auto,

    /// <summary>
    /// Extracts PDF text without rendering pages.
    /// </summary>
    TextOnly,

    /// <summary>
    /// Extracts PDF text and renders selected pages as images.
    /// </summary>
    TextAndImages
}

/// <summary>
/// Bounded attachment and PDF rendering settings.
/// </summary>
public sealed record LLamaInputOptions
{
    /// <summary>
    /// Auto extracts text and renders pages for verified vision clients, or extracts text only otherwise.
    /// </summary>
    public PdfMode PdfMode { get; init; } = PdfMode.Auto;
    
    /// <summary>
    /// Gets the maximum total attachment size in bytes across the request history.
    /// </summary>
    public long MaxAttachmentBytes { get; init; } = 64L * 1024 * 1024;
    
    /// <summary>
    /// Total standalone images and rendered PDF pages across the request history.
    /// </summary>
    public int MaxImages { get; init; } = 32;
    
    /// <summary>
    /// Total selected PDF pages across the request history; all pages are selected by default.
    /// </summary>
    public int MaxPdfPages { get; init; } = 20;

    /// <summary>
    /// Gets the maximum pixel count for an individual decoded image or rendered PDF page.
    /// </summary>
    public int MaxImagePixels { get; init; } = 16_000_000;
    
    /// <summary>
    /// Gets the target resolution in dots per inch for rendering PDF pages.
    /// </summary>
    public int PdfRenderDpi { get; init; } = 144;
    
    /// <summary>
    /// Gets the maximum width or height in pixels for a rendered PDF page.
    /// </summary>
    public int PdfMaxEdgePixels { get; init; } = 2048;
}
