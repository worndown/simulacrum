using LLama.Native;

namespace Simulacrum.AI.Clients.LLama;

/// <summary>
/// Owns the resources needed to evaluate a prepared prompt. The generation runner disposes
/// it before the backend, including on overflow, cancellation, or native failure.
/// </summary>
internal interface ILlamaPreparedPrompt : IDisposable
{
    /// <summary>
    /// Gets the assistant generation prefix used to interpret generated text.
    /// </summary>
    string AssistantPrefix { get; }

    /// <summary>
    /// Input usage, including media embeddings and required special tokens.
    /// </summary>
    int InputTokenCount { get; }

    /// <summary>
    /// Context/KV capacity consumed by the prompt, independently of decoder positions.
    /// </summary>
    int ContextTokenCount { get; }

    /// <summary>
    /// Evaluates the prompt and returns the next decoder position. Check cancellation between
    /// chunks and let an active native operation finish before releasing its resources.
    /// </summary>
    int Evaluate(CancellationToken cancellationToken);
}

/// <summary>
/// Adapts existing text tokenization and batching to the prepared-prompt boundary.
/// </summary>
internal sealed class LlamaTextPreparedPrompt : ILlamaPreparedPrompt
{
    private readonly ILlamaGenerationBackend backend;
    private readonly LLamaToken[] tokens;

    /// <summary>
    /// Initializes a text prompt with its backend, rendered assistant prefix, and tokenized input.
    /// </summary>
    private LlamaTextPreparedPrompt(ILlamaGenerationBackend backend, LlamaPrompt prompt, LLamaToken[] tokens)
    {
        this.backend = backend;
        this.AssistantPrefix = prompt.AssistantPrefix;
        this.tokens = tokens;
    }

    /// <summary>
    /// Gets the assistant generation prefix extracted from the rendered text prompt.
    /// </summary>
    public string AssistantPrefix { get; }

    /// <summary>
    /// Gets the number of tokens in the prepared text prompt.
    /// </summary>
    public int InputTokenCount => this.tokens.Length;

    /// <summary>
    /// Gets the context capacity consumed by the text prompt tokens.
    /// </summary>
    public int ContextTokenCount => this.tokens.Length;

    /// <summary>
    /// Evaluates text tokens in backend-sized batches and returns the next decoder position.
    /// </summary>
    public int Evaluate(CancellationToken cancellationToken)
    {
        int batchSize = this.backend.BatchSize;
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batchSize);
        for (int offset = 0; offset < this.tokens.Length;)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int count = Math.Min(batchSize, this.tokens.Length - offset);
            this.backend.Decode(this.tokens.AsSpan(offset, count), offset, logitsLast: offset + count == this.tokens.Length);
            offset += count;
        }

        return this.tokens.Length;
    }

    /// <summary>
    /// Completes prompt disposal; text prompts own no unmanaged resources.
    /// </summary>
    public void Dispose()
    {
    }

    /// <summary>
    /// Renders and tokenizes a snapshotted text request, checking cancellation during preparation.
    /// </summary>
    internal static LlamaTextPreparedPrompt Create(
        ILlamaGenerationBackend backend, LlamaRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        LlamaPrompt prompt = LlamaConverter.FormatPrompt(backend, request);
        cancellationToken.ThrowIfCancellationRequested();
        LLamaToken[] tokens = backend.Tokenize(prompt.Text);
        cancellationToken.ThrowIfCancellationRequested();
        return new LlamaTextPreparedPrompt(backend, prompt, tokens);
    }
}