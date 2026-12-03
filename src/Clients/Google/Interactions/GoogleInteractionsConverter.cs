using Google.GenAI.Types;
using Microsoft.Extensions.AI;
using System.Text.Json;

namespace Simulacrum.AI.Clients.Google.Interactions
{
    /// <summary>
    /// Converts between Microsoft.Extensions.AI and Google.GenAI types.
    /// </summary>
    internal static class GoogleInteractionsConverter
    {
        internal const string FunctionCallIdProperty = "google.function_call_id";
        internal const string ExecutableCodeProperty = "google.executable_code";
        internal const string CodeExecutionResultProperty = "google.code_execution_result";

        /// <summary>
        /// Correlates a normalized function call with its name and original, possibly absent, provider identifier.
        /// </summary>
        /// <param name="Name">The function name used to replay a correlated result.</param>
        /// <param name="ProviderId">The original provider identifier, which may be absent.</param>
        private sealed record FunctionCallBinding(string Name, string? ProviderId);

        /// <summary>A thought signature that can be used to skip thought validation when sending foreign function calls.</summary>
        /// <remarks>
        /// See https://ai.google.dev/gemini-api/docs/thought-signatures#faqs.
        /// This is more common in agentic scenarios, where a chat history is built up across multiple providers/models.
        /// </remarks>
        private static readonly byte[] SkipThoughtValidation = "skip_thought_signature_validator"u8.ToArray();

        /// <summary>
        /// Converts a Google <see cref="FinishReason"/> to a <see cref="ChatFinishReason"/>.
        /// </summary>
        /// <param name="finishReason">The Google finish reason, or null.</param>
        /// <returns>The equivalent <see cref="ChatFinishReason"/>, preserving unknown outcomes verbatim,
        /// or null when the SDK value is missing or blank.</returns>
        public static ChatFinishReason? ConvertFinishReason(FinishReason? finishReason)
        {
            string? value = finishReason?.Value;
            if (string.IsNullOrWhiteSpace(value)) return null;

            return value switch
            {
                "STOP" or "FINISH_REASON_UNSPECIFIED" => ChatFinishReason.Stop,
                "MAX_TOKENS" => ChatFinishReason.Length,
                "SAFETY" or "RECITATION" or "LANGUAGE" or "BLOCKLIST" or "PROHIBITED_CONTENT" or
                "SPII" or "IMAGE_SAFETY" or "IMAGE_PROHIBITED_CONTENT" or "IMAGE_RECITATION" or
                "ESCALATION" or "MODEL_ARMOR" => ChatFinishReason.ContentFilter,
                _ => new ChatFinishReason(value),
            };
        }

        /// <summary>
        /// Converts Google usage metadata to <see cref="UsageDetails"/>.
        /// </summary>
        /// <param name="usageMetadata">The Google usage metadata.</param>
        /// <returns>A <see cref="UsageDetails"/> instance with mapped token counts.</returns>
        public static UsageDetails ConvertUsageDetails(GenerateContentResponseUsageMetadata usageMetadata)
        {
            UsageDetails details = new UsageDetails
            {
                InputTokenCount = usageMetadata.PromptTokenCount,
                CachedInputTokenCount = usageMetadata.CachedContentTokenCount,
                // Normalized output includes known candidate and thought tokens; a missing component contributes zero.
                OutputTokenCount = usageMetadata.CandidatesTokenCount is not null || usageMetadata.ThoughtsTokenCount is not null
                    ? (long)(usageMetadata.CandidatesTokenCount ?? 0) + (long)(usageMetadata.ThoughtsTokenCount ?? 0)
                    : usageMetadata.PromptTokenCount is not null ? 0 : null,
                ReasoningTokenCount = usageMetadata.ThoughtsTokenCount,
                TotalTokenCount = usageMetadata.TotalTokenCount,
            };

            AddIfPresent(nameof(usageMetadata.ToolUsePromptTokenCount), usageMetadata.ToolUsePromptTokenCount);
            return details;

            void AddIfPresent(string key, int? value)
            {
                if (value is { } i)
                {
                    (details.AdditionalCounts ??= new())[key] = i;
                }
            }
        }

