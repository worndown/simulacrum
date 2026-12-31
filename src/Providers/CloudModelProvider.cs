using System.ClientModel;
using System.ClientModel.Primitives;
using Anthropic;
using Google.GenAI;
using Google.GenAI.Types;
using Microsoft.Extensions.AI;
using OpenAI;
using Simulacrum.AI.Clients.Anthropic.Messages;
using Simulacrum.AI.Clients.Google.Embeddings;
using Simulacrum.AI.Clients.Google.Interactions;
using Simulacrum.AI.Clients.OpenAI.Completions;
using Simulacrum.AI.Clients.OpenAI.Embeddings;
using Simulacrum.AI.Clients.OpenAI.Responses;
using Simulacrum.AI.Core;
using Simulacrum.AI.Core.Utilities;

namespace Simulacrum.AI.Providers;

/// <summary>
/// Creates cloud adapters from connection settings and exact IDs, with optional descriptor diagnostics.
/// </summary>
internal abstract class CloudModelProvider : ModelProvider
{
    private readonly ChatProtocol chatProtocol;
    private readonly HttpClient? httpClient;
    private readonly bool hasExplicitEndpoint;
    private readonly string? apiKey;
    private readonly Uri? endpoint;

    /// <summary>
    /// Initializes a cloud model provider.
    /// </summary>
    protected CloudModelProvider(Provider type, CloudProviderOptions options, HttpClient? httpClient = null)
        : base(type, options.Models)
    {
        this.chatProtocol = options.ChatProtocol ?? type switch
        {
            Provider.OpenAI or Provider.Azure => ChatProtocol.Responses,
            Provider.Anthropic or Provider.OpenRouter => ChatProtocol.Messages,
            Provider.Google => ChatProtocol.GenerateContent,
            Provider.DeepSeek => ChatProtocol.ChatCompletions,
            _ => throw new ArgumentException($"Unknown cloud provider: {type}.")
        };

        bool supported = type switch
        {
            Provider.OpenAI => this.chatProtocol is ChatProtocol.Responses or ChatProtocol.ChatCompletions,
            Provider.Azure or Provider.OpenRouter => this.chatProtocol is ChatProtocol.Responses or ChatProtocol.ChatCompletions or ChatProtocol.Messages,
            Provider.Anthropic => this.chatProtocol == ChatProtocol.Messages,
            Provider.Google => this.chatProtocol == ChatProtocol.GenerateContent,
            Provider.DeepSeek => this.chatProtocol == ChatProtocol.ChatCompletions,
            _ => false
        };
        
        if (!supported)
        {
            throw new NotSupportedException($"{type} does not support the {this.chatProtocol} chat protocol.");
        }

        string keyVariable = type switch
        {
            Provider.OpenAI => "OPENAI_API_KEY",
            Provider.Azure => "AZURE_OPENAI_API_KEY",
            Provider.Anthropic => "ANTHROPIC_API_KEY",
            Provider.Google => "GEMINI_API_KEY",
            Provider.DeepSeek => "DEEPSEEK_API_KEY",
            Provider.OpenRouter => "OPENROUTER_API_KEY",
            _ => throw new ArgumentException($"Unknown cloud provider: {type}.")
        };
        
        bool discoveryOnlyAllowed = type == Provider.Azure && options.FoundryProjectEndpoint is not null;
        this.apiKey = options.ApiKey ?? SystemUtil.GetEnvironmentVariableValue(keyVariable);

        if (!discoveryOnlyAllowed && string.IsNullOrWhiteSpace(this.apiKey))
        {
            throw new ArgumentException($"Missing {type} API key.");
        }
        
        Uri? endpoint = options.Endpoint ?? type switch
        {
            Provider.OpenAI => new Uri("https://api.openai.com/v1/"),
            Provider.Azure => SystemUtil.GetEnvironmentVariableValue("AZURE_OPENAI_ENDPOINT") is { } value ? new Uri(value) : null,
            Provider.Anthropic => new Uri("https://api.anthropic.com/"),
            Provider.Google => new Uri("https://generativelanguage.googleapis.com/"),
            Provider.DeepSeek => new Uri("https://api.deepseek.com/"),
            Provider.OpenRouter => new Uri("https://openrouter.ai/api/v1/"),
            _ => throw new ArgumentException($"Unknown cloud provider: {type}.")
        };

        if (!discoveryOnlyAllowed && endpoint is null)
        {
            throw new ArgumentException("Missing Azure endpoint.");
        }

        this.endpoint = endpoint is null ? null : new UriBuilder(endpoint) { Path = endpoint.AbsolutePath.TrimEnd('/') + "/" }.Uri;
        this.httpClient = httpClient;
        this.hasExplicitEndpoint = options.Endpoint is not null;
    }

