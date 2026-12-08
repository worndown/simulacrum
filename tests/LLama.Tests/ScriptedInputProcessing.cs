using System.Runtime.ExceptionServices;
using Simulacrum.AI.Clients.LLama;

namespace Simulacrum.AI.LLama.Tests;

/// <summary>
/// Models media ownership and deliberately independent usage, KV consumption, and positions.
/// The injected processors exercise the same boundaries that native attachment preparation will use.
/// </summary>
internal sealed class ScriptedPreparedPrompt : ILLamaPreparedPrompt
{
    private readonly List<IDisposable> resources = [];
    public int NextPosition { get; init; } = 100;
    public int ImageCount { get; private set; }
    public int PdfPageCount { get; private set; }
    public List<string> ExtractedText { get; } = [];
    public Action<CancellationToken>? OnEvaluate { get; init; }
    public Action? OnDispose { get; init; }
    public bool Disposed { get; private set; }
    public int Evaluations { get; private set; }
    public string AssistantPrefix { get; init; } = string.Empty;
    public int InputTokenCount { get; init; } = 100;
    public int ContextTokenCount { get; init; } = 100;

    public int Evaluate(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(this.Disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        this.Evaluations++;
        this.OnEvaluate?.Invoke(cancellationToken);
        return this.NextPosition;
    }

    public void Dispose()
    {
        if (this.Disposed)
        {
            return;
        }

        this.Disposed = true;
        Exception? failure = null;
        for (int index = this.resources.Count - 1; index >= 0; index--)
        {
            try
            {
                this.resources[index].Dispose();
            }
            catch (Exception exception)
            {
                failure ??= exception;
            }
        }

        this.resources.Clear();
        try
        {
            this.OnDispose?.Invoke();
        }
        catch (Exception exception)
        {
            failure ??= exception;
        }

        if (failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    public void PrepareMedia(
        IEnumerable<ScriptedMediaInput> inputs, ILLamaImageProcessor imageProcessor,
        ILLamaPdfProcessor pdfProcessor, CancellationToken cancellationToken)
    {
        try
        {
            foreach (ScriptedMediaInput input in inputs)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!input.IsPdf)
                {
                    this.OwnImage(imageProcessor.Decode(input.Data, cancellationToken));
                    cancellationToken.ThrowIfCancellationRequested();
                    continue;
                }

                ILLamaPdfDocument document = pdfProcessor.Open(input.Data, cancellationToken);
                this.resources.Add(document);
                cancellationToken.ThrowIfCancellationRequested();
                for (int page = 1; page <= document.PageCount; page++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    this.ExtractedText.Add(document.ExtractText(page, cancellationToken));
                    cancellationToken.ThrowIfCancellationRequested();
                    this.OwnImage(document.RenderPage(page, 144, 2048, cancellationToken));
                    this.PdfPageCount++;
                    cancellationToken.ThrowIfCancellationRequested();
                }
            }
        }
        catch
        {
            // A factory cannot transfer a prompt on failure. It must clean partial acquisitions.
            this.Dispose();
            throw;
        }
    }

    private void OwnImage(ILLamaImage image)
    {
        this.resources.Add(image);
        this.ImageCount++;
    }
}

internal sealed record ScriptedMediaInput(ReadOnlyMemory<byte> Data, bool IsPdf = false);

internal sealed class ScriptedImageProcessor : ILLamaImageProcessor
{
    public Func<ReadOnlyMemory<byte>, CancellationToken, ILLamaImage> OnDecode { get; init; }
        = (_, _) => new ScriptedImage();

    public int Calls { get; private set; }

    public ILLamaImage Decode(ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
    {
        this.Calls++;
        return this.OnDecode(data, cancellationToken);
    }
}

internal sealed class ScriptedImage : ILLamaImage
{
    public Action? OnDispose { get; init; }
    public int DisposeCalls { get; private set; }
    public int Width { get; init; } = 1;
    public int Height { get; init; } = 1;
    public ReadOnlyMemory<byte> RgbPixels { get; init; } = new byte[] { 255, 0, 0 };

    public void Dispose()
    {
        this.DisposeCalls++;
        this.OnDispose?.Invoke();
    }
}

internal sealed class ScriptedPdfProcessor : ILLamaPdfProcessor
{
    public Func<ReadOnlyMemory<byte>, CancellationToken, ILLamaPdfDocument> OnOpen { get; init; }
        = (_, _) => new ScriptedPdfDocument();

    public int Calls { get; private set; }

    public ILLamaPdfDocument Open(ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
    {
        this.Calls++;
        return this.OnOpen(data, cancellationToken);
    }
}

internal sealed class ScriptedPdfDocument : ILLamaPdfDocument
{
    public Func<int, CancellationToken, string> OnExtract { get; init; } = (page, _) => $"Page {page}";
    public Func<int, CancellationToken, ILLamaImage> OnRender { get; init; } = (_, _) => new ScriptedImage();
    public Action? OnDispose { get; init; }
    public int DisposeCalls { get; private set; }
    public List<int> ExtractedPages { get; } = [];
    public List<(int Page, int Dpi, int MaximumEdge)> RenderedPages { get; } = [];
    public int PageCount { get; init; } = 2;

    public string ExtractText(int pageNumber, CancellationToken cancellationToken)
    {
        this.ExtractedPages.Add(pageNumber);
        return this.OnExtract(pageNumber, cancellationToken);
    }

    public ILLamaImage RenderPage(int pageNumber, int dpi, int maximumEdge, CancellationToken cancellationToken)
    {
        this.RenderedPages.Add((pageNumber, dpi, maximumEdge));
        return this.OnRender(pageNumber, cancellationToken);
    }

    public void Dispose()
    {
        this.DisposeCalls++;
        this.OnDispose?.Invoke();
    }
}