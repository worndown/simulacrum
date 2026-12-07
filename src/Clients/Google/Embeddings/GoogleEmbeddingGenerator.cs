using Google.GenAI;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Core;

namespace Simulacrum.AI.Clients.Google.Embeddings;

/// <summary>
/// Gemini embedding generator.
/// </summary>
public class GoogleEmbeddingGenerator : EmbeddingGeneratorBase, IEmbeddingGenerator<string, Embedding<float>>
{
    private readonly Client client;
    private readonly IEmbeddingGenerator<string, Embedding<float>> generator;

    /// <summary>
    /// Initializes the Google adapter with an SDK client owned by the adapter and model information.
    /// </summary>
    internal GoogleEmbeddingGenerator(Client client, IEmbeddingModelInfo modelInfo)
        : base(modelInfo, Provider.Google)
    {
        this.client = client ?? throw new ArgumentNullException(nameof(client));
        this.generator = this.client.AsIEmbeddingGenerator(this.ModelInfo.Id);
    }

    /// <summary>
    /// Initializes a new instance of the EmbeddingClientBase class.
    /// </summary>
    /// <param name="apiKey">Gemini API key.</param>
    /// <param name="modelInfo">Embedding model info.</param>
    public GoogleEmbeddingGenerator(string apiKey, IEmbeddingModelInfo modelInfo)
        : base(modelInfo, Provider.Google)
    {
        if (string.IsNullOrEmpty(apiKey))
        {
            throw new ArgumentException("Missing Gemini API key.", nameof(apiKey));
        }

        this.client = new Client(vertexAI: false, apiKey: apiKey);
        this.generator = this.client.AsIEmbeddingGenerator(this.ModelInfo.Id);
    }

    /// <summary>
    /// Performs application-defined tasks associated with freeing, releasing, or resetting unmanaged resources.
    /// </summary>
    public void Dispose()
    {
        this.client.Dispose();
    }

    /// <summary>Generates embeddings for each of the supplied <paramref name="values" />.</summary>
    /// <param name="values">The sequence of values for which to generate embeddings.</param>
    /// <param name="options">The embedding generation options with which to configure the request.</param>
    /// <param name="cancellationToken">The <see cref="T:System.Threading.CancellationToken" /> to monitor for cancellation requests. The default is <see cref="P:System.Threading.CancellationToken.None" />.</param>
    /// <returns>The generated embeddings.</returns>
    public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(IEnumerable<string> values, EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = new CancellationToken())
    {
        return this.generator.GenerateAsync(values, options, cancellationToken);
    }
}
