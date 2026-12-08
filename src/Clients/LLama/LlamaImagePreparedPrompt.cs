using System.Runtime.ExceptionServices;
using LLama.Native;

namespace Simulacrum.AI.Clients.LLama;

/// <summary>
/// Owns a media embedding used to tokenize and evaluate a multimodal prompt.
/// </summary>
internal interface ILLamaMediaEmbedding : IDisposable
{
}

/// <summary>
/// Owns tokenized media chunks; evaluation returns native decoder positions, not token counts.
/// </summary>
internal interface ILLamaMediaChunks : IDisposable
{
    /// <summary>
    /// Gets the total token usage of the text and media chunks.
    /// </summary>
    int TokenCount { get; }

    /// <summary>
    /// Gets the number of chunks to evaluate.
    /// </summary>
    int Count { get; }

    /// <summary>
    /// Gets the first text token, or null when no initial text token is available.
    /// </summary>
    LLamaToken? FirstToken { get; }

    /// <summary>
    /// Evaluates a chunk at the supplied decoder position and returns the next position.
    /// </summary>
    int EvaluateChunk(int index, int position, bool logitsLast);
}

/// <summary>
/// Provides media markers, vocabulary settings, embeddings, and tokenization for multimodal prompts.
/// </summary>
internal interface ILLamaMediaBackend
{
    /// <summary>
    /// Gets the reserved marker that represents an image in the rendered prompt.
    /// </summary>
    string Marker { get; }

    /// <summary>
    /// Gets whether the model requires a beginning-of-sequence token.
    /// </summary>
    bool ShouldAddBos { get; }

    /// <summary>
    /// Gets the vocabulary's beginning-of-sequence token, if defined.
    /// </summary>
    LLamaToken? Bos { get; }

    /// <summary>
    /// Creates a caller-owned media embedding from decoded RGB image pixels.
    /// </summary>
    ILLamaMediaEmbedding CreateEmbedding(ILLamaImage image);

    /// <summary>
    /// Tokenizes prompt text and ordered embeddings into caller-owned media chunks.
    /// </summary>
    ILLamaMediaChunks Tokenize(string prompt, IReadOnlyList<ILLamaMediaEmbedding> embeddings);
}

/// <summary>
/// Owns decoded images, explicit embeddings, and MTMD chunks until evaluation finishes.
/// </summary>
internal sealed class LLamaImagePreparedPrompt : ILLamaPreparedPrompt
{
    private readonly ILLamaGenerationBackend backend;
    private readonly LLamaRequest request;
    private readonly List<IDisposable> resources = [];
    private LLamaToken? bosPrefix;
    private ILLamaMediaChunks chunks = null!;
    private bool disposed;

    /// <summary>
    /// Initializes an image prompt with its generation backend and snapshotted request.
    /// </summary>
    private LLamaImagePreparedPrompt(ILLamaGenerationBackend backend, LLamaRequest request)
        => (this.backend, this.request) = (backend, request);

    /// <summary>
    /// Gets the assistant generation prefix extracted from the rendered prompt.
    /// </summary>
    public string AssistantPrefix { get; private set; } = string.Empty;

    /// <summary>
    /// Gets prompt token usage, including media embeddings and any required beginning-of-sequence token.
    /// </summary>
    public int InputTokenCount { get; private set; }

    /// <summary>
    /// Gets the context capacity consumed by the prepared text and media prompt.
    /// </summary>
    public int ContextTokenCount => this.InputTokenCount;

    /// <summary>
    /// Evaluates the required prefix token and media chunks, checking cancellation between native operations.
    /// </summary>
    public int Evaluate(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(this.disposed, this);
        try
        {
            int position = 0;
            cancellationToken.ThrowIfCancellationRequested();
            if (this.bosPrefix is { } bos)
            {
                this.backend.Decode([bos], 0, logitsLast: false);
                position = 1;
            }

            for (int index = 0; index < this.chunks.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                // Synchronous helper owns the active native operation; cancellation takes effect between chunks.
                position = this.chunks.EvaluateChunk(index, position, logitsLast: index == this.chunks.Count - 1);
                ArgumentOutOfRangeException.ThrowIfNegative(position);
            }

            cancellationToken.ThrowIfCancellationRequested();
            return position;
        }
        catch (Exception exception) when (exception is not OperationCanceledException and not SimulacrumChatException)
        {
            throw new SimulacrumChatException(this.request.ModelInfo, $"MTMD image evaluation failed: {exception.Message}", exception, Provider.LLama);
        }
    }

