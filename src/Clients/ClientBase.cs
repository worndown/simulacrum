using System.ClientModel.Primitives;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Utilities;

namespace Simulacrum.AI.Clients
{
    public abstract class ClientBase
    {
        protected static readonly TimeSpan RequestTimeout = TimeSpan.FromMinutes(10);
        protected static readonly PipelinePolicy RetryPolicy = new ClientRetryPolicy();

        /// <summary>
        /// Initializes a new instance of the ClientBase class.
        /// </summary>
        /// <param name="modelInfo">Model information.</param>
        protected ClientBase(IModelInfo modelInfo)
        {
            this.ModelInfo = modelInfo;
        }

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

        protected static Uri NormalizeEndpoint(Uri endpoint)
        {
            return new UriBuilder(endpoint)
            {
                Path = endpoint.AbsolutePath.TrimEnd('/') + "/"
            }.Uri;
        }

        /// <summary>
        /// Validates reasoning options and throws if invalid options were provided.
        /// </summary>
        /// <param name="reasoning">Reasoning options to validate.</param>
        protected void ValidateReasoningOptions(ReasoningOptions? reasoning)
        {
            if (reasoning is null)
            {
                return;
            }

            if (this.ModelInfo.Reasoning.SupportedEfforts is not null)
            {
                if (reasoning.Effort is null)
                {
                    throw new ArgumentException("Reasoning effort must be specified.");
                }

                ReasoningEffort effort = reasoning.Effort.Value;
                if (!this.ModelInfo.Reasoning.SupportedEfforts.Contains(effort))
                {
                    StringBuilder sb = new StringBuilder(256);
                    string supportedEfforts = string.Join(", ", this.ModelInfo.Reasoning.SupportedEfforts);
                    sb.AppendLine($"Model {this.ModelInfo.Id} does not support reasoning effort {effort}.");
                    sb.Append($"Supported values are: {supportedEfforts}.");
                    throw new SimulacrumException(this.ModelInfo.Provider, sb.ToString());
                }
            }
        }
    }
}