    /// <summary>
    /// Gets the API key used to authenticate with the cloud service.
    /// </summary>
    protected string ApiKey => !string.IsNullOrWhiteSpace(this.apiKey) ? this.apiKey : throw MissingInferenceConfiguration();

    /// <summary>
    /// Gets the endpoint URI.
    /// </summary>
    protected Uri Endpoint => this.endpoint ?? throw MissingInferenceConfiguration();

    /// <summary>
    /// Creates a chat adapter without consulting discovery, publisher, or advertised protocols.
    /// </summary>
    public IChatClient GetChatClient(ModelInfo modelInfo)
    {
        ArgumentNullException.ThrowIfNull(modelInfo);
        return this.CreateChatClient(modelInfo.Id, modelInfo);
    }

    /// <summary>
    /// Creates a chat adapter for an exact request ID.
    /// </summary>
    public IChatClient GetChatClient(string modelId) => this.CreateChatClient(modelId, null);

    /// <summary>
    /// Creates an embedding adapter with optional descriptor diagnostics.
    /// </summary>
    public IEmbeddingGenerator<string, Embedding<float>> GetEmbeddingGenerator(ModelInfo modelInfo)
    {
        this.EnsureEmbeddingsSupported();
        ArgumentNullException.ThrowIfNull(modelInfo);
        return this.CreateEmbeddingGenerator(modelInfo.Id, modelInfo);
    }

    /// <summary>
    /// Creates an embedding adapter for an exact request ID.
    /// </summary>
    public IEmbeddingGenerator<string, Embedding<float>> GetEmbeddingGenerator(string modelId)
    {
        this.EnsureEmbeddingsSupported();
        return this.CreateEmbeddingGenerator(modelId, null);
    }

    /// <summary>
    /// Creates a Google SDK client owned by the requesting adapter or discovery operation.
    /// </summary>
    protected virtual Client CreateGoogleClient() => new(vertexAI: false, apiKey: this.ApiKey,
        httpOptions: this.hasExplicitEndpoint ? new HttpOptions { BaseUrl = this.Endpoint.AbsoluteUri.TrimEnd('/') } : null,
        clientOptions: this.httpClient is null ? null : new ClientOptions { HttpClientFactory = this.CreateHttpClient });

    /// <summary>
    /// Creates an owned HTTP client without transferring ownership of a supplied transport.
    /// </summary>
    protected HttpClient CreateHttpClient() => this.httpClient is null
        ? new HttpClient()
        : new HttpClient(new ForwardingHttpHandler(this.httpClient));

    /// <summary>
    /// Gets the chat endpoint with provider-specific and protocol-specific path adjustments.
    /// </summary>
    private Uri GetChatEndpoint()
    {
        if (this.Type == Provider.Azure)
        {
            // The Messages SDK appends v1/messages; OpenAI SDKs append their operation names.
            return new Uri(this.Endpoint, this.chatProtocol == ChatProtocol.Messages ? "anthropic/" : "openai/v1/");
        }
        
        if (this.Type == Provider.OpenRouter &&
            this.chatProtocol == ChatProtocol.Messages &&
            this.Endpoint.AbsolutePath.EndsWith("/v1/", StringComparison.Ordinal))
        {
            return new Uri(this.Endpoint, "../");
        }

        return this.Endpoint;
    }