    /// <summary>
    /// Releases owned chunks, embeddings, and decoded images in reverse acquisition order.
    /// </summary>
    public void Dispose()
    {
        if (this.disposed)
        {
            return;
        }

        this.disposed = true;
        Exception? failure = null;
        for (int i = this.resources.Count - 1; i >= 0; i--)
        {
            try
            {
                this.resources[i].Dispose();
            }
            catch (Exception exception)
            {
                failure ??= exception;
            }
        }

        this.resources.Clear();
        if (failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    /// <summary>
    /// Renders and validates image placeholders, prepares embeddings and chunks, and releases partial resources on failure.
    /// </summary>
    internal static LLamaImagePreparedPrompt Create(ILLamaGenerationBackend backend, ILLamaMediaBackend media,
        ILLamaImageProcessor processor, LLamaRequest request, CancellationToken cancellationToken)
    {
        LLamaImagePreparedPrompt prepared = new(backend, request);
        string? name = null;
        try
        {
            List<(LLamaImageRequestPart Image, string Placeholder)> images = [];
            cancellationToken.ThrowIfCancellationRequested();
            LLamaPrompt prompt = LLamaConverter.FormatPrompt(backend, request, image =>
            {
                string placeholder = "SIMULACRUM_IMAGE_" + Guid.NewGuid().ToString("N");
                images.Add((image, placeholder));
                return placeholder;
            });
            prepared.AssistantPrefix = prompt.AssistantPrefix;
            string text = prompt.Text;

            // The template must preserve every typed image exactly once and in part order.
            int previous = -1;
            foreach ((_, string placeholder) in images)
            {
                int index = text.IndexOf(placeholder, StringComparison.Ordinal);
                if (index <= previous || text.IndexOf(placeholder, index + placeholder.Length, StringComparison.Ordinal) >= 0)
                {
                    throw new InvalidDataException("The chat template did not preserve image order and placeholders exactly once.");
                }

                previous = index;
            }

            if (text.Contains(media.Marker, StringComparison.Ordinal))
            {
                throw new InvalidDataException("The rendered chat contains a reserved MTMD media marker outside a typed image.");
            }

            List<ILLamaMediaEmbedding> embeddings = [];
            foreach ((LLamaImageRequestPart image, string placeholder) in images)
            {
                name = image.Name;
                cancellationToken.ThrowIfCancellationRequested();
                ILLamaImage decoded = image switch
                {
                    LLamaImagePart encoded => processor.Decode(encoded.Data, cancellationToken),
                    LLamaRenderedImagePart rendered => rendered.Image,
                    _ => throw new NotSupportedException($"Unsupported image part: {image.GetType().Name}.")
                };

                // Rendered pages belong to the outer PDF prompt; embeddings are released before page images.
                if (image is LLamaImagePart)
                {
                    prepared.resources.Add(decoded);
                }

                cancellationToken.ThrowIfCancellationRequested();
                if (decoded.Width <= 0 || decoded.Height <= 0 || (long)decoded.Width * decoded.Height > request.InputOptions.MaxImagePixels)
                {
                    throw new InvalidDataException($"Image dimensions exceed the configured MaxImagePixels limit of {request.InputOptions.MaxImagePixels}.");
                }

                if ((long)decoded.Width * decoded.Height * 3 != decoded.RgbPixels.Length)
                {
                    throw new InvalidDataException("Decoded image must contain exactly three RGB bytes per pixel.");
                }

                ILLamaMediaEmbedding embed = media.CreateEmbedding(decoded);
                prepared.resources.Add(embed);
                embeddings.Add(embed);
                cancellationToken.ThrowIfCancellationRequested();
                text = text.Replace(placeholder, media.Marker, StringComparison.Ordinal);
            }

            prepared.chunks = media.Tokenize(text, embeddings);
            prepared.resources.Add(prepared.chunks);
            cancellationToken.ThrowIfCancellationRequested();
            if (media.ShouldAddBos)
            {
                LLamaToken bos = media.Bos ?? throw new InvalidOperationException("The vocabulary requires BOS but has no BOS token.");
                if (prepared.chunks.FirstToken != bos)
                {
                    prepared.bosPrefix = bos;
                }
            }

            prepared.InputTokenCount = checked(prepared.chunks.TokenCount + (prepared.bosPrefix.HasValue ? 1 : 0));
            return prepared;
        }
        catch (Exception exception)
        {
            prepared.Dispose();
            if (exception is OperationCanceledException or SimulacrumChatException)
            {
                throw;
            }

            throw new SimulacrumChatException(request.ModelInfo, $"Image preparation failed for '{name ?? "unnamed image"}': {exception.Message}", exception, Provider.LLama);
        }
    }
}