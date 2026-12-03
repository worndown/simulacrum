namespace Simulacrum.AI.Clients.LLama;

// Injection boundaries for attachment processing. Implementations own temporary resources and transfer only the
// returned image/document to the caller; partial failures must release everything acquired.
/// <summary>
/// Decodes image attachments and transfers ownership of the resulting image to the caller.
/// </summary>
internal interface ILlamaImageProcessor
{
    /// <summary>
    /// Decodes encoded image data into a caller-owned image, observing cancellation.
    /// </summary>
    ILlamaImage Decode(ReadOnlyMemory<byte> data, CancellationToken cancellationToken);
}

/// <summary>
/// Owns decoded image dimensions and packed RGB pixels used for media embeddings.
/// </summary>
internal interface ILlamaImage : IDisposable
{
    /// <summary>
    /// Gets the image width in pixels.
    /// </summary>
    int Width { get; }

    /// <summary>
    /// Gets the image height in pixels.
    /// </summary>
    int Height { get; }

    /// <summary>
    /// Gets packed image pixels with three RGB bytes per pixel.
    /// </summary>
    ReadOnlyMemory<byte> RgbPixels { get; }
}

/// <summary>
/// Opens PDF attachments and transfers ownership of the resulting document to the caller.
/// </summary>
internal interface ILlamaPdfProcessor
{
    /// <summary>
    /// Opens PDF data as a caller-owned document, observing cancellation.
    /// </summary>
    ILlamaPdfDocument Open(ReadOnlyMemory<byte> data, CancellationToken cancellationToken);
}

/// <summary>
/// Owns a PDF document that supports text extraction and page rendering.
/// </summary>
internal interface ILlamaPdfDocument : IDisposable
{
    /// <summary>
    /// Gets the number of pages in the document.
    /// </summary>
    int PageCount { get; }

    /// <summary>
    /// Extracts text from a page identified by its one-based page number.
    /// </summary>
    string ExtractText(int pageNumber, CancellationToken cancellationToken);

    /// <summary>
    /// Renders a one-based page to a caller-owned image using the requested DPI and maximum pixel edge.
    /// </summary>
    ILlamaImage RenderPage(int pageNumber, int dpi, int maximumEdge, CancellationToken cancellationToken);
}
