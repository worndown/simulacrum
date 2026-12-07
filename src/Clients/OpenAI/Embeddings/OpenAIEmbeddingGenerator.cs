using System.ClientModel;
using System.ClientModel.Primitives;
using Microsoft.Extensions.AI;
using OpenAI;
using OpenAI.Embeddings;
using Simulacrum.AI.Core;
using EmbeddingGenerationOptions = Microsoft.Extensions.AI.EmbeddingGenerationOptions;
using OpenAIEmbeddingGenerationOptions = global::OpenAI.Embeddings.EmbeddingGenerationOptions;

namespace Simulacrum.AI.Clients.OpenAI.Embeddings;

public class OpenAIEmbeddingGenerator : EmbeddingGeneratorBase, IEmbeddingGenerator<string, Embedding<float>>
{
    private readonly EmbeddingClient client;

    public OpenAIEmbeddingGenerator(string apiKey, IEmbeddingModelInfo modelInfo)
        : base(modelInfo, Provider.OpenAI)
    {
        this.client = CreateEmbeddingClient(apiKey, modelInfo, null);
    }

    public OpenAIEmbeddingGenerator(Uri baseUri, string apiKey, IEmbeddingModelInfo modelInfo, Provider? provider)
        : base(modelInfo, provider)
    {
        this.client = CreateEmbeddingClient(apiKey, modelInfo, NormalizeEndpoint(baseUri));
    }

    /// <summary>Generates embeddings for each of the supplied <paramref name="values" />.</summary>
    /// <param name="values">The sequence of values for which to generate embeddings.</param>
    /// <param name="options">The embedding generation options with which to configure the request.</param>
    /// <param name="cancellationToken">The <see cref="T:System.Threading.CancellationToken" /> to monitor for cancellation requests.</param>
    /// <returns>The generated embeddings.</returns>
    public async Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(
        IEnumerable<string> values,
        EmbeddingGenerationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(values);

        ClientResult<OpenAIEmbeddingCollection> result =
            await this.client.GenerateEmbeddingsAsync(values, this.ConvertOptions(options), cancellationToken).ConfigureAwait(false);

        IEnumerable<Embedding<float>> embeddings = result.Value.Select(x => new Embedding<float>(x.ToFloats()));
        UsageDetails? usage = result.Value.Usage is not null ?
            new UsageDetails
            {
                InputTokenCount = result.Value.Usage.InputTokenCount,
                TotalTokenCount = result.Value.Usage.TotalTokenCount
            } :
            null;

        return new GeneratedEmbeddings<Embedding<float>>(embeddings)
        {
            Usage = usage
        };

    }

    /// <summary>
    /// Performs application-defined tasks associated with freeing, releasing, or resetting unmanaged resources.
    /// </summary>
    public void Dispose()
    {
    }

    /// <summary>
    /// Converts embedding generation options from Microsoft.Extensions.AI to OpenAI.
    /// </summary>
    /// <param name="options">Options to convert.</param>
    /// <returns>OpenAI embedding generation options.</returns>
    private OpenAIEmbeddingGenerationOptions? ConvertOptions(EmbeddingGenerationOptions? options)
    {
        // Settings explicit dimension value is only supported for models supporting dimension reduction.
        if (!this.ModelInfo.SupportsDimensionReduction || options?.Dimensions is null)
        {
            return null;
        }

        if (options.Dimensions > this.ModelInfo.DefaultDimensions)
        {
            throw new ArgumentException($"Invalid number of dimensions {options.Dimensions}. Model {this.ModelInfo.Id} supports {this.ModelInfo.DefaultDimensions} dimensions.");
        }

        if (options.Dimensions <= 0)
        {
            throw new ArgumentException($"Invalid dimension value {options.Dimensions}.");
        }

        return new OpenAIEmbeddingGenerationOptions { Dimensions = options.Dimensions };
    }

    /// <summary>
    /// Creates embedding client.
    /// </summary>
    /// <param name="apiKey">API key.</param>
    /// <param name="modelInfo">Model info.</param>
    /// <param name="endpoint">Endpoint Uri or null.</param>
    /// <returns>OpenAI embedding client.</returns>
    private static EmbeddingClient CreateEmbeddingClient(string apiKey, IEmbeddingModelInfo modelInfo, Uri? endpoint)
    {
        OpenAIClientOptions options = endpoint is null
            ? new OpenAIClientOptions { NetworkTimeout = RequestTimeout, RetryPolicy = new ClientRetryPolicy() }
            : new OpenAIClientOptions { Endpoint = endpoint, NetworkTimeout = RequestTimeout, RetryPolicy = new ClientRetryPolicy() };

        return new EmbeddingClient(modelInfo.Id, new ApiKeyCredential(apiKey), options);
    }
}
