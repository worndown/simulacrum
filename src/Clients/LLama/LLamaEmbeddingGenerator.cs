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
    /// <summary>
    /// The complete local embedding descriptor.
    /// </summary>
    public new ModelInfo ModelInfo
    {
        get => base.ModelInfo!;
        protected init => base.ModelInfo = value;
    }

    internal const int MinimumDimensions = 64;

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
    public LLamaEmbeddingGenerator(ModelInfo modelInfo)
        : this(modelInfo, null)
    {
    }

    /// <summary>
    /// Initializes an embedding generator with the specified execution settings.
    /// </summary>
    /// <param name="modelInfo">Embedding model info.</param>
    /// <param name="options">Embedding options</param>
    public LLamaEmbeddingGenerator(ModelInfo modelInfo, LLamaEmbeddingOptions? options)
        : base(LLamaModelCapabilities.WithEmbeddingDimensionReduction(modelInfo ?? throw new ArgumentNullException(nameof(modelInfo))), Provider.LLama)
    {
        ExecutionParameters execution = ValidateExecution(modelInfo, options);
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
                this.ModelInfo = LLamaModelCapabilities.VerifyEmbeddingProjector(this.ModelInfo, projector);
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
        ModelInfo modelInfo,
        Func<string, int> countTokens,
        uint contextSize,
        uint batchSize)
        : base(LLamaModelCapabilities.WithEmbeddingDimensionReduction(modelInfo ?? throw new ArgumentNullException(nameof(modelInfo))), Provider.LLama)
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
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The generated embeddings.</returns>
    /// <remarks>
    /// Requested dimensions must be between 64 and the model's default width.
    /// Reduced vectors use the L2-normalized prefix of the full native embedding.
    /// </remarks>
    public async Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(IEnumerable<string> values, EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default)
    {
        int? requestedDimensions = options?.Dimensions;
        int dimensions = requestedDimensions 
                         ?? this.ModelInfo.Embedding?.DefaultDimensions
                         ?? throw new ArgumentException("Local embeddings require a known vector width.");
        if (requestedDimensions is not null &&
            (dimensions < MinimumDimensions || dimensions > this.ModelInfo.Embedding?.DefaultDimensions))
        {
            throw new ArgumentException($"Invalid number of dimensions. Model {this.ModelInfo.Id} accepts requested dimensions from {MinimumDimensions} to {this.ModelInfo.Embedding?.DefaultDimensions}.", nameof(options));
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

                if (embedding[0] is not { } vector || vector.Length != this.ModelInfo.Embedding?.DefaultDimensions)
                {
                    throw new InvalidOperationException($"Model {this.ModelInfo.Id} returned an embedding with {embedding[0]?.Length ?? 0} dimensions; expected {this.ModelInfo.Embedding?.DefaultDimensions}.");
                }

                embeddings.Add(new Embedding<float>(dimensions < vector.Length ? ReduceDimensions(vector, dimensions) : vector));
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
    /// Reduces an embedding using Matryoshka prefix truncation followed by L2 normalization.
    /// </summary>
    /// <param name="vector">The full-width embedding vector, which is left unchanged.</param>
    /// <param name="dimensions">The number of leading components to retain.</param>
    /// <returns>A normalized copy of the requested prefix, or a zero vector when its norm is zero.</returns>
    /// <remarks>
    /// Retrieval quality at reduced widths depends on the model's training;
    /// Matryoshka-trained models are designed to support prefix truncation.
    /// </remarks>
    private static float[] ReduceDimensions(float[] vector, int dimensions)
    {
        float[] reduced = vector.AsSpan(0, dimensions).ToArray();
        double squaredNorm = 0;
        foreach (float component in reduced)
        {
            squaredNorm += (double)component * component;
        }

        if (squaredNorm > 0)
        {
            double norm = Math.Sqrt(squaredNorm);
            for (int i = 0; i < reduced.Length; i++)
            {
                reduced[i] = (float)(reduced[i] / norm);
            }
        }

        return reduced;
    }

    /// <summary>
    /// Validates execution settings without constructing native SDK objects.
    /// </summary>
    /// <param name="modelInfo">Model info.</param>
    /// <param name="options">Embedding options.</param>
    /// <returns>Validated execution parameters.</returns>
    internal static ExecutionParameters ValidateOptions(ModelInfo modelInfo, LLamaEmbeddingOptions? options)
    {
        LLamaExecutionValidation.ValidateOperation(modelInfo, ModelOperations.Embeddings);
        options ??= new LLamaEmbeddingOptions();

        if (modelInfo.Embedding?.DefaultDimensions is null)
        {
            throw new ArgumentException("Local embeddings require a known vector width.", nameof(modelInfo));
        }
        int contextLength = modelInfo.ContextLength
            ?? throw new ArgumentException("Local embeddings require a known context length.", nameof(modelInfo));
        int contextSize = options.ContextSize ?? contextLength;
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
    /// Validates file metadata as well as typed settings before native loading.
    /// </summary>
    internal static ExecutionParameters ValidateExecution(ModelInfo modelInfo, LLamaEmbeddingOptions? options)
    {
        ExecutionParameters execution = ValidateOptions(modelInfo, options);
        if (!File.Exists(execution.ModelPath))
        {
            throw new FileNotFoundException("Embedding GGUF model path does not exist.", execution.ModelPath);
        }

        LLamaExecutionValidation.ValidateMetadata(modelInfo, ModelOperations.Embeddings);
        return execution;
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
    private static string GetModelPath(ModelInfo modelInfo)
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

