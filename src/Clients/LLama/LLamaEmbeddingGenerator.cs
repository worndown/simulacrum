using LLama;
using LLama.Common;
using LLama.Native;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Core;

namespace Simulacrum.AI.Clients.LLama;

/// <summary>
/// Llama embedding generator.
/// </summary>
public class LLamaEmbeddingGenerator : EmbeddingGeneratorBase, IEmbeddingGenerator<string, Embedding<float>>
{
    private readonly SemaphoreSlim generationGate = new(1, 1);
    private readonly LLamaModelResources? modelResources;
    private readonly LLamaEmbedder? embedder;
    private readonly Func<string, CancellationToken, Task<IReadOnlyList<float[]>>> getEmbeddings;
    private readonly Func<string, int> countTokens;
    private readonly uint contextSize;
    private readonly uint batchSize;

    /// <summary>
    /// Initializes an embedding generator with the model's default execution settings.
    /// </summary>
    /// <param name="modelInfo">Embedding model info.</param>
    public LLamaEmbeddingGenerator(IEmbeddingModelInfo modelInfo)
        : this(modelInfo, null)
    {
    }

    /// <summary>
    /// Initializes an embedding generator with the specified execution settings.
    /// </summary>
    /// <param name="modelInfo">Embedding model info.</param>
    /// <param name="options">Embedding options</param>
    public LLamaEmbeddingGenerator(IEmbeddingModelInfo modelInfo, LLamaEmbeddingOptions? options)
        : base(modelInfo ?? throw new ArgumentNullException(nameof(modelInfo)), Provider.LLama)
    {
        ExecutionParameters execution = ValidateOptions(modelInfo, options);
        this.contextSize = execution.ContextSize;
        this.batchSize = execution.ResolvedBatchSize;
        LLamaNativeLogging.EnsureInitialized();
        ModelParams parameters = new(execution.ModelPath)
        {
            GpuLayerCount = execution.GpuLayerCount,
            Embeddings = true,
            ContextSize = execution.ContextSize
        };

        if (execution.BatchSize is { } batchSize)
        {
            parameters.BatchSize = batchSize;
        }

        if (execution.UBatchSize is { } microBatchSize)
        {
            parameters.UBatchSize = microBatchSize;
        }

        LLamaWeights weights = LLamaWeights.LoadFromFile(parameters);
        ILLamaProjector? projector = null;
        try
        {
            this.countTokens = value => weights.Tokenize(value, true, true, parameters.Encoding).Length;

            // LLamaEmbedder disposes its initial context before returning from its constructor.
            // Inspect the effective native pooling while this temporary context is still alive.
            using (LLamaContext context = weights.CreateContext(parameters))
            {
                ValidateSequencePooling(context.NativeHandle.PoolingType);
            }

            projector = LLamaProjector.Load(modelInfo, weights, execution.GpuLayerCount);
            if (projector is not null)
            {
                this.ModelInfo = LLamaModelCapabilities.VerifyEmbeddingProjector(modelInfo, projector);
            }

            this.modelResources = new LLamaModelResources(weights, projector);
            this.embedder = new LLamaEmbedder(weights, parameters);
            this.getEmbeddings = this.embedder.GetEmbeddings;
        }
        catch
        {
            (this.modelResources ?? new LLamaModelResources(weights, projector)).Dispose();
            throw;
        }
    }

    /// <summary>
    /// Initializes an embedding generator with an embedding operation without loading native weights.
    /// </summary>
    internal LLamaEmbeddingGenerator(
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
        try
        {
            this.embedder?.Dispose();
        }
        finally
        {
            this.modelResources?.Dispose();
        }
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

        await this.generationGate.WaitAsync(cancellationToken).ConfigureAwait(false);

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
            this.generationGate.Release();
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

        ExecutionParameters parameters = new(
            GetModelPath(modelInfo), (uint)contextSize, options.GpuLayerCount,
            (uint?)options.BatchSize, (uint?)options.MicroBatchSize);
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
        string ModelPath, uint ContextSize, int GpuLayerCount, uint? BatchSize, uint? UBatchSize)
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
            throw new NotSupportedException($"Effective model-default pooling '{pooling}' cannot produce a supported sequence embedding. Supported model-default sequence pooling (Mean, CLS, or Last) is required; per-token, rank, unspecified, and unknown pooling are not supported.");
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

