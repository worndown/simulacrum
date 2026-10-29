using LLama.Common;
using LLama.Native;

namespace Simulacrum.AI.Providers;

/// <summary>
/// Owns the resources needed to evaluate a prepared prompt. The generation runner disposes
/// it before the backend, including on overflow, cancellation, or native failure.
/// </summary>
internal interface ILlamaPreparedPrompt : IDisposable
{
    string AssistantPrefix { get; }

    /// <summary>Input usage, including media embeddings and required special tokens.</summary>
    int InputTokenCount { get; }

    /// <summary>Context/KV capacity consumed by the prompt, independently of decoder positions.</summary>
    int ContextTokenCount { get; }

    /// <summary>
    /// Evaluates the prompt and returns the next decoder position. Check cancellation between
    /// chunks and let an active native operation finish before releasing its resources.
    /// </summary>
    int Evaluate(CancellationToken cancellationToken);
}

/// <summary>Adapts existing text tokenization and batching to the prepared-prompt boundary.</summary>
internal sealed class LlamaTextPreparedPrompt : ILlamaPreparedPrompt
{
    private readonly ILlamaGenerationBackend backend;
    private readonly LLamaToken[] tokens;

    private LlamaTextPreparedPrompt(ILlamaGenerationBackend backend, LlamaPrompt prompt, LLamaToken[] tokens)
    {
        this.backend = backend;
        this.AssistantPrefix = prompt.AssistantPrefix;
        this.tokens = tokens;
    }

    public string AssistantPrefix { get; }
    public int InputTokenCount => this.tokens.Length;
    public int ContextTokenCount => this.tokens.Length;

    internal static LlamaTextPreparedPrompt Create(
        ILlamaGenerationBackend backend, LlamaRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        LlamaPrompt prompt = backend.FormatPrompt(LlamaConverter.ToChatHistory(request));
        cancellationToken.ThrowIfCancellationRequested();
        LLamaToken[] tokens = backend.Tokenize(prompt.Text);
        cancellationToken.ThrowIfCancellationRequested();
        return new(backend, prompt, tokens);
    }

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

    public void Dispose() { } // Text prompts own no unmanaged resources.
}
