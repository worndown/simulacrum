using System.Diagnostics.CodeAnalysis;
using PDFtoImage;
using SkiaSharp;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;
using UglyToad.PdfPig.Exceptions;

namespace Simulacrum.AI.Clients.LLama;

/// <summary>
/// Extracts text with PdfPig and renders selected pages with PDFium, bounding dimensions before allocation.
/// </summary>
internal sealed class LlamaPdfProcessor(int maxImagePixels) : ILlamaPdfProcessor
{
    /// <summary>
    /// Opens a caller-owned PDF document with strict parsing, rejecting encrypted input.
    /// </summary>
    public ILlamaPdfDocument Open(ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        PdfDocument? document = null;
        try
        {
            document = PdfDocument.Open(data, new ParsingOptions { UseLenientParsing = false });
            cancellationToken.ThrowIfCancellationRequested();
            if (document.IsEncrypted)
            {
                throw new NotSupportedException("Encrypted PDFs are unsupported; supply a decrypted PDF.");
            }

            return new Document(document, data, maxImagePixels);
        }
        catch (PdfDocumentEncryptedException exception)
        {
            document?.Dispose();
            throw new NotSupportedException("Encrypted PDFs are unsupported; supply a decrypted PDF.", exception);
        }
        catch
        {
            document?.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Owns a parsed PDF and its encoded data for text extraction and bounded page rendering.
    /// </summary>
    private sealed class Document(PdfDocument document, ReadOnlyMemory<byte> data, int maxPixels) : ILlamaPdfDocument
    {
        private bool disposed;

        /// <summary>
        /// Gets the page count, throwing if the document has been disposed.
        /// </summary>
        public int PageCount
        {
            get
            {
                ObjectDisposedException.ThrowIf(this.disposed, this);
                return document.NumberOfPages;
            }
        }

        /// <summary>
        /// Extracts a valid one-based page's text in content order, checking cancellation before and after extraction.
        /// </summary>
        public string ExtractText(int pageNumber, CancellationToken cancellationToken)
        {
            this.ValidatePage(pageNumber, cancellationToken);
            string text = ContentOrderTextExtractor.GetText(document.GetPage(pageNumber));
            cancellationToken.ThrowIfCancellationRequested();
            return text;
        }

        /// <summary>
        /// Renders a one-based page to owned RGB pixels within the requested edge and configured pixel limits.
        /// </summary>
        [SuppressMessage("Interoperability", "CA1416", Justification = "PDFium rendering is guarded to Windows, Linux, and macOS; PDFtoImage 5.4.0's platform annotations are not recognized by the analyzer.")]
        public ILlamaImage RenderPage(int pageNumber, int dpi, int maximumEdge, CancellationToken cancellationToken)
        {
            this.ValidatePage(pageNumber, cancellationToken);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(dpi);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumEdge);
            if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
            {
                throw new PlatformNotSupportedException("PDF page rendering is unsupported on this platform.");
            }

            // Conversion owns and releases its PDFium document; the stream and bitmap remain scoped here.
            using MemoryStream stream = new(data.ToArray(), writable: false);
            System.Drawing.SizeF size = Conversion.GetPageSize(stream, pageNumber - 1, leaveOpen: true);
            if (!float.IsFinite(size.Width) || !float.IsFinite(size.Height) || size.Width <= 0 || size.Height <= 0)
            {
                throw new InvalidDataException("The PDF page has invalid dimensions.");
            }

            double scale = Math.Min(dpi / 72d, maximumEdge / (double)Math.Max(size.Width, size.Height));
            int width = (int)Math.Clamp(Math.Ceiling(size.Width * scale), 1d, maximumEdge);
            int height = (int)Math.Clamp(Math.Ceiling(size.Height * scale), 1d, maximumEdge);
            if ((long)width * height > maxPixels)
            {
                throw new InvalidDataException($"Rendered PDF dimensions {width} x {height} exceed MaxImagePixels ({maxPixels}).");
            }

            cancellationToken.ThrowIfCancellationRequested();
            stream.Position = 0;
            using SKBitmap bitmap = Conversion.ToImage(stream, pageNumber - 1, leaveOpen: true,
                options: new RenderOptions(Dpi: dpi, Width: width, Height: height, BackgroundColor: SKColors.White));
            cancellationToken.ThrowIfCancellationRequested();
            return LlamaImageProcessor.FromBitmap(bitmap, maxPixels, cancellationToken);
        }

        /// <summary>
        /// Releases the parsed PDF document once.
        /// </summary>
        public void Dispose()
        {
            if (this.disposed)
            {
                return;
            }

            this.disposed = true;
            document.Dispose();
        }

        /// <summary>
        /// Checks document lifetime, cancellation, and the one-based page number.
        /// </summary>
        private void ValidatePage(int pageNumber, CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(this.disposed, this);
            cancellationToken.ThrowIfCancellationRequested();
            if (pageNumber <= 0 || pageNumber > document.NumberOfPages)
            {
                throw new ArgumentOutOfRangeException(nameof(pageNumber));
            }
        }
    }
}