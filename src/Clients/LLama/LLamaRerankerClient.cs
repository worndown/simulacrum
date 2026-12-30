using LLama.Native;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Core;

namespace Simulacrum.AI.Clients.LLama;

/// <summary>
/// Reranks text using a supported model-specific GGUF profile and an owned LLamaSharp context.
/// </summary>
/// <remarks>
/// Concurrent requests serialize on one context. Complete prepared inputs must fit the context;
/// causal profiles evaluate them in batches without truncating content. Cancellation waits for
/// any started native operation. Disposal waits for active work and rejects queued/new requests.
/// </remarks>
public sealed class LLamaRerankerClient : RerankerBase
{
    private readonly ILLamaRerankingBackend backend;
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly ILLamaRerankingProfile profile;
    private Exception? resetFailure;
    private int disposed;

    /// <summary>
    /// Creates a reranker with model-default context and independently resolved batch defaults.
    /// </summary>
    /// <param name="modelInfo">A reranking descriptor with an existing GGUF path and supported profile metadata.</param>
    public LLamaRerankerClient(ModelInfo modelInfo)
        : this(modelInfo, null)
    {
    }

    /// <summary>
    /// Creates a reranker with validated local execution settings.
    /// </summary>
    /// <param name="modelInfo">A reranking descriptor with an existing GGUF path and supported profile metadata.</param>
    /// <param name="options">Execution settings, or null for defaults.</param>
    public LLamaRerankerClient(ModelInfo modelInfo, LLamaRerankingOptions? options)
        : this(modelInfo, options, (model, execution, profile) => new LLamaNativeRerankingBackend(model, execution, profile))
    {
    }

    /// <summary>
    /// Creates the selected backend only after managed execution and profile validation.
    /// </summary>
    internal LLamaRerankerClient(ModelInfo modelInfo, LLamaRerankingOptions? options,
        Func<ModelInfo, ExecutionParameters, Qwen3RerankingProfile, ILLamaRerankingBackend> createBackend)
        : base(modelInfo, Provider.LLama)
    {
        ExecutionParameters execution = ValidateOptions(modelInfo, options);

        // TODO: Select a separate Nemotron profile after the next LLamaSharp release adds
        // llama.cpp support. Inspect its input/head/attention contract and pass native
        // reference acceptance first; Qwen's format and yes/no outputs are model-specific.
        Qwen3RerankingProfile selected = new(modelInfo, execution.ModelPath);
        this.profile = selected;
        this.backend = createBackend(modelInfo, execution, selected);
    }

    /// <summary>
    /// Transfers ownership of a scripted backend for model-free execution and lifetime tests.
    /// </summary>
    internal LLamaRerankerClient(ModelInfo modelInfo, ILLamaRerankingBackend backend, ILLamaRerankingProfile profile)
        : base(modelInfo, Provider.LLama)
    {
        ArgumentNullException.ThrowIfNull(backend);
        try
        {
            ArgumentNullException.ThrowIfNull(profile);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(backend.ContextSize);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(backend.BatchSize);
            this.backend = backend;
            this.profile = profile;
        }
        catch
        {
            backend.Dispose();
            throw;
        }
    }

    /// <inheritdoc/>
    public override async Task<RerankResponse> RerankAsync(string query, IEnumerable<string> documents,
        RerankOptions? options = null, CancellationToken cancellationToken = default)
    {
        this.ThrowIfDisposed();
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(query);
        if (string.IsNullOrWhiteSpace(query))
        {
            throw new ArgumentException("Query must contain non-whitespace text.", nameof(query));
        }

        ArgumentNullException.ThrowIfNull(documents);
        int? topN = options?.TopN;
        bool normalize = options?.NormalizeScores ?? false;
        string? instruction = options?.Instruction;
        if (topN is <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(RerankOptions.TopN), topN, "TopN must be positive.");
        }

        string[] candidates = documents.ToArray();
        for (int i = 0; i < candidates.Length; i++)
        {
            if (candidates[i] is null)
            {
                throw new ArgumentException($"Candidate at index {i} is null.", nameof(documents));
            }
        }

        await this.gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        bool touched = false;
        Exception? requestFailure = null;
        try
        {
            this.ThrowIfDisposed();
            cancellationToken.ThrowIfCancellationRequested();
            if (this.resetFailure is not null)
            {
                throw new InvalidOperationException("The reranker's native memory reset failed; create a new client.", this.resetFailure);
            }

            if (candidates.Length == 0)
            {
                return this.Response([], 0, normalize);
            }

            touched = true;
            LLamaToken[][] pairs = new LLamaToken[candidates.Length][];

            // Preflight every prepared pair before evaluating any candidate.
            for (int i = 0; i < pairs.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                LLamaToken[] tokens = this.profile.Prepare(this.backend, query, candidates[i], instruction);
                if (tokens.Length == 0)
                {
                    throw new InvalidOperationException($"Prepared candidate at index {i} has no tokens.");
                }

                if (tokens.Length > this.backend.ContextSize)
                {
                    throw new ArgumentException($"Candidate at index {i} has {tokens.Length} prepared tokens, exceeding the effective context limit of {this.backend.ContextSize} tokens.", nameof(documents));
                }

                if (!this.profile.IsCausal && tokens.Length > this.backend.BatchSize)
                {
                    throw new ArgumentException($"Candidate at index {i} has {tokens.Length} prepared tokens; this noncausal profile requires full-sequence evaluation within the batch limit of {this.backend.BatchSize} tokens (context limit {this.backend.ContextSize}).", nameof(documents));
                }

                pairs[i] = tokens;
            }

            List<RerankResult> scored = new(pairs.Length);
            long usage = 0;
            for (int i = 0; i < pairs.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    this.backend.Reset();
                }
                catch (Exception ex)
                {
                    this.resetFailure = ex;
                    throw;
                }

                LLamaToken[] tokens = pairs[i];
                for (int position = 0; position < tokens.Length;)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    int length = Math.Min(this.backend.BatchSize, tokens.Length - position);
                    await this.backend.EvaluateAsync(tokens.AsMemory(position, length), position, position + length == tokens.Length, cancellationToken).ConfigureAwait(false);
                    cancellationToken.ThrowIfCancellationRequested();
                    position += length;
                }

