using LLama;
using LLama.Common;
using LLama.Native;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Core;

namespace Simulacrum.AI.Clients.LLama;

/// <summary>
/// Llama embedding generator.
/// </summary>
public class LlamaEmbeddingGenerator : EmbeddingGeneratorBase, IEmbeddingGenerator<string, Embedding<float>>
{
    private readonly LLamaWeights? weights;
    private readonly LLamaEmbedder? embedder;
    private readonly Func<string, CancellationToken, Task<IReadOnlyList<float[]>>> getEmbeddings;
    private readonly Func<string, int> countTokens;
    private readonly uint contextSize;
    private readonly uint batchSize;
    private readonly SemaphoreSlim sync = new(1);

    /// <summary>
    /// Initializes an embedding generator with the model's default execution settings.
    /// </summary>
    /// <param name="modelInfo">Embedding model info.</param>
    public LlamaEmbeddingGenerator(IEmbeddingModelInfo modelInfo)
        : this(modelInfo, null)
    {
    }

    /// <summary>
    /// Initializes an embedding generator with the specified execution settings.
    /// </summary>
    /// <param name="modelInfo">Embedding model info.</param>
    /// <param name="options">Embedding options</param>
    public LlamaEmbeddingGenerator(IEmbeddingModelInfo modelInfo, LLamaEmbeddingOptions? options)
        : base(modelInfo ?? throw new ArgumentNullException(nameof(modelInfo)), Provider.LLama)
    {
        ExecutionParameters execution = ValidateOptions(modelInfo, options);
        this.contextSize = execution.ContextSize;
        this.batchSize = execution.ResolvedBatchSize;
        ModelParams parameters = new(execution.ModelPath)
        {
            GpuLayerCount = execution.GpuLayerCount,
            Embeddings = true,
            ContextSize = execution.ContextSize,
            PoolingType = execution.PoolingType,
            AttentionType = execution.AttentionType
        };

        if (execution.BatchSize is { } batchSize)
        {
            parameters.BatchSize = batchSize;
        }

        if (execution.UBatchSize is { } microBatchSize)
        {
            parameters.UBatchSize = microBatchSize;
        }

        this.weights = LLamaWeights.LoadFromFile(parameters);
        try
        {
            this.countTokens = value => this.weights.Tokenize(value, true, true, parameters.Encoding).Length;

            // LLamaEmbedder disposes its initial context before returning from its constructor.
            // Inspect the effective native pooling while this temporary context is still alive.
            using (LLamaContext context = this.weights.CreateContext(parameters))
            {
                ValidateSequencePooling(context.NativeHandle.PoolingType);
            }

            this.embedder = new LLamaEmbedder(this.weights, parameters);
            this.getEmbeddings = this.embedder.GetEmbeddings;
        }
        catch
        {
            this.weights.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Initializes an embedding generator with an embedding operation without loading native weights.
    /// </summary>
    internal LlamaEmbeddingGenerator(
        Func<string, CancellationToken, Task<IReadOnlyList<float[]>>> getEmbeddings,
        IEmbeddingModelInfo modelInfo,
        Func<string, int> countTokens,
        uint contextSize,
        uint batchSize)
        : base(modelInfo ?? throw new ArgumentNullException(nameof(modelInfo)), Provider.LLama)
    {
        this.getEmbeddings = getEmbeddings ?? throw new ArgumentNullException(nameof(getEmbeddings));
        this.countTokens = countTokens ?? throw new ArgumentNullException(nameof(countTokens));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(contextSize);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batchSize);
        this.contextSize = contextSize;
        this.batchSize = batchSize;
    }

    /// <summary>
    /// Performs application-defined tasks associated with freeing, releasing, or resetting unmanaged resources.
    /// </summary>
    public void Dispose()
    {
        this.embedder?.Dispose();
        this.weights?.Dispose();
    }

    /// <summary>Generates embeddings for each of the supplied <paramref name="values" />.</summary>
    /// <param name="values">The sequence of values for which to generate embeddings.</param>
    /// <param name="options">The embedding generation options with which to configure the request.</param>
    /// <param name="cancellationToken">The <see cref="T:System.Threading.CancellationToken" /> to monitor for cancellation requests.</param>
    /// <returns>The generated embeddings.</returns>
    public async Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(IEnumerable<string> values, EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default)
    {
        if (options?.Dimensions is { } dimensions && dimensions != this.ModelInfo.DefaultDimensions)
        {
            throw new ArgumentException($"Invalid number of dimensions. Model {this.ModelInfo.Id} has embedding length {this.ModelInfo.DefaultDimensions}.");
        }

        int inputTokens = 0;
        List<Embedding<float>> embeddings = new();

        await this.sync.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            int inputIndex = 0;
            foreach (string value in values)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int tokenCount = this.countTokens(value);
                if (tokenCount > this.contextSize)
                {
                    throw new ArgumentException($"Input at index {inputIndex} has {tokenCount} tokens, longer than the context window of {this.contextSize} tokens.", nameof(values));
                }

                if (tokenCount > this.batchSize)
                {
                    throw new ArgumentException($"Input at index {inputIndex} has {tokenCount} tokens, exceeding the batch limit of {this.batchSize} tokens. Increase BatchSize and MicroBatchSize together, subject to the configured context limit of {this.contextSize} tokens.", nameof(values));
                }

                inputTokens += tokenCount;
                IReadOnlyList<float[]> embedding = await this.getEmbeddings(value, cancellationToken).ConfigureAwait(false);
                if (embedding.Count != 1)
                {
                    throw new InvalidOperationException($"Model {this.ModelInfo.Id} returned {embedding.Count} embedding vectors for one input; exactly one sequence vector is required.");
                }

                if (embedding[0] is not { } vector || vector.Length != this.ModelInfo.DefaultDimensions)
                {
                    throw new InvalidOperationException($"Model {this.ModelInfo.Id} returned an embedding with {embedding[0]?.Length ?? 0} dimensions; expected {this.ModelInfo.DefaultDimensions}.");
                }

                embeddings.Add(new Embedding<float>(vector));
                inputIndex++;
            }
        }
        finally
        {
            this.sync.Release();
        }

