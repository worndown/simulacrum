using System.Runtime.ExceptionServices;

namespace Simulacrum.AI.Clients.LLama;

/// <summary>
/// Expands PDFs in place and owns rendered pages until the inner prompt releases its embeddings.
/// </summary>
internal sealed class LLamaPdfPreparedPrompt : ILLamaPreparedPrompt
{
    private readonly List<ILLamaImage> images = [];
    private bool disposed;
    private ILLamaPreparedPrompt? inner;

    /// <summary>
    /// Gets the assistant generation prefix of the expanded prompt.
    /// </summary>
    public string AssistantPrefix => this.inner!.AssistantPrefix;

    /// <summary>
    /// Gets input token usage after PDF pages have been expanded into text and optional images.
    /// </summary>
    public int InputTokenCount => this.inner!.InputTokenCount;

    /// <summary>
    /// Gets the context capacity consumed by the expanded prompt.
    /// </summary>
    public int ContextTokenCount => this.inner!.ContextTokenCount;

    /// <summary>
    /// Evaluates the expanded inner prompt and returns its next decoder position.
    /// </summary>
    public int Evaluate(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(this.disposed, this);
        return this.inner!.Evaluate(cancellationToken);
    }

    /// <summary>
    /// Releases the inner prompt before disposing its rendered PDF page images.
    /// </summary>
    public void Dispose()
    {
        if (this.disposed)
        {
            return;
        }

        this.disposed = true;
        Exception? failure = null;
        try
        {
            this.inner?.Dispose();
        }
        catch (Exception exception)
        {
            failure = exception;
        }

        for (int index = this.images.Count - 1; index >= 0; index--)
        {
            try
            {
                this.images[index].Dispose();
            }
            catch (Exception exception)
            {
                failure ??= exception;
            }
        }

        this.images.Clear();
        if (failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    /// <summary>
    /// Expands selected PDF pages within request limits and prepares an inner prompt that retains rendered page images.
    /// </summary>
    internal static LLamaPdfPreparedPrompt Create(LLamaRequest request, ILLamaPdfProcessor processor,
        Func<LLamaRequest, CancellationToken, ILLamaPreparedPrompt> prepare, CancellationToken cancellationToken)
    {
        LLamaPdfPreparedPrompt prompt = new();
        string? name = null;
        int? currentPage = null;
        try
        {
            List<LLamaRequestMessage> messages = [];
            int selectedCount = 0;
            int imageCount = request.Messages.Sum(message => message.Parts.Count(part => part is LLamaImageRequestPart));
            bool render = request.EffectivePdfMode == PdfMode.TextAndImages;
            foreach (LLamaRequestMessage message in request.Messages)
            {
                List<LLamaRequestPart> parts = [];
                bool expanded = false;
                foreach (LLamaRequestPart part in message.Parts)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (part is not LLamaPdfPart pdf)
                    {
                        parts.Add(part);
                        continue;
                    }

                    expanded = true;
                    name = pdf.Name;
                    currentPage = null;
                    using ILLamaPdfDocument document = processor.Open(pdf.Data, cancellationToken);
                    cancellationToken.ThrowIfCancellationRequested();
                    int count = document.PageCount;
                    if (count <= 0)
                    {
                        throw new InvalidDataException("The PDF contains no pages.");
                    }

                    int selected = pdf.Pages?.Count ?? count;
                    if (selected > request.InputOptions.MaxPdfPages - selectedCount)
                    {
                        throw new InvalidDataException($"Selected PDF pages exceed MaxPdfPages ({request.InputOptions.MaxPdfPages}) across the request.");
                    }

                    selectedCount += selected;
                    if (render && selected > request.InputOptions.MaxImages - imageCount)
                    {
                        throw new InvalidDataException($"Standalone images and rendered PDF pages exceed MaxImages ({request.InputOptions.MaxImages}) across the request.");
                    }

                    if (render)
                    {
                        imageCount += selected;
                    }

                    if (pdf.Pages is not null && pdf.Pages[^1] > count)
                    {
                        throw new InvalidDataException($"Selected page {pdf.Pages[^1]} does not exist; the PDF has {count} pages.");
                    }

                    string label = LLamaConverter.FormatAttachmentName(name ?? "unnamed attachment");
                    parts.Add(new LLamaTextPart($"\n\n[Attachment: {label} (application/pdf)]\n"));
                    List<int> missingText = [];
                    foreach (int page in pdf.Pages ?? Enumerable.Range(1, count))
                    {
                        currentPage = page;
                        cancellationToken.ThrowIfCancellationRequested();
                        string text = document.ExtractText(page, cancellationToken);
                        cancellationToken.ThrowIfCancellationRequested();

                        // Unmapped PDF glyphs can yield NUL, which terminates native chat-template strings.
                        text = text.Replace('\0', '\uFFFD');
                        parts.Add(new LLamaTextPart($"\n[PDF page {page}]\n{text}\n"));
                        if (render)
                        {
                            ILLamaImage image = document.RenderPage(page, request.InputOptions.PdfRenderDpi,
                                request.InputOptions.PdfMaxEdgePixels, cancellationToken);
                            prompt.images.Add(image);
                            cancellationToken.ThrowIfCancellationRequested();
                            if (image.Width <= 0 || image.Height <= 0 ||
                                Math.Max(image.Width, image.Height) > request.InputOptions.PdfMaxEdgePixels ||
                                (long)image.Width * image.Height > request.InputOptions.MaxImagePixels)
                            {
                                throw new InvalidDataException("Rendered PDF page exceeds PdfMaxEdgePixels or MaxImagePixels.");
                            }

                            parts.Add(new LLamaRenderedImagePart(image, $"{name ?? "unnamed attachment"}, page {page}"));
                        }
                        else if (string.IsNullOrWhiteSpace(text))
                        {
                            missingText.Add(page);
                        }

                        parts.Add(new LLamaTextPart($"[End PDF page {page}]\n"));
                    }

                    if (missingText.Count > 0)
                    {
                        throw new NotSupportedException($"Selected PDF pages {string.Join(", ", missingText)} have no extractable text and require vision. Configure a vision projector and PdfMode.Auto or PdfMode.TextAndImages, or select pages with text through llama.pdf.pages.");
                    }

                    parts.Add(new LLamaTextPart($"[End attachment: {label}]\n\n"));
                }

                // Raw assistant framing cannot replace expanded typed attachments, including text-only PDFs.
                messages.Add(new LLamaRequestMessage(message.Role, parts.AsReadOnly(), expanded ? null : message.RawResponse));
            }

            cancellationToken.ThrowIfCancellationRequested();
            prompt.inner = prepare(request.WithMessages(messages.AsReadOnly()), cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return prompt;
        }
        catch (Exception exception)
        {
            prompt.Dispose();
            if (exception is OperationCanceledException or SimulacrumChatException)
            {
                throw;
            }

            throw new SimulacrumChatException(request.ModelInfo,
                $"PDF preparation failed for '{name ?? "unnamed attachment"}'{(currentPage is { } page ? $", page {page}" : "")}: {exception.Message}", exception, Provider.LLama);
        }
    }
}