        /// <summary>
        /// Creates a Google GenAI request from chat messages and options.
        /// </summary>
        /// <param name="modelInfo">Model information used to configure thinking behavior.</param>
        /// <param name="messages">The chat messages to convert.</param>
        /// <param name="options">Optional chat options (temperature, tools, etc.).</param>
        /// <returns>A tuple of converted content list and generation config.</returns>
        public static (List<Content> Contents, GenerateContentConfig Config) CreateRequest(IModelInfo modelInfo, IEnumerable<ChatMessage> messages, ChatOptions? options)
        {
            ReasoningSelection reasoning = ReasoningValidation.ResolveOptions(modelInfo, options);
            List<Content> contents = [];
            GenerateContentConfig config = new GenerateContentConfig();

            if (options is not null)
            {
                if (options.FrequencyPenalty is { } frequencyPenalty)
                {
                    config.FrequencyPenalty ??= frequencyPenalty;
                }

                if (options.Instructions is { } instructions)
                {
                    ((config.SystemInstruction ??= new()).Parts ??= new()).Add(new() { Text = instructions });
                }

                if (options.MaxOutputTokens is { } maxOutputTokens)
                {
                    config.MaxOutputTokens ??= maxOutputTokens;
                }

                if (options.PresencePenalty is { } presencePenalty)
                {
                    config.PresencePenalty ??= presencePenalty;
                }

                if (options.Seed is { } seed)
                {
                    config.Seed ??= (int)seed;
                }

                if (options.StopSequences is { } stopSequences)
                {
                    (config.StopSequences ??= new()).AddRange(stopSequences);
                }

                if (options.Temperature is { } temperature)
                {
                    config.Temperature ??= temperature;
                }

                if (options.TopP is { } topP)
                {
                    config.TopP ??= topP;
                }

                if (options.TopK is { } topK)
                {
                    config.TopK ??= topK;
                }

                config.ThinkingConfig = CreateThinkingConfig(modelInfo, reasoning);

                // Populate tools. Each kind of tool is added on its own, except for function declarations,
                // which are grouped into a single FunctionDeclaration.
                List<FunctionDeclaration>? functionDeclarations = null;
                if (options.Tools is { } tools)
                {
                    foreach (AITool tool in tools)
                    {
                        switch (tool)
                        {
                            case AIFunctionDeclaration af:
                                functionDeclarations ??= new();
                                functionDeclarations.Add(new()
                                {
                                    Name = af.Name,
                                    Description = af.Description ?? "",
                                    ParametersJsonSchema = af.JsonSchema,
                                });
                                break;

                            case HostedCodeInterpreterTool:
                                (config.Tools ??= new()).Add(new() { CodeExecution = new() });
                                break;

                            case HostedFileSearchTool:
                                (config.Tools ??= new()).Add(new() { Retrieval = new() });
                                break;

                            case HostedWebSearchTool:
                                (config.Tools ??= new()).Add(new() { GoogleSearch = new() });
                                break;
                        }
                    }
                }

                if (functionDeclarations is { Count: > 0 })
                {
                    Tool functionTools = new();
                    (functionTools.FunctionDeclarations ??= new()).AddRange(functionDeclarations);
                    (config.Tools ??= new()).Add(functionTools);
                }

                // Transfer over the tool mode if there are any tools.
                if (options.ToolMode is { } toolMode && config.Tools?.Count > 0)
                {
                    switch (toolMode)
                    {
                        case NoneChatToolMode:
                            config.ToolConfig = new() { FunctionCallingConfig = new() { Mode = FunctionCallingConfigMode.None } };
                            break;

                        case AutoChatToolMode:
                            config.ToolConfig = new() { FunctionCallingConfig = new() { Mode = FunctionCallingConfigMode.Auto } };
                            break;

                        case RequiredChatToolMode required:
                            config.ToolConfig = new() { FunctionCallingConfig = new() { Mode = FunctionCallingConfigMode.Any } };
                            if (required.RequiredFunctionName is not null)
                            {
                                ((config.ToolConfig.FunctionCallingConfig ??= new()).AllowedFunctionNames ??= new()).Add(required.RequiredFunctionName);
                            }
                            break;
                    }
                }

                // Set the response format if specified.
                if (options.ResponseFormat is ChatResponseFormatJson responseFormat)
                {
                    config.ResponseMimeType = "application/json";
                    if (responseFormat.Schema is { } schema)
                    {
                        config.ResponseJsonSchema = schema;
                    }
                }
            }

            // Transfer messages to request, handling system messages specially
            Dictionary<string, FunctionCallBinding> outstandingCalls = new(StringComparer.Ordinal);
            foreach (ChatMessage message in messages)
            {
                if (message.Role == ChatRole.System)
                {
                    string instruction = message.Text;
                    if (!string.IsNullOrWhiteSpace(instruction))
                    {
                        ((config.SystemInstruction ??= new()).Parts ??= new()).Add(new() { Text = instruction });
                    }

                    continue;
                }

                Content content = new() { Role = message.Role == ChatRole.Assistant ? "model" : "user" };
                content.Parts ??= new();
                AddPartsForAIContents(outstandingCalls, message.Contents, content.Parts);

                if (content.Parts.Count > 0) contents.Add(content);
            }

            // Make sure the request contains at least one content part (the request would always fail if empty).
            if (!contents.SelectMany(c => c.Parts ?? Enumerable.Empty<Part>()).Any())
            {
                contents.Add(new() { Role = "user", Parts = new() { { new() { Text = "" } } } });
            }

            return (contents, config);
        }