        return new GeneratedEmbeddings<Embedding<float>>(embeddings)
        {
            Usage = new UsageDetails
            {
                InputTokenCount = inputTokens,
                TotalTokenCount = inputTokens
            }
        };
    }

    /// <summary>
    /// Validates execution settings without constructing native SDK objects.
    /// </summary>
    /// <param name="modelInfo">Model info.</param>
    /// <param name="options">Embedding options.</param>
    /// <returns>Validated execution parameters.</returns>
    internal static ExecutionParameters ValidateOptions(IEmbeddingModelInfo modelInfo, LLamaEmbeddingOptions? options)
    {
        ArgumentNullException.ThrowIfNull(modelInfo);
        options ??= new LLamaEmbeddingOptions();

        int contextSize = options.ContextSize ?? modelInfo.ContextLength;
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(contextSize, nameof(LLamaEmbeddingOptions.ContextSize));
        if (contextSize > modelInfo.ContextLength)
        {
            throw new ArgumentOutOfRangeException(nameof(LLamaEmbeddingOptions.ContextSize), contextSize,
                $"Context size cannot exceed the model context length of {modelInfo.ContextLength} tokens.");
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(options.GpuLayerCount, -1, nameof(LLamaEmbeddingOptions.GpuLayerCount));
        if (options.BatchSize is { } batchSize)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batchSize, nameof(LLamaEmbeddingOptions.BatchSize));
        }

        if (options.MicroBatchSize is { } microBatchSize)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(microBatchSize, nameof(LLamaEmbeddingOptions.MicroBatchSize));
        }

        LLamaPoolingType pooling = options.Pooling switch
        {
            LLamaEmbeddingPooling.Auto => LLamaPoolingType.Unspecified,
            LLamaEmbeddingPooling.Mean => LLamaPoolingType.Mean,
            LLamaEmbeddingPooling.Cls => LLamaPoolingType.CLS,
            LLamaEmbeddingPooling.Last => LLamaPoolingType.Last,
            _ => throw new ArgumentOutOfRangeException(nameof(LLamaEmbeddingOptions.Pooling), options.Pooling, "Unrecognized embedding pooling method.")
        };

        LLamaAttentionType attention = options.Attention switch
        {
            LLamaEmbeddingAttention.Auto => LLamaAttentionType.Unspecified,
            LLamaEmbeddingAttention.Causal => LLamaAttentionType.Causal,
            LLamaEmbeddingAttention.NonCausal => LLamaAttentionType.NonCausal,
            _ => throw new ArgumentOutOfRangeException(nameof(LLamaEmbeddingOptions.Attention), options.Attention, "Unrecognized embedding attention mode.")
        };

        if (!options.Normalize)
        {
            throw new NotSupportedException("Normalize = false is not supported because LLamaSharp always L2-normalizes embedding vectors.");
        }

        ExecutionParameters parameters = new(
            GetModelPath(modelInfo), (uint)contextSize, options.GpuLayerCount,
            (uint?)options.BatchSize, (uint?)options.MicroBatchSize, pooling, attention);
        if (parameters.ResolvedBatchSize != parameters.ResolvedUBatchSize)
        {
            throw new NotSupportedException($"LLamaSharp requires equal resolved BatchSize and MicroBatchSize values ({parameters.ResolvedBatchSize} != {parameters.ResolvedUBatchSize}). Null values independently retain SDK defaults; configure both sizes to the same value.");
        }

        return parameters;
    }

    /// <summary>
    /// Validated settings used to build one shared SDK model configuration.
    /// </summary>
    internal sealed record ExecutionParameters(
        string ModelPath, uint ContextSize, int GpuLayerCount, uint? BatchSize, uint? UBatchSize,
        LLamaPoolingType PoolingType, LLamaAttentionType AttentionType)
    {
        // Pinned LLamaSharp 0.30.0 defaults. ModelParams initializes native tensor splits,
        // so batch compatibility must be resolved before constructing it. Recheck on SDK upgrades.
        internal uint ResolvedBatchSize => this.BatchSize ?? 512;

        internal uint ResolvedUBatchSize => this.UBatchSize ?? 512;
    }

    /// <summary>
    /// Requires effective native pooling to produce a single sequence embedding.
    /// </summary>
    /// <param name="pooling">Effective pooling from a live native context.</param>
    internal static void ValidateSequencePooling(LLamaPoolingType pooling)
    {
        if (pooling is not (LLamaPoolingType.Mean or LLamaPoolingType.CLS or LLamaPoolingType.Last))
        {
            throw new NotSupportedException($"Effective pooling '{pooling}' cannot produce a supported sequence embedding. Use Mean, Cls, or Last; per-token, rank, and unknown pooling are not supported.");
        }
    }

    /// <summary>
    /// Extracts model path from model info.
    /// </summary>
    /// <param name="modelInfo">Model info.</param>
    /// <returns>Model path.</returns>
    private static string GetModelPath(IModelInfo modelInfo)
    {
        if (modelInfo.Properties is null ||
            !modelInfo.Properties.TryGetValue("path", out object? path) ||
            path is not string modelPath ||
            string.IsNullOrWhiteSpace(modelPath))
        {
            throw new InvalidOperationException("Model path metadata is missing or blank.");
        }

        return modelPath;
    }
}

