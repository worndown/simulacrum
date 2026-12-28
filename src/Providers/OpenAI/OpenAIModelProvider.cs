using System.Text.Json;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Core.Utilities;

namespace Simulacrum.AI.Providers.OpenAI;

/// <summary>
/// OpenAI/Azure OpenAI provider.
/// </summary>
internal class OpenAIModelProvider : CloudModelProvider, IModelProvider
{
    private const string KeyEnvVar = "OPENAI_API_KEY";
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
        : this(new CloudProviderOptions { ApiKey = apiKey }, httpClient)
    {
    }

    /// <summary>
    /// Initializes a provider with cloud connection and catalog configuration.
    /// </summary>
    internal OpenAIModelProvider(CloudProviderOptions options, HttpClient? httpClient = null)
        : base(Provider.OpenAI, options, httpClient)
    {
        this.restClient = new RestClient(this.Endpoint, this.ApiKey, httpClient);
    }

    /// <summary>
    /// Performs application-defined tasks associated with freeing, releasing, or resetting unmanaged resources.
    /// </summary>
    public void Dispose()
    {
        this.restClient.Dispose();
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
    public IChatClient GetChatClient(ModelInfo modelInfo, int contextSize)
    {
        throw new NotSupportedException("This method is intended for local LLaMA models only.");
    }

    /// <summary>
    /// Converts every model using only metadata supplied by OpenAI.
    /// </summary>
    private static IReadOnlyList<ModelInfo> ConvertModels(OpenAIModelsResponse response, CancellationToken cancellationToken)
    {
        if (response.Data is null)
        {
            throw new JsonException("OpenAI model responses must contain a non-null data array of model objects.");
        }

        List<ModelInfo> models = [];
        foreach (OpenAIModel model in response.Data)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (model is null || string.IsNullOrWhiteSpace(model.Id))
            {
                throw new JsonException("OpenAI model responses must contain model objects with non-empty IDs.");
            }

            Dictionary<string, object> properties = [];
            if (model.Object is { } type)
            {
                properties["object"] = type;
            }

            if (model.Created is { } created)
            {
                properties["created"] = created;
            }
            
            if (model.OwnedBy is { } owner)
            {
                properties["owned_by"] = owner;
            }
            
            if (model.ShutdownDate is { } shutdown)
            {
                properties["shutdown_date"] = shutdown;
            }
            
            models.Add(new ModelInfo(model.Id)
            {
                Publisher = string.IsNullOrWhiteSpace(model.OwnedBy) ? null : model.OwnedBy,
                Properties = properties.Count == 0 ? null : properties
            });
        }

        cancellationToken.ThrowIfCancellationRequested();
        return models;
    }

    /// <summary>
    /// Retrieves and converts model metadata.
    /// </summary>
    protected override async Task<IReadOnlyList<ModelInfo>> EnumerateModelsAsync(CancellationToken cancellationToken)
    {
        OpenAIModelsResponse response = await this.restClient.SendAsync<OpenAIModelsResponse>(
            HttpMethod.Get, "models", cancellationToken: cancellationToken).ConfigureAwait(false);
        return ConvertModels(response, cancellationToken);
    }
}