        /// <summary>
        /// Creates a <see cref="ThinkingConfig"/> from the validated reasoning controls.
        /// </summary>
        /// <param name="modelInfo">Model information used to determine supported thinking levels.</param>
        /// <param name="reasoning">The effective reasoning controls.</param>
        /// <returns>A configured <see cref="ThinkingConfig"/>, or null for provider defaults.</returns>
        private static ThinkingConfig? CreateThinkingConfig(IModelInfo modelInfo, ReasoningSelection reasoning)
        {
            if (reasoning.Override == "max")
            {
                throw ReasoningValidation.Unsupported(modelInfo, "max reasoning in the Google adapter");
            }

            if (reasoning == default)
            {
                return null;
            }

            ThinkingConfig config = new ThinkingConfig();
            if (reasoning.Override == "minimal")
            {
                config.ThinkingLevel = ThinkingLevel.Minimal;
            }
            else if (reasoning.Effort == ReasoningEffort.None)
            {
                config.IncludeThoughts = false;
                config.ThinkingBudget = 0;
            }
            else if (reasoning.Effort is { } effort)
            {
                config.ThinkingLevel = ToThinkingLevel(effort);
            }

            if (reasoning.Output is { } output && reasoning.Effort != ReasoningEffort.None)
            {
                config.IncludeThoughts = output != ReasoningOutput.None;
            }

            return config;
        }

        /// <summary>
        /// Converts <see cref="ReasoningEffort"/> into Google <see cref="ThinkingLevel"/> value.
        /// </summary>
        /// <param name="effort">Reasoning effort to convert.</param>
        /// <returns>Corresponding thinking level.</returns>
        private static ThinkingLevel ToThinkingLevel(ReasoningEffort effort)
        {
            return effort switch
            {
                ReasoningEffort.Low => ThinkingLevel.Low,
                ReasoningEffort.Medium => ThinkingLevel.Medium,
                ReasoningEffort.High or ReasoningEffort.ExtraHigh => ThinkingLevel.High,
                _ => throw new ArgumentOutOfRangeException(nameof(effort))
            };
        }