    /// <summary>
    /// Creates a chat client for the specified model and chat protocol.
    /// </summary>
    private IChatClient CreateChatClient(string modelId, ModelInfo? modelInfo)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modelId);
        this.EnsureInferenceConfigured();
        Uri endpoint = this.GetChatEndpoint();

        return this.chatProtocol switch
        {
            ChatProtocol.Responses => new OpenAIResponsesChatClient(
                this.CreateOpenAIClient(endpoint).GetResponsesClient(),
                modelId,
                modelInfo,
                this.Type,
                endpoint),
            ChatProtocol.ChatCompletions => new OpenAICompletionsChatClient(
                this.CreateOpenAIClient(endpoint).GetChatClient(modelId),
                modelId,
                modelInfo,
                this.Type,
                endpoint),
            ChatProtocol.Messages => new AnthropicMessagesChatClient(
                new AnthropicClient
                {
                    ApiKey = this.ApiKey,
                    BaseUrl = endpoint.AbsoluteUri,
                    HttpClient = this.CreateHttpClient(),
                    MaxRetries = 3
                },
                modelId,
                modelInfo,
                this.Type,
                endpoint),
            ChatProtocol.GenerateContent => new GoogleInteractionsChatClient(
                this.CreateGoogleClient(),
                modelId,
                modelInfo,
                endpoint),
            _ => throw new NotSupportedException($"{this.Type} does not support the {this.chatProtocol} chat protocol.")
        };
    }

    /// <summary>
    /// Creates an embedding generator for the specified model.
    /// </summary>
    private IEmbeddingGenerator<string, Embedding<float>> CreateEmbeddingGenerator(string modelId, ModelInfo? modelInfo)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modelId);
        this.EnsureInferenceConfigured();
        if (this.Type == Provider.Google)
        {
            return new GoogleEmbeddingGenerator(this.CreateGoogleClient(), modelId, modelInfo, this.Endpoint);
        }

        Uri endpoint = this.Type == Provider.Azure ? new Uri(this.Endpoint, "openai/v1/") : this.Endpoint;
        return new OpenAIEmbeddingGenerator(
            this.CreateOpenAIClient(endpoint, embeddings: true).GetEmbeddingClient(modelId),
            modelId, modelInfo, this.Type, endpoint);
    }

    /// <summary>
    /// Creates an OpenAI client configured for the specified endpoint.
    /// </summary>
    private OpenAIClient CreateOpenAIClient(Uri endpoint, bool embeddings = false) =>
        new(new ApiKeyCredential(this.ApiKey),
            new OpenAIClientOptions
            {
                Endpoint = endpoint,
                NetworkTimeout = TimeSpan.FromMinutes(embeddings ? 1 : 10),
                RetryPolicy = new ClientRetryPolicy(),
                Transport = this.httpClient is null ? null : new HttpClientPipelineTransport(this.httpClient)
            });

    /// <summary>
    /// Ensures embedding generation is supported by the current provider.
    /// </summary>
    private void EnsureEmbeddingsSupported()
    {
        if (this.Type is not (Provider.OpenAI or Provider.Azure or Provider.Google))
        {
            throw new NotSupportedException($"Embedding generation is not supported by {this.Type}.");
        }
    }

    private void EnsureInferenceConfigured()
    {
        if (string.IsNullOrWhiteSpace(this.apiKey) || this.endpoint is null)
        {
            throw MissingInferenceConfiguration();
        }
    }

    private static InvalidOperationException MissingInferenceConfiguration() => new(
        "Azure inference requires an API key and resource endpoint. Supply CloudProviderOptions.ApiKey and Endpoint " +
        "or AZURE_OPENAI_API_KEY and AZURE_OPENAI_ENDPOINT. FoundryProjectEndpoint enables discovery only.");

    /// <summary>
    /// Forwards HTTP requests to the supplied HTTP client while preserving the original request content.
    /// </summary>
    private sealed class ForwardingHttpHandler(HttpClient client) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            // HttpClient marks requests as sent, so forwarding requires a separate request object.
            using HttpRequestMessage forwarded = new(request.Method, request.RequestUri)
            {
                Content = request.Content, Version = request.Version, VersionPolicy = request.VersionPolicy
            };
            
            foreach (KeyValuePair<string, IEnumerable<string>> header in request.Headers)
            {
                forwarded.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }

            foreach (KeyValuePair<string, object?> option in request.Options)
            {
                forwarded.Options.Set(new HttpRequestOptionsKey<object?>(option.Key), option.Value);
            }

            try
            {
                return await client.SendAsync(forwarded, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                // The original request retains ownership of its content.
                forwarded.Content = null;
            }
        }
    }
}
