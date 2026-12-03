using System.Text.Json;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Utilities;

namespace Simulacrum.AI
{
    /// <summary>
    /// Provides common model validation, client metadata, and function invocation support for chat clients.
    /// </summary>
    public abstract class ChatClientBase
    {
        /// <summary>
        /// The default timeout for provider requests.
        /// </summary>
        protected static readonly TimeSpan RequestTimeout = TimeSpan.FromMinutes(10);

        /// <summary>
        /// Initializes a new instance of the ClientBase class.
        /// </summary>
        /// <param name="modelInfo">Model information.</param>
        /// <param name="provider">The hosting provider, when known.</param>
        /// <param name="providerUri">The hosting provider endpoint, when known.</param>
        protected ChatClientBase(IModelInfo modelInfo, Provider? provider = null, Uri? providerUri = null)
        {
            this.ModelInfo = ReasoningValidation.ValidateModel(modelInfo);
            this.HostingProvider = provider;
            this.ClientMetadata = new ChatClientMetadata(provider?.ToString() ?? providerUri?.Host ?? "Unknown",
                providerUri, modelInfo.Id);
        }

        /// <summary>The hosting service, when known, independently of the model's publisher.</summary>
        protected Provider? HostingProvider { get; }

        /// <summary>Hosting metadata for this client.</summary>
        protected ChatClientMetadata ClientMetadata { get; }

        /// <summary>
        /// Model information.
        /// </summary>
        public IModelInfo ModelInfo { get; }

        /// <summary>
        /// Calls function asynchronously.
        /// </summary>
        /// <param name="function">Function to invoke.</param>
        /// <param name="functionArguments">Function arguments.</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <returns>Function tool response.</returns>
        internal async Task<string> CallFunctionAsync(
            AIFunction function,
            string functionArguments,
            CancellationToken cancellationToken)
        {
            AIFunctionArguments arguments = new AIFunctionArguments(JsonUtil.ExtractArguments(functionArguments));
            object? response = await function.InvokeAsync(arguments, cancellationToken).ConfigureAwait(false);
            if (response is null)
            {
                return $"Tool {function} returned no data.";
            }

            if (response is JsonElement element)
            {
                // Prefer structured content, if present
                if (element.TryGetProperty("structuredContent", out JsonElement structuredElem) &&
                    structuredElem.ValueKind == JsonValueKind.Object)
                {
                    return structuredElem.ToString();
                }

                // See if we have text content
                if (element.TryGetProperty("content", out JsonElement contentElem) &&
                    contentElem.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement item in contentElem.EnumerateArray())
                    {
                        if (item.ValueKind != JsonValueKind.Object)
                        {
                            continue;
                        }

                        if (item.TryGetProperty("type", out JsonElement typeElem) &&
                            typeElem.ValueKind == JsonValueKind.String &&
                            typeElem.GetString() == "text" &&
                            item.TryGetProperty("text", out JsonElement textElem) &&
                            textElem.ValueKind == JsonValueKind.String)
                        {
                            string text = textElem.GetString()!;
                            return text;
                        }
                    }
                }
            }

            // If tool contains valid json string we don't want to serialize it one more time
            if (response is string jsonString && JsonUtil.TryParseJson(jsonString, out JsonElement _))
            {
                return jsonString;
            }

            return JsonSerializer.Serialize(response);
        }

        /// <summary>
        /// Returns an endpoint URI whose path ends with a single slash.
        /// </summary>
        protected static Uri NormalizeEndpoint(Uri endpoint)
        {
            return new UriBuilder(endpoint)
            {
                Path = endpoint.AbsolutePath.TrimEnd('/') + "/"
            }.Uri;
        }

        /// <summary>
        /// Validates the model's per-request reasoning controls.
        /// </summary>
        /// <param name="options">The request options, or null to use provider defaults.</param>
        protected void ValidateOptions(ChatOptions? options)
        {
            ReasoningValidation.ResolveOptions(this.ModelInfo, options);
        }

        /// <summary>
        /// Validates reasoning options and throws if invalid options were provided.
        /// </summary>
        /// <param name="reasoning">Reasoning options to validate.</param>
        protected void ValidateReasoningOptions(ReasoningOptions? reasoning)
        {
            this.ValidateOptions(reasoning is null ? null : new ChatOptions { Reasoning = reasoning });
        }
    }
}
