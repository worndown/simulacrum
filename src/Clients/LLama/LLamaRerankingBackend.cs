using LLama;
using LLama.Common;
using LLama.Native;

namespace Simulacrum.AI.Clients.LLama;

/// <summary>
/// All members are accessed under the client's gate, including tokenization, reset, and disposal.
/// </summary>
internal interface ILLamaRerankingBackend : IDisposable
{
    int ContextSize { get; }
    int BatchSize { get; }
    LLamaToken[] Tokenize(string text);
    Task EvaluateAsync(ReadOnlyMemory<LLamaToken> tokens, int position, bool final, CancellationToken cancellationToken);
    float[] ReadOutput();
    void Reset();
}

/// <summary>
/// Owns one model, optional projector, and context; evaluates sequence zero without sampling or generation.
/// </summary>
internal sealed class LLamaNativeRerankingBackend : ILLamaRerankingBackend
{
    private readonly LLamaBatch batch = new();
    private readonly LLamaContext context;
    private readonly LLamaModelResources modelResources;
    private readonly int outputWidth;
    private readonly LLamaWeights weights;

    internal LLamaNativeRerankingBackend(IRerankingModelInfo model, LLamaRerankerClient.ExecutionParameters execution, Qwen3RerankingProfile profile)
    {
        LLamaNativeLogging.EnsureInitialized();
        ModelParams parameters = new(execution.ModelPath)
        {
            ContextSize = (uint)execution.ContextSize,
            GpuLayerCount = execution.GpuLayerCount,
            BatchSize = (uint)execution.BatchSize,
            UBatchSize = (uint)execution.MicroBatchSize,
            Embeddings = true,
            PoolingType = LLamaPoolingType.Rank,
            AttentionType = LLamaAttentionType.Causal,
            NoKqvOffload = execution.GpuLayerCount == 0,
            OpOffload = execution.GpuLayerCount != 0,

            // The pinned native backend's reduced-precision KV/flash defaults changed scores
            // across prompt chunk sizes. FP32 KV and ordinary attention pass the Qwen
            // full-prompt/chunk equivalence checks, at the cost of additional KV memory.
            FlashAttention = false,
            TypeK = GGMLType.GGML_TYPE_F32,
            TypeV = GGMLType.GGML_TYPE_F32,
            SeqMax = 1
        };
        this.weights = LLamaWeights.LoadFromFile(parameters);
        LLamaContext? created = null;
        try
        {
            if (this.weights.Metadata.GetValueOrDefault("general.architecture") != profile.Architecture ||
                !this.weights.NativeHandle.HasDecoder || this.weights.NativeHandle.HasEncoder || this.weights.EmbeddingSize != profile.HeadInputWidth)
            {
                throw new NotSupportedException("Qwen3 requires a decoder-only model and a classification head matching its hidden width.");
            }

            created = this.weights.CreateContext(parameters);
            if (created.NativeHandle.PoolingType != LLamaPoolingType.Rank)
            {
                throw new NotSupportedException("Qwen3 requires effective native rank pooling.");
            }

            this.ContextSize = Math.Min(execution.ContextSize, checked((int)created.ContextSize));
            this.BatchSize = Math.Min(execution.BatchSize, checked((int)created.BatchSize));
            if (this.ContextSize <= 0 || this.BatchSize <= 0 || created.NativeHandle.UBatchSize == 0 ||
                created.NativeHandle.UBatchSize > created.BatchSize)
            {
                throw new NotSupportedException("Invalid effective native context or batch settings for Qwen3 rank evaluation.");
            }

            this.outputWidth = profile.OutputWidth;
            this.Projector = LLamaProjector.Load(model, this.weights, execution.GpuLayerCount);
            this.modelResources = new LLamaModelResources(this.weights, this.Projector);
            this.context = created;
        }
        catch
        {
            try
            {
                created?.Dispose();
            }
            finally
            {
                (this.modelResources ?? new LLamaModelResources(this.weights, this.Projector)).Dispose();
            }

            throw;
        }
    }

    public int ContextSize { get; }
    public int BatchSize { get; }

    internal ILLamaProjector? Projector { get; }

    public LLamaToken[] Tokenize(string text) => this.context.Tokenize(text, addBos: false, special: true);

    public async Task EvaluateAsync(ReadOnlyMemory<LLamaToken> tokens, int position, bool final, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        this.batch.Clear();
        for (int i = 0; i < tokens.Length; i++)
        {
            this.batch.Add(tokens.Span[i], position + i, (LLamaSeqId)0, final && i == tokens.Length - 1);
        }

        // Await the actual Task.Run native operation. Cancellation must never release the context while it is running.
        DecodeResult result = await this.context.DecodeAsync(this.batch, cancellationToken).ConfigureAwait(false);
        if (result != DecodeResult.Ok)
        {
            throw new InvalidOperationException($"Native Qwen3 rank evaluation failed: {result}.");
        }

        cancellationToken.ThrowIfCancellationRequested();
    }

    public float[] ReadOutput()
    {
        // LLamaSharp 0.30 reports hidden width for rank output. Only the independently validated
        // classifier prefix is addressable; never enumerate/copy the reported hidden-width span.
        return this.context.NativeHandle.GetEmbeddingsSeq((LLamaSeqId)0)[..this.outputWidth].ToArray();
    }

    public void Reset() => this.context.NativeHandle.MemoryClear();

    public void Dispose()
    {
        try
        {
            this.context.Dispose();
        }
        finally
        {
            this.modelResources.Dispose();
        }
    }
}
