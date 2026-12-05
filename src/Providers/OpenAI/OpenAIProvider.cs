using System.Text.Json;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients.OpenAI.Responses;
using Simulacrum.AI.Core;
using Simulacrum.AI.Core.Utilities;

namespace Simulacrum.AI.Providers.OpenAI;

/// <summary>
/// OpenAI/Azure OpenAI provider.
/// </summary>
internal class OpenAIProvider : AIProvider, IAIProvider
{
    private const string KeyEnvVar = "OPENAI_API_KEY";
    private static readonly Uri BaseUri = new("https://api.openai.com/v1/");
    private readonly string apiKey;
    private readonly RestClient restClient;

    /// <summary>
    /// Initializes a new instance of the OpenAIProvider class.
    /// </summary>
    public OpenAIProvider()
        : this(SystemUtil.GetEnvironmentVariableValue(KeyEnvVar) ?? throw new ArgumentException("Missing OpenAI API key."))
    {
    }

    /// <summary>
    /// Initializes a new instance of the OpenAIProvider class using explicit credentials.
    /// </summary>
    /// <param name="apiKey">The API key to authenticate.</param>
    public OpenAIProvider(string apiKey)
        : this(apiKey, null)
    {
    }

    /// <summary>
    /// Initializes a new instance of the OpenAIProvider class using explicit credentials.
    /// </summary>
    /// <param name="apiKey">The API key used to authenticate.</param>
    /// <param name="httpClient">The HTTP client used for requests, or null to use the default client.</param>
    /// <param name="cacheDirectory">The directory used to cache provider models, or null to use the default cache location.</param>
    internal OpenAIProvider(string apiKey, HttpClient? httpClient, string? cacheDirectory = null)
        : base(Provider.OpenAI, CreateModelCache(apiKey, cacheDirectory))
    {
        this.apiKey = apiKey;
        this.restClient = new RestClient(BaseUri, apiKey, httpClient);

        try
        {
            this.InitializeModels(this.RefreshModelsAsync);
        }
        catch
        {
            this.restClient.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Performs application-defined tasks associated with freeing, releasing, or resetting unmanaged resources.
    /// </summary>
    public void Dispose()
    {
        this.restClient.Dispose();
    }

    /// <summary>
    /// Refreshes list of models asynchronously.
    /// </summary>
    /// <param name="cancellationToken">The token to monitor for cancellation.</param>
    /// <returns>Task representing async operation.</returns>
    public Task RefreshModelsAsync(CancellationToken cancellationToken)
        => this.RefreshModelCatalogAsync(this.EnumerateModelsAsync, cancellationToken);

    /// <summary>
    /// Embedding generation is deferred; this stub does not resolve identifiers or make requests.
    /// </summary>
    public IEmbeddingGenerator<string, Embedding<float>> GetEmbeddingGenerator(string modelId)
        => throw new NotImplementedException("OpenAI embedding generation is not implemented.");

    /// <summary>
    /// Embedding generation is deferred; this stub does not construct an SDK generator.
    /// </summary>
    public IEmbeddingGenerator<string, Embedding<float>> GetEmbeddingGenerator(IEmbeddingModelInfo modelInfo)
        => throw new NotImplementedException("OpenAI embedding generation is not implemented.");

    /// <summary>
    /// Local execution options are unsupported by this cloud provider.
    /// </summary>
    public IEmbeddingGenerator<string, Embedding<float>> GetEmbeddingGenerator(
        IEmbeddingModelInfo modelInfo, LLamaEmbeddingOptions options)
        => throw new NotSupportedException("Local embedding execution options are not supported by OpenAI.");

    /// <summary>
    /// Gets chat client for the specified model.
    /// </summary>
    /// <param name="modelInfo">Model information.</param>
    /// <returns>Chat client instance.</returns>
    public IChatClient GetChatClient(IModelInfo modelInfo)
    {
        EnsureModelPublisher(modelInfo, ModelPublishers.OpenAI);
        return new OpenAIResponsesChatClient(this.apiKey, modelInfo);
    }

    /// <summary>
    /// Creates a chat client for the specified model with the specified context size, and GPU offload layer count.
    /// </summary>
    /// <param name="modelInfo">Model information used to configure the chat client.</param>
    /// <param name="contextSize">Maximum number of tokens for the chat context.</param>
    /// <returns>Ready to use instance of IChatClient.</returns>
    /// <remarks>
    /// This method is intended for local LLaMA models only, and will throw an exception if used with other providers.
    /// </remarks>
    public IChatClient GetChatClient(IModelInfo modelInfo, int contextSize)
    {
        throw new NotSupportedException("This method is intended for local LLaMA models only.");
    }

    /// <summary>
    /// Creates a model catalog cache backed by the OpenAI provider.
    /// </summary>
    internal static ModelCatalogCache CreateModelCache(string apiKey, string? cacheDirectory = null)
        => ModelCatalogCache.Cloud(Provider.OpenAI, BaseUri, apiKey, payload =>
        {
            string[] responses = payload.GetProperty("responses").Deserialize<string[]>(ModelCatalogCache.JsonOptions)
                                 ?? throw new JsonException("Missing cached OpenAI response.");

            if (responses.Length != 1)
            {
                throw new JsonException("Expected one OpenAI model response.");
            }

            OpenAIModelsResponse response = JsonSerializer.Deserialize<OpenAIModelsResponse>(responses[0], ModelCatalogCache.JsonOptions)
                                            ?? throw new JsonException("Missing OpenAI model response.");

            return ConvertModels(response, CancellationToken.None);
        }, cacheDirectory);

    /// <summary>
    /// Converts OpenAI models response into the registered model information supported by the provider.
    /// </summary>
    private static IReadOnlyList<IModelInfo> ConvertModels(OpenAIModelsResponse response, CancellationToken cancellationToken)
    {
        if (response.Data is null)
        {
            throw new JsonException("OpenAI model responses must contain a non-null data array of model objects.");
        }

        Dictionary<string, IModelInfo> registeredModels = ModelRegistry.OpenAI.AllModels
            .Concat(ModelRegistry.OpenAI.AllEmbeddingModels)
            .ToDictionary(model => model.Id, StringComparer.Ordinal);
        List<IModelInfo> supportedModels = [];
        foreach (OpenAIModel model in response.Data)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (model is null || string.IsNullOrWhiteSpace(model.Id))
            {
                throw new JsonException("OpenAI model responses must contain model objects with non-empty IDs.");
            }

            // Use the registry for capabilities absent from the API response.
            if (registeredModels.TryGetValue(model.Id, out IModelInfo? modelInfo))
            {
                supportedModels.Add(modelInfo);
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        return supportedModels.ToArray();
    }

    /// <summary>
    /// Retrieves model metadata and builds the supported catalog and its raw response cache payload.
    /// </summary>
    private async Task<ModelCatalog> EnumerateModelsAsync(CancellationToken cancellationToken)
    {
        JsonResponse<OpenAIModelsResponse> response = await this.restClient.SendWithJsonAsync<OpenAIModelsResponse>(
            HttpMethod.Get, "models", cancellationToken: cancellationToken).ConfigureAwait(false);
        IReadOnlyList<IModelInfo> models = ConvertModels(response.Value, cancellationToken);
        return new ModelCatalog(models, JsonSerializer.SerializeToElement(new { responses = new[] { response.Json } }, ModelCatalogCache.JsonOptions));
    }
}
