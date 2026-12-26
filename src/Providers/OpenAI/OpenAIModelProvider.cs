using System.Text.Json;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients.OpenAI.Embeddings;
using Simulacrum.AI.Clients.OpenAI.Responses;
using Simulacrum.AI.Core;
using Simulacrum.AI.Core.Utilities;

namespace Simulacrum.AI.Providers.OpenAI;

/// <summary>
/// OpenAI/Azure OpenAI provider.
/// </summary>
internal class OpenAIModelProvider : ModelProvider, IModelProvider
{
    private const string KeyEnvVar = "OPENAI_API_KEY";
    private static readonly Uri BaseUri = new("https://api.openai.com/v1/");
    private readonly string apiKey;
    private readonly RestClient restClient;

    /// <summary>
    /// Initializes a new instance of the OpenAIModelProvider class.
    /// </summary>
    public OpenAIModelProvider()
        : this(SystemUtil.GetEnvironmentVariableValue(KeyEnvVar) ?? throw new ArgumentException("Missing OpenAI API key."))
    {
    }

    /// <summary>
    /// Initializes a new instance of the OpenAIModelProvider class using explicit credentials.
    /// </summary>
    /// <param name="apiKey">The API key to authenticate.</param>
    public OpenAIModelProvider(string apiKey)
        : this(apiKey, null)
    {
    }

    /// <summary>
    /// Initializes a new instance of the OpenAIModelProvider class using explicit credentials.
    /// </summary>
    /// <param name="apiKey">The API key used to authenticate.</param>
    /// <param name="httpClient">The HTTP client used for requests, or null to use the default client.</param>
    internal OpenAIModelProvider(string apiKey, HttpClient? httpClient)
        : base(Provider.OpenAI)
    {
        this.apiKey = apiKey;
        this.restClient = new RestClient(BaseUri, apiKey, httpClient);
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
    /// Creates an embedding generator for the specified model.
    /// </summary>
    /// <param name="modelInfo">Embedding model information.</param>
    /// <returns>An embedding generator that produces one vector per input string.</returns>
    public IEmbeddingGenerator<string, Embedding<float>> GetEmbeddingGenerator(IEmbeddingModelInfo modelInfo)
    {
        ArgumentNullException.ThrowIfNull(modelInfo);

        return new OpenAIEmbeddingGenerator(this.apiKey, modelInfo);
    }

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
        return supportedModels;
    }

    /// <summary>
    /// Retrieves and converts model metadata.
    /// </summary>
    private async Task<IReadOnlyList<IModelInfo>> EnumerateModelsAsync(CancellationToken cancellationToken)
    {
        OpenAIModelsResponse response = await this.restClient.SendAsync<OpenAIModelsResponse>(
            HttpMethod.Get, "models", cancellationToken: cancellationToken).ConfigureAwait(false);
        return ConvertModels(response, cancellationToken);
    }
}
