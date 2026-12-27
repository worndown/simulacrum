using System.Diagnostics;
using Google.GenAI;
using Google.GenAI.Types;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients.Google.Embeddings;
using Simulacrum.AI.Clients.Google.Interactions;
using Simulacrum.AI.Core;
using Simulacrum.AI.Core.Utilities;

namespace Simulacrum.AI.Providers.Google;

/// <summary>
/// Google model provider.
/// </summary>
internal class GoogleModelProvider : ModelProvider, IModelProvider
{
    private const string KeyEnvVar = "GEMINI_API_KEY";
    private readonly string apiKey;
    private readonly Func<Client> clientFactory;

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
    /// Initializes a provider with an optional factory for per-refresh SDK clients.
    /// </summary>
    /// <remarks>
    /// Each client returned by the factory is disposed after enumeration.
    /// </remarks>
    internal GoogleModelProvider(string apiKey, Func<Client>? clientFactory)
        : base(Provider.Google)
    {
        this.apiKey = apiKey;
        this.clientFactory = clientFactory ?? (() => new Client(vertexAI: false, apiKey: this.apiKey));
    }

    /// <summary>
    /// Performs application-defined tasks associated with freeing, releasing, or resetting unmanaged resources.
    /// </summary>
    public void Dispose()
    {
    }

    /// <summary>
    /// Gets chat client for the specified model.
    /// </summary>
    /// <param name="modelInfo">Model information.</param>
    /// <returns>Chat client instance.</returns>
    public IChatClient GetChatClient(ModelInfo modelInfo)
    {
        EnsureModelPublisher(modelInfo, ModelPublishers.Google);
        return new GoogleInteractionsChatClient(this.apiKey, modelInfo);
    }

    /// <summary>
    /// Creates an embedding generator for the specified model.
    /// </summary>
    /// <param name="modelInfo">Embedding model information.</param>
    /// <returns>An embedding generator that produces one vector per input string.</returns>
    public IEmbeddingGenerator<string, Embedding<float>> GetEmbeddingGenerator(ModelInfo modelInfo)
    {
        EnsureModelPublisher(modelInfo, ModelPublishers.Google);
        return new GoogleEmbeddingGenerator(this.apiKey, modelInfo);
    }

    /// <summary>
    /// Converts supported SDK metadata, filling missing capabilities from an exact registry match.
    /// </summary>
    internal static ModelInfo? ConvertModelInfo(Model source)
    {
        try
        {
            ArgumentNullException.ThrowIfNull(source);
            string id = source.Name ?? throw new ArgumentException("Missing model ID.");
            if (id.StartsWith("models/", StringComparison.Ordinal))
            {
                id = id[7..];
            }

            ArgumentException.ThrowIfNullOrWhiteSpace(id);
            if (source.SupportedActions?.Contains("embedContent", StringComparer.Ordinal) == true)
            {
                ModelInfo? embedding = ModelRegistry.Google.AllEmbeddingModels.FirstOrDefault(model =>
                    string.Equals(model.Id, id, StringComparison.Ordinal));
                if (embedding is null)
                {
                    Trace.TraceWarning("Skipping Google embedding model '{0}': missing registered dimensions.", id);
                    return null;
                }

                return new ModelInfo(id)
                {
                    Publisher = ModelPublishers.Google,
                    Name = string.IsNullOrWhiteSpace(source.DisplayName) ? id : source.DisplayName,
                    ContextLength = source.InputTokenLimit ?? embedding.ContextLength,
                    Capabilities = new ModelCapabilities { Embeddings = true, Functions = false },
                    Embedding = new EmbeddingModelDetails { DefaultDimensions = embedding.Embedding?.DefaultDimensions, SupportsDimensionReduction = embedding.Embedding?.SupportsDimensionReduction },
                    InputModality = Modalities.Text,
                    OutputModality = Modalities.Vector,
                    Reasoning = ReasoningCapabilities.None
                };
            }

            if (id.Contains("preview", StringComparison.Ordinal) ||
                id.Contains("embedding", StringComparison.Ordinal) ||
                source.SupportedActions?.Contains("generateContent", StringComparer.Ordinal) != true)
            {
                return null;
            }

            ModelInfo? registered = ModelRegistry.Google.AllModels.FirstOrDefault(model =>
                string.Equals(model.Id, id, StringComparison.Ordinal));
            int? maxOutputTokens = source.OutputTokenLimit ?? registered?.MaxOutputTokens;
            int? contextLength = source.InputTokenLimit ?? registered?.ContextLength;
            if (maxOutputTokens is null || contextLength is null)
            {
                Trace.TraceWarning("Skipping Google model '{0}': missing token limits.", id);
                return null;
            }

            ReasoningCapabilities reasoning = source.Thinking switch
            {
                false => ReasoningCapabilities.None,
                true => registered?.Reasoning.IsSupported == true ? registered.Reasoning : new ReasoningCapabilities { IsSupported = true },
                null => registered?.Reasoning ?? new ReasoningCapabilities()
            };

            return new ModelInfo(id)
            {
                Publisher = ModelPublishers.Google,
                Name = string.IsNullOrWhiteSpace(source.DisplayName) ? id : source.DisplayName,
                MaxOutputTokens = maxOutputTokens.Value,
                ContextLength = contextLength.Value,
                InputModality = registered?.InputModality ?? Modalities.Text,
                OutputModality = registered?.OutputModality ?? Modalities.Text,
                Reasoning = reasoning,
                Capabilities = new ModelCapabilities { Chat = true, Functions = registered?.Capabilities.Functions }
            };
        }
        catch (ArgumentException ex)
        {
            Trace.TraceWarning("Skipping Google model '{0}': {1}", source?.Name ?? "<missing>", ex.Message);
            return null;
        }
    }

    /// <summary>
    /// Converts each page of SDK model metadata in API response order.
    /// </summary>
    protected override async Task<IReadOnlyList<ModelInfo>> EnumerateModelsAsync(CancellationToken cancellationToken)
    {
        List<ModelInfo> models = [];
        await using Client client = this.clientFactory();

        ListModelsConfig config = new() { PageSize = 50 };
        Pager<Model, ListModelsConfig, ListModelsResponse> result = await client.Models.ListAsync(config, cancellationToken).ConfigureAwait(false);
        do
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (Model source in result.CurrentPage)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (ConvertModelInfo(source) is { } model)
                {
                    models.Add(model);
                }
            }

            // The SDK captures ListAsync's cancellation token for subsequent requests.
        } while (await result.NextPageAsync().ConfigureAwait(false));

        return models;
    }
}
