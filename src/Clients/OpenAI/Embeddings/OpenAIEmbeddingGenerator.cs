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

    /// <summary>
    /// Initializes the embedding adapter with an OpenAI embedding client and model information.
    /// </summary>
    internal OpenAIEmbeddingGenerator(EmbeddingClient client, ModelInfo modelInfo)
        : this(client, modelInfo.Id, modelInfo)
    {
    }

    /// <summary>
    /// Initializes the adapter with an exact request ID and optional diagnostics.
    /// </summary>
    internal OpenAIEmbeddingGenerator(EmbeddingClient client, string modelId, ModelInfo? modelInfo = null,
        Provider? provider = Provider.OpenAI, Uri? endpoint = null)
        : base(modelId, provider, endpoint ?? new Uri("https://api.openai.com/v1/"), modelInfo)
    {
        this.client = client ?? throw new ArgumentNullException(nameof(client));
    }

    public OpenAIEmbeddingGenerator(string apiKey, ModelInfo modelInfo)
        : base(modelInfo.Id, Provider.OpenAI, new Uri("https://api.openai.com/v1/"), modelInfo)
    {
        this.client = CreateEmbeddingClient(apiKey, this.ModelId, null);
    }

    public OpenAIEmbeddingGenerator(Uri baseUri, string apiKey, ModelInfo modelInfo, Provider? provider)
        : base(modelInfo.Id, provider, NormalizeEndpoint(baseUri), modelInfo)
    {
        this.client = CreateEmbeddingClient(apiKey, this.ModelId, NormalizeEndpoint(baseUri));
    }

    /// <summary>
    /// Creates an embedding generator without requiring dimension metadata.
    /// </summary>
    public OpenAIEmbeddingGenerator(string apiKey, string modelId)
        : base(modelId, Provider.OpenAI, new Uri("https://api.openai.com/v1/"))
    {
        this.client = CreateEmbeddingClient(apiKey, modelId, null);
    }

    /// <summary>
    /// Creates an embedding generator for the selected host and exact ID.
    /// </summary>
    public OpenAIEmbeddingGenerator(Uri baseUri, string apiKey, string modelId, Provider? provider = null)
        : base(modelId, provider, NormalizeEndpoint(baseUri))
    {
        this.client = CreateEmbeddingClient(apiKey, modelId, NormalizeEndpoint(baseUri));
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
        if (options?.Dimensions is not { } dimensions)
        {
            return null;
        }

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(dimensions, nameof(options.Dimensions));
        return new OpenAIEmbeddingGenerationOptions { Dimensions = dimensions };
    }

    /// <summary>
    /// Creates embedding client.
    /// </summary>
    /// <param name="apiKey">API key.</param>
    /// <param name="modelId">Exact request ID.</param>
    /// <param name="endpoint">Endpoint Uri or null.</param>
    /// <returns>OpenAI embedding client.</returns>
    private static EmbeddingClient CreateEmbeddingClient(string apiKey, string modelId, Uri? endpoint)
    {
        OpenAIClientOptions options = endpoint is null
            ? new OpenAIClientOptions { NetworkTimeout = RequestTimeout, RetryPolicy = new ClientRetryPolicy() }
            : new OpenAIClientOptions { Endpoint = endpoint, NetworkTimeout = RequestTimeout, RetryPolicy = new ClientRetryPolicy() };

        return new EmbeddingClient(modelId, new ApiKeyCredential(apiKey), options);
    }
}