        /// <summary>
        /// Converts a list of <see cref="AIContent"/> items into Google GenAI <see cref="Part"/> objects.
        /// </summary>
        /// <param name="outstandingCalls">Outstanding calls keyed by their internal correlation IDs.</param>
        /// <param name="contents">The AI content items to convert.</param>
        /// <param name="parts">The target list to add converted parts to.</param>
        private static void AddPartsForAIContents(Dictionary<string, FunctionCallBinding> outstandingCalls, IList<AIContent> contents, List<Part> parts)
        {
            for (int i = 0; i < contents.Count; i++)
            {
                var content = contents[i];
                if (content is WebSearchToolCallContent or WebSearchToolResultContent ||
                    content is TextContent { Text.Length: 0 } &&
                    content.AdditionalProperties?.ContainsKey(GoogleAttributionAccumulator.AttributionOnlyProperty) == true)
                    continue;
                byte[]? thoughtSignature = null;

                if (content is not TextReasoningContent { ProtectedData: not null } &&
                    i + 1 < contents.Count &&
                    contents[i + 1] is TextReasoningContent nextReasoning &&
                    string.IsNullOrWhiteSpace(nextReasoning.Text) &&
                    nextReasoning.ProtectedData is { } protectedData)
                {
                    i++;
                    thoughtSignature = Convert.FromBase64String(protectedData);
                }

                // Before the main switch, do any necessary state tracking. We want to do this
                // even if the AIContent includes a Part as its RawRepresentation.
                if (content is FunctionCallContent fcc)
                {
                    if (!outstandingCalls.TryAdd(fcc.CallId, new(fcc.Name, GetProviderFunctionCallId(fcc))))
                    {
                        throw new ArgumentException($"Duplicate outstanding Google function-call ID '{fcc.CallId}'.", "messages");
                    }
                }

                Part? part = null;
                switch (content)
                {
                    case AIContent aic when aic is not FunctionResultContent && aic.RawRepresentation is Part rawPart:
                        part = rawPart;
                        break;

                    case CodeInterpreterToolCallContent call when call.AdditionalProperties?.ContainsKey(ExecutableCodeProperty) == true:
                        part = new() { ExecutableCode = ReadCodeExecutionPayload<ExecutableCode>(call, ExecutableCodeProperty, call.CallId) };
                        break;

                    case CodeInterpreterToolResultContent result when result.AdditionalProperties?.ContainsKey(CodeExecutionResultProperty) == true:
                        part = new() { CodeExecutionResult = ReadCodeExecutionPayload<CodeExecutionResult>(result, CodeExecutionResultProperty, result.CallId) };
                        break;

                    case TextContent textContent:
                        part = new() { Text = textContent.Text };
                        break;

                    case TextReasoningContent reasoningContent:
                        part = new()
                        {
                            Thought = true,
                            Text = !string.IsNullOrWhiteSpace(reasoningContent.Text) ? reasoningContent.Text : null,
                            ThoughtSignature = reasoningContent.ProtectedData is not null ? Convert.FromBase64String(reasoningContent.ProtectedData) : null,
                        };
                        break;

                    case DataContent dataContent:
                        part = new()
                        {
                            InlineData = new()
                            {
                                MimeType = dataContent.MediaType,
                                Data = dataContent.Data.ToArray(),
                                //DisplayName = dataContent.Name, <-- throws unsupported exception when display name is set
                            }
                        };
                        break;

                    case UriContent uriContent:
                        part = new()
                        {
                            FileData = new()
                            {
                                FileUri = uriContent.Uri.AbsoluteUri,
                                MimeType = uriContent.MediaType,
                            }
                        };
                        break;

                    case FunctionCallContent functionCallContent:
                        part = new()
                        {
                            FunctionCall = new()
                            {
                                Id = outstandingCalls[functionCallContent.CallId].ProviderId,
                                Name = functionCallContent.Name,
                                Args = functionCallContent.Arguments is null ? null : functionCallContent.Arguments as Dictionary<string, object> ?? new(functionCallContent.Arguments!),
                            },
                            ThoughtSignature = thoughtSignature ?? SkipThoughtValidation,
                        };
                        break;

                    case FunctionResultContent functionResultContent:
                        if (!outstandingCalls.Remove(functionResultContent.CallId, out FunctionCallBinding? binding))
                        {
                            throw new ArgumentException($"No outstanding Google function call matches result ID '{functionResultContent.CallId}'.", "messages");
                        }

                        FunctionResponse funcResponse = new()
                        {
                            Id = binding.ProviderId,
                            Name = binding.Name,
                        };

                        string responseKey = functionResultContent.Exception is null ? "result" : "error";
                        try
                        {
                            switch (functionResultContent.Result)
                            {
                                case null:
                                    break;

                                case AIContent aic when ToFunctionResponsePart(aic) is { } singleContentBlob:
                                    funcResponse.Parts = new() { singleContentBlob };
                                    break;

                                case IEnumerable<AIContent> aiContents:
                                    List<AIContent> nonBlobContent = [];
                                    // Snapshot the tool's enumerable once, retaining the native media path.
                                    foreach (AIContent aiContent in aiContents.ToArray())
                                    {
                                        if (ToFunctionResponsePart(aiContent) is { } contentBlob)
                                        {
                                            (funcResponse.Parts ??= new()).Add(contentBlob);
                                        }
                                        else
                                        {
                                            nonBlobContent.Add(aiContent);
                                        }
                                    }

                                    if (nonBlobContent.Count > 0 || funcResponse.Parts is null)
                                    {
                                        funcResponse.Response = new()
                                        {
                                            [responseKey] = ToolResultRenderer.NormalizeValue(nonBlobContent, functionResultContent.Exception)!
                                        };
                                    }
                                    break;

                                default:
                                    funcResponse.Response = new()
                                    {
                                        [responseKey] = ToolResultRenderer.NormalizeValue(functionResultContent.Result, functionResultContent.Exception)!
                                    };
                                    break;
                            }

                            // An explicit response makes null, media-only, and failed results correlated
                            // and usable while retaining Gemini's native FunctionResponse.Parts.
                            funcResponse.Response ??= new()
                            {
                                [responseKey] = ToolResultRenderer.NormalizeValue(null, functionResultContent.Exception) ?? JsonElement.Parse("null")
                            };
                            part = new() { FunctionResponse = funcResponse };
                        }
                        catch (Exception exception)
                        {
                            throw ToolResultRenderer.PreparationError("Google Gemini", functionResultContent.CallId, exception);
                        }

                        static FunctionResponsePart? ToFunctionResponsePart(AIContent content)
                        {
                            switch (content)
                            {
                                case DataContent dc when IsSupportedMediaType(dc.MediaType):
                                    FunctionResponseBlob dataBlob = new()
                                    {
                                        MimeType = dc.MediaType,
                                        Data = dc.Data.Span.ToArray(),
                                    };

                                    if (!string.IsNullOrWhiteSpace(dc.Name))
                                    {
                                        dataBlob.DisplayName = dc.Name;
                                    }

                                    return new() { InlineData = dataBlob };

                                case UriContent uc when IsSupportedMediaType(uc.MediaType):
                                    return new()
                                    {
                                        FileData = new()
                                        {
                                            MimeType = uc.MediaType,
                                            FileUri = uc.Uri.AbsoluteUri,
                                        }
                                    };

                                case AIContent when content is not TextContent && content.RawRepresentation is FunctionResponsePart functionResponsePart:
                                    return functionResponsePart;

                                default:
                                    return null;
                            }

                            // https://docs.cloud.google.com/vertex-ai/generative-ai/docs/multimodal/function-calling#mm-fr
                            static bool IsSupportedMediaType(string mediaType) =>
                              // images
                              mediaType.Equals("image/png", StringComparison.OrdinalIgnoreCase) ||
                              mediaType.Equals("image/jpeg", StringComparison.OrdinalIgnoreCase) ||
                              mediaType.Equals("image/webp", StringComparison.OrdinalIgnoreCase) ||
                              // documents
                              mediaType.Equals("application/pdf", StringComparison.OrdinalIgnoreCase) ||
                              mediaType.Equals("text/plain", StringComparison.OrdinalIgnoreCase);
                        }
                        break;
                }

                if (part is not null)
                {
                    part.ThoughtSignature ??= thoughtSignature;
                    parts.Add(part);
                }
            }
        }