                float score;
                try
                {
                    float[] output = this.backend.ReadOutput();
                    if (output.Length != this.profile.OutputWidth)
                    {
                        throw new InvalidOperationException("Unexpected classifier output width.");
                    }

                    score = this.profile.ReadScore(output);
                    if (!float.IsFinite(score) || (this.profile.ScoreKind == RerankScoreKind.Probability && (score < 0 || score > 1)))
                    {
                        throw new InvalidOperationException("The native score is not finite or is outside its probability range.");
                    }
                }
                catch (InvalidOperationException ex)
                {
                    throw new InvalidOperationException($"Invalid reranking output for candidate at index {i}: {ex.Message}", ex);
                }

                cancellationToken.ThrowIfCancellationRequested();
                scored.Add(new RerankResult(i, score));
                usage = checked(usage + tokens.LongLength);
            }

            cancellationToken.ThrowIfCancellationRequested();
            IEnumerable<RerankResult> ordered = scored.OrderByDescending(result => result.Score).ThenBy(result => result.Index);
            if (topN.HasValue)
            {
                ordered = ordered.Take(topN.Value);
            }

            if (normalize && this.profile.ScoreKind == RerankScoreKind.Logit)
            {
                ordered = ordered.Select(result => new RerankResult(result.Index, Sigmoid(result.Score)));
            }

            return this.Response(ordered, usage, normalize);
        }
        catch (Exception ex)
        {
            requestFailure = ex;
            throw;
        }
        finally
        {
            try
            {
                if (touched)
                {
                    try
                    {
                        this.backend.Reset();
                    }
                    catch (Exception ex)
                    {
                        this.resetFailure = ex;
                        if (requestFailure is null)
                        {
                            throw new InvalidOperationException("Native reranking memory reset failed; the client is faulted.", ex);
                        }
                    }
                }
            }
            finally
            {
                this.gate.Release();
            }
        }
    }

    /// <inheritdoc/>
    public override void Dispose()
    {
        if (Interlocked.Exchange(ref this.disposed, 1) != 0)
        {
            return;
        }

        this.gate.Wait();
        try
        {
            this.backend.Dispose();
        }
        finally
        {
            this.gate.Release();
        }

        // Keep the semaphore alive for queued callers, who will observe the disposed flag.
    }

    internal static ExecutionParameters ValidateOptions(ModelInfo model, LLamaRerankingOptions? options)
    {
        ArgumentNullException.ThrowIfNull(model);
        if (model.Supports(ModelOperations.Reranking) != true)
        {
            throw new ArgumentException("The model descriptor must advertise the reranking operation.", nameof(model));
        }

        if (model.ContextLength is null)
        {
            throw new ArgumentException("The model context length must be positive.", nameof(model));
        }

        options ??= new LLamaRerankingOptions();
        int context = options.ContextSize ?? model.ContextLength.Value;
        int batch = options.BatchSize ?? 512, microBatch = options.MicroBatchSize ?? 512;
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(context, nameof(LLamaRerankingOptions.ContextSize));
        if (context > model.ContextLength)
        {
            throw new ArgumentOutOfRangeException(nameof(LLamaRerankingOptions.ContextSize), context, $"Context size cannot exceed model context length {model.ContextLength}.");
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(options.GpuLayerCount, -1, nameof(LLamaRerankingOptions.GpuLayerCount));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batch, nameof(LLamaRerankingOptions.BatchSize));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(microBatch, nameof(LLamaRerankingOptions.MicroBatchSize));
        if (microBatch > batch)
        {
            throw new ArgumentOutOfRangeException(nameof(LLamaRerankingOptions.MicroBatchSize), microBatch, $"MicroBatchSize cannot exceed resolved BatchSize {batch}; null sizes independently default to 512.");
        }

        if (model.Properties?.GetValueOrDefault("path") is not string path || string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("Model path metadata is missing or blank.", nameof(model));
        }

        if (!File.Exists(path))
        {
            throw new FileNotFoundException("Reranking GGUF model path does not exist.", path);
        }

        LLamaExecutionValidation.ValidateMetadata(model, ModelOperations.Reranking);
        return new ExecutionParameters(path, context, options.GpuLayerCount, batch, microBatch);
    }

    private static float Sigmoid(float value) => value >= 0
        ? (float)(1 / (1 + Math.Exp(-value)))
        : (float)(Math.Exp(value) / (1 + Math.Exp(value)));

    private RerankResponse Response(IEnumerable<RerankResult> results, long usage, bool normalize) => new(results)
    {
        ModelId = this.ModelInfo.Id,
        ScoreKind = normalize ? RerankScoreKind.Probability : this.profile.ScoreKind,
        Usage = new UsageDetails { InputTokenCount = usage, TotalTokenCount = usage, OutputTokenCount = 0 }
    };

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(Volatile.Read(ref this.disposed) != 0, this);

    internal sealed record ExecutionParameters(string ModelPath, int ContextSize, int GpuLayerCount, int BatchSize, int MicroBatchSize);
}
