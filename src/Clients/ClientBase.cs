using System.ClientModel.Primitives;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Extensions;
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
            this.ModelInfo = Validate(modelInfo);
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
        /// 
        /// </summary>
        /// <param name="options"></param>
        /// <exception cref="ArgumentException"></exception>
        /// <exception cref="SimulacrumException"></exception>

        protected void ValidateOptions(ChatOptions? options)
        {
            if (options is null)
            {
                return;
            }

            // Validate reasoning override for 'minimal' and 'max' effort levels
            string effortOverride = options.ReasoningEffortOverride ?? string.Empty;
            bool validOverride = this.ModelInfo.Reasoning.IsSupported &&
                                 (effortOverride == string.Empty ||
                                  (effortOverride == "minimal" && this.ModelInfo.Reasoning.MinimalReasoning) ||
                                  (effortOverride == "max" && this.ModelInfo.Reasoning.MaxReasoning));
            if (!validOverride)
            {
                throw new ArgumentException($"Reasoning effort override '{effortOverride}' cannot be used with model {this.ModelInfo.Id}.");
            }

            if (options.Reasoning is null)
            {
                return;
            }

            if (options.Reasoning.Effort is { } effort)
            {
                if (effort == ReasoningEffort.None && !this.ModelInfo.Reasoning.IsSupported)
                {
                    return;
                }

                if (this.ModelInfo.Reasoning.IsSupported && !this.ModelInfo.Reasoning.SupportedEfforts.Contains(effort))
                {
                    StringBuilder sb = new StringBuilder(256);
                    string supportedEfforts = string.Join(", ", this.ModelInfo.Reasoning.SupportedEfforts ?? []);
                    sb.AppendLine($"Model '{this.ModelInfo.Id}' does not support reasoning effort '{effort}'.");
                    sb.Append($"Supported values are: {supportedEfforts}.");
                    throw new SimulacrumException(this.ModelInfo.Provider, sb.ToString());
                }
            }

        }

        private static IModelInfo Validate(IModelInfo modelInfo)
        {
            ArgumentException.ThrowIfNullOrEmpty(modelInfo.Id);
            ArgumentException.ThrowIfNullOrEmpty(modelInfo.Name);

            if (modelInfo.Reasoning.IsSupported)
            {
                ReasoningEffort[] efforts = modelInfo.Reasoning.SupportedEfforts ?? [];
                if (efforts.Length == 0 || efforts is [ReasoningEffort.None])
                {
                    throw new ArgumentException("Model info is missing supported reasoning efforts.");
                }

                if (efforts.Distinct().Count() != efforts.Length)
                {
                    throw new ArgumentException("Model info has duplicate reasoning efforts.");
                }
            }
            else if (modelInfo.Reasoning.SupportedEfforts is not null &&
                     modelInfo.Reasoning.SupportedEfforts.Length > 0 &&
                     !(modelInfo.Reasoning.SupportedEfforts.Length == 1 &&
                       modelInfo.Reasoning.SupportedEfforts is [ReasoningEffort.None]))
            {
                throw new ArgumentException($"Model '{modelInfo.Id}' is not reasoning but has supported reasoning efforts.");
            }

            return modelInfo;
        }
    }
}
