using System.Text.Json;
using Google.GenAI.Types;
using Simulacrum.AI.Core.Utilities;

namespace Simulacrum.AI.Providers.Google;

/// <summary>
/// Google model provider.
/// </summary>
internal class GoogleModelProvider : CloudModelProvider, IModelProvider
{
    private const string KeyEnvVar = "GEMINI_API_KEY";
    private readonly HttpClient discoveryClient;

    /// <summary>
    /// Initializes a new instance of the GoogleModelProvider class.
    /// </summary>
    public GoogleModelProvider()
        : this(SystemUtil.GetEnvironmentVariableValue(KeyEnvVar) ?? throw new ArgumentException("Missing Gemini API key."))
    {
    }

    /// <summary>
    /// Initializes a new instance of the GoogleModelProvider class.
    /// </summary>
    /// <param name="apiKey">Gemini API key.</param>
    public GoogleModelProvider(string apiKey)
        : this(apiKey, null)
    {
    }

    /// <summary>
    /// Initializes a provider with an optional HTTP transport.
    /// </summary>
    internal GoogleModelProvider(string apiKey, HttpClient? httpClient)
        : this(new CloudProviderOptions { ApiKey = apiKey }, httpClient)
    {
    }

    /// <summary>
    /// Initializes a provider with cloud connection and catalog configuration.
    /// </summary>
    internal GoogleModelProvider(CloudProviderOptions options, HttpClient? httpClient = null)
        : base(Provider.Google, options, httpClient)
    {
        this.discoveryClient = this.CreateHttpClient();
    }

    /// <summary>
    /// Performs application-defined tasks associated with freeing, releasing, or resetting unmanaged resources.
    /// </summary>
    public void Dispose()
    {
        this.discoveryClient.Dispose();
    }

    /// <summary>
    /// Converts SDK metadata without inferring capabilities from the model ID.
    /// </summary>
    internal static ModelInfo ConvertModelInfo(Model source)
    {
        ArgumentNullException.ThrowIfNull(source);
        string id = source.Name ?? throw new JsonException("Google models must contain a non-empty name.");
        if (id.StartsWith("models/", StringComparison.Ordinal))
        {
            id = id[7..];
        }

        if (string.IsNullOrWhiteSpace(id) || source.InputTokenLimit is <= 0 || source.OutputTokenLimit is <= 0)
        {
            throw new JsonException("Google models must contain non-empty IDs and positive token limits when supplied.");
        }

        bool? chat = source.SupportedActions?.Contains("generateContent", StringComparer.Ordinal);
        bool? embeddings = source.SupportedActions?.Contains("embedContent", StringComparer.Ordinal);
        
        return new ModelInfo(id)
        {
            Publisher = ModelPublishers.Google,
            Name = string.IsNullOrWhiteSpace(source.DisplayName) ? id : source.DisplayName,
            ContextLength = source.InputTokenLimit,
            MaxOutputTokens = source.OutputTokenLimit,
            Capabilities = new ModelCapabilities { Chat = chat, Embeddings = embeddings },
            Reasoning = source.Thinking == false ? ReasoningCapabilities.None : new() { IsSupported = source.Thinking },
            SupportedChatProtocols = chat == true ? [ChatProtocol.GenerateContent] : null
        };
    }

    /// <summary>
    /// Validates and converts every model page in API response order.
    /// </summary>
    protected override async Task<IReadOnlyList<ModelInfo>> EnumerateModelsAsync(CancellationToken cancellationToken)
    {
        List<ModelInfo> models = [];
        HashSet<string> visitedTokens = new(StringComparer.Ordinal);
        string? nextToken = null;
        do
        {
            cancellationToken.ThrowIfCancellationRequested();
            string endpoint = "v1/models?pageSize=50";
            if (nextToken is not null)
            {
                endpoint += "&pageToken=" + Uri.EscapeDataString(nextToken);
            }

            using HttpRequestMessage request = new(HttpMethod.Get, new Uri(this.Endpoint, endpoint));
            request.Headers.Add("x-goog-api-key", this.ApiKey);
            using HttpResponseMessage response = await this.discoveryClient.SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            await using Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using JsonDocument page = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
            if (page.RootElement.ValueKind != JsonValueKind.Object ||
                !page.RootElement.TryGetProperty("models", out JsonElement entries) ||
                entries.ValueKind != JsonValueKind.Array)
            {
                throw new JsonException("Google model pages must contain a models array.");
            }

            nextToken = null;
            if (page.RootElement.TryGetProperty("nextPageToken", out JsonElement token) && token.ValueKind != JsonValueKind.Null)
            {
                if (token.ValueKind != JsonValueKind.String)
                {
                    throw new JsonException("Google model page tokens must be strings.");
                }

                nextToken = token.GetString();
            }

            foreach (JsonElement entry in entries.EnumerateArray())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (entry.ValueKind != JsonValueKind.Object)
                {
                    throw new JsonException("Google model entries must be objects.");
                }

                Model source = entry.Deserialize<Model>(JsonSerializerOptions.Web)
                    ?? throw new JsonException("Google model entries must not be null.");
                
                if (entry.TryGetProperty("supportedGenerationMethods", out JsonElement actions))
                {
                    source = source with { SupportedActions = actions.Deserialize<List<string>>() };
                }

                models.Add(ConvertModelInfo(source));
            }

            if (string.IsNullOrEmpty(nextToken))
            {
                break;
            }

            if (string.IsNullOrWhiteSpace(nextToken) || !visitedTokens.Add(nextToken))
            {
                throw new JsonException("Google returned an invalid or repeated model page token.");
            }
        } while (true);

        return models;
    }
}