        /// <summary>
        /// Reads and validates native or restored metadata for a hosted code execution call or result.
        /// </summary>
        private static T ReadCodeExecutionPayload<T>(AIContent content, string key, string callId) where T : class
        {
            object? value = content.AdditionalProperties![key];
            try
            {
                // Native payloads retain their references. Restored payloads must be objects with
                // nullable string fields; do not let deserialization silently discard malformed data.
                if (value is T native)
                {
                    if (native is ExecutableCode { Code: null }) throw new JsonException("Executable code is required.");
                    return native;
                }
                if (value is ExecutableCode or CodeExecutionResult) throw new JsonException("Unexpected SDK payload type.");

                JsonElement payload = value is JsonElement element ? element : JsonSerializer.SerializeToElement(value);
                if (payload.ValueKind != JsonValueKind.Object) throw new JsonException("Expected an object.");
                HashSet<string> fields = new(StringComparer.Ordinal);
                foreach (JsonProperty property in payload.EnumerateObject())
                {
                    bool known = typeof(T) == typeof(ExecutableCode)
                        ? property.Name is "id" or "language" or "code"
                        : property.Name is "id" or "outcome" or "output";
                    if (!known || !fields.Add(property.Name) || property.Value.ValueKind is not (JsonValueKind.String or JsonValueKind.Null))
                        throw new JsonException($"Invalid payload field '{property.Name}'.");
                }

                T result = payload.Deserialize<T>() ?? throw new JsonException("Missing payload.");
                if (result is ExecutableCode { Code: null }) throw new JsonException("Executable code is required.");
                return result;
            }
            catch (Exception exception) when (exception is JsonException or NotSupportedException or InvalidOperationException)
            {
                throw new ArgumentException($"Invalid Google hosted code metadata '{key}' for CallId '{callId}'.", "messages", exception);
            }
        }

        /// <summary>
        /// Retrieves the original provider function call identifier, preserving an explicitly absent identifier.
        /// </summary>
        private static string? GetProviderFunctionCallId(FunctionCallContent call)
        {
            // Native data takes precedence, including a null ID. Persisted metadata supplies the
            // same distinction once runtime SDK objects have been discarded by serialization.
            if (call.RawRepresentation is Part { FunctionCall: { } nativeCall })
            {
                return nativeCall.Id;
            }

            if (call.AdditionalProperties?.TryGetValue(FunctionCallIdProperty, out object? providerId) is true)
            {
                return providerId switch
                {
                    null => null,
                    string id => id,
                    JsonElement { ValueKind: JsonValueKind.Null } => null,
                    JsonElement { ValueKind: JsonValueKind.String } element => element.GetString(),
                    _ => throw new ArgumentException($"Invalid Google provider ID metadata for function-call ID '{call.CallId}'.", "messages")
                };
            }

            return string.IsNullOrEmpty(call.CallId) ? null : call.CallId;
        }
    }
}
