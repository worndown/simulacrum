namespace Simulacrum.AI.Providers;

// Injection boundaries for the forthcoming attachment pipeline. No public media capability
// is enabled here. Implementations own their temporary resources and transfer only the
// returned image/document to the caller; partial failures must release everything acquired.
internal interface ILlamaImageProcessor
{
    ILlamaImage Decode(ReadOnlyMemory<byte> data, CancellationToken cancellationToken);
}

internal interface ILlamaImage : IDisposable
{
    int Width { get; }
    int Height { get; }
    ReadOnlyMemory<byte> RgbPixels { get; }
}

internal interface ILlamaPdfProcessor
{
    ILlamaPdfDocument Open(ReadOnlyMemory<byte> data, CancellationToken cancellationToken);
}

internal interface ILlamaPdfDocument : IDisposable
{
    int PageCount { get; }
    string ExtractText(int pageNumber, CancellationToken cancellationToken);
    ILlamaImage RenderPage(int pageNumber, int dpi, int maximumEdge, CancellationToken cancellationToken);
}
