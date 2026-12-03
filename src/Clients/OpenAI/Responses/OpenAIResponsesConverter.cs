using System.Text;
using System.Net;
using System.Text.Json;
using global::OpenAI.Responses;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Utilities;

namespace Simulacrum.AI.Clients.OpenAI.Responses
{

    /// <summary>
    /// Converts between Microsoft.Extensions.AI types and OpenAI Responses API types.
    /// </summary>
    /// <remarks>
    /// Completed hosted searches produce no content. Failed or unfinished searches produce diagnostics
    /// retaining native items by reference and canonical SDK wire status. Diagnostics remain in returned
    /// history but are omitted from requests before native replay; search status does not determine finish reasons.
    /// </remarks>
    internal class OpenAIResponsesConverter
    {
        internal const string IncompleteFunctionCallErrorCode = "openai_responses_function_call_incomplete";
        internal const string FailedHostedSearchErrorCode = "openai_responses_hosted_search_failed";
        internal const string IncompleteHostedSearchErrorCode = "openai_responses_hosted_search_incomplete";

        #region OpenAI to Microsoft.Extensions.AI conversion

        /// <summary>Converts an unsuccessful hosted web search to a diagnostic without throwing.</summary>
        /// <param name="source">The native search item, retained by reference on the diagnostic.</param>
        /// <returns>Null for Completed; a failure diagnostic for Failed; an unfinished diagnostic for other or absent statuses.</returns>
        public static ErrorContent? ToAIContent(WebSearchCallResponseItem source)
        {
            if (source.Status == WebSearchCallStatus.Completed) return null;
            string? status = source.Status switch
            {
                null => null,
                WebSearchCallStatus.InProgress => "in_progress",
                WebSearchCallStatus.Searching => "searching",
                WebSearchCallStatus.Failed => "failed",
                _ => source.Status.Value.ToString()
            };
            return CreateHostedSearchDiagnostic(source, "web_search", status, source.Status == WebSearchCallStatus.Failed);
        }

        /// <summary>Converts an unsuccessful hosted file search to a diagnostic without throwing.</summary>
        /// <param name="source">The native search item, retained by reference on the diagnostic.</param>
        /// <returns>Null for Completed; a failure diagnostic for Failed; an unfinished diagnostic for other or absent statuses.</returns>
        public static ErrorContent? ToAIContent(FileSearchCallResponseItem source)
        {
            if (source.Status == FileSearchCallStatus.Completed) return null;
            string? status = source.Status switch
            {
                null => null,
                FileSearchCallStatus.InProgress => "in_progress",
                FileSearchCallStatus.Searching => "searching",
                FileSearchCallStatus.Incomplete => "incomplete",
                FileSearchCallStatus.Failed => "failed",
                _ => source.Status.Value.ToString()
            };
            return CreateHostedSearchDiagnostic(source, "file_search", status, source.Status == FileSearchCallStatus.Failed);
        }

        /// <summary>
        /// Creates diagnostic content for a failed or incomplete hosted search while retaining provider metadata.
        /// </summary>
        private static ErrorContent CreateHostedSearchDiagnostic(ResponseItem source, string searchType, string? status, bool failed)
        {
            AdditionalPropertiesDictionary properties = new()
            {
                ["openai.responses.hosted_search_type"] = searchType
            };
            if (source.Id is not null) properties["openai.responses.item_id"] = source.Id;
            if (status is not null) properties["openai.responses.hosted_search_status"] = status;
            return new ErrorContent($"Hosted {(searchType == "web_search" ? "web" : "file")} search call {(failed ? "failed." : "did not complete.")}")
            {
                ErrorCode = failed ? FailedHostedSearchErrorCode : IncompleteHostedSearchErrorCode,
                RawRepresentation = source,
                AdditionalProperties = properties
            };
        }

        /// <summary>
        /// Converts a completed function call to executable content, or an unfinished call to a diagnostic.
        /// </summary>
        /// <param name="source">The native function call, retained by reference on the returned content.</param>
        /// <param name="responseStatus">The enclosing response status.</param>
        /// <returns>
        /// A <see cref="FunctionCallContent"/> for a completed call, or a statusless call in a completed response.
        /// Otherwise an <see cref="ErrorContent"/> with unparsed arguments and primitive native metadata.
        /// </returns>
        public static AIContent ToAIContent(FunctionCallResponseItem source, ResponseStatus? responseStatus)
        {
            if (source.Status == FunctionCallStatus.Completed ||
                (source.Status is null && responseStatus == ResponseStatus.Completed))
            {
                return new FunctionCallContent(source.CallId, source.FunctionName,
                    JsonUtil.ExtractArguments(source.FunctionArguments.ToString()))
                {
                    RawRepresentation = source
                };
            }

            AdditionalPropertiesDictionary properties = new()
            {
                ["openai.responses.call_id"] = source.CallId,
                ["openai.responses.function_name"] = source.FunctionName,
                ["openai.responses.function_arguments"] = source.FunctionArguments.ToString()
            };
            if (source.Id is not null)
            {
                properties["openai.responses.item_id"] = source.Id;
            }

            if (source.Status is not null)
            {
                properties["openai.responses.function_call_status"] = source.Status.Value switch
                {
                    FunctionCallStatus.InProgress => "in_progress",
                    FunctionCallStatus.Completed => "completed",
                    FunctionCallStatus.Incomplete => "incomplete",
                    _ => source.Status.Value.ToString()
                };
            }

            return new ErrorContent("Function call did not complete.")
            {
                ErrorCode = IncompleteFunctionCallErrorCode,
                RawRepresentation = source,
                AdditionalProperties = properties
            };
        }

        /// <summary>
        /// Retains available native incomplete details and the exact supplied reason on the response.
        /// </summary>
        /// <param name="source">The terminal response.</param>
        /// <returns>Response-scoped properties, or null when incomplete details are unavailable.</returns>
        public static AdditionalPropertiesDictionary? ToAdditionalProperties(ResponseResult source)
        {
            if (source.IncompleteStatusDetails is not { } details)
            {
                return null;
            }

            AdditionalPropertiesDictionary properties = new()
            {
                ["openai.responses.incomplete_details"] = details
            };
            if (details.Reason is not null)
            {
                properties["openai.responses.incomplete_reason"] = details.Reason.Value.ToString();
            }

            return properties;
        }

        /// <summary>
        /// Converts an OpenAI <see cref="MessageResponseItem"/> to a list of <see cref="AIContent"/>.
        /// </summary>
        /// <param name="source">The message response item to convert.</param>
        /// <returns>A list of AI content extracted from the message response item.</returns>
        /// <remarks>
        /// Output text and annotations retain their native SDK objects by reference for authoritative replay.
        /// URL regions retain SDK indices unchanged. File citations expose their filename as the title;
        /// file citations and paths retain their index and subtype in additional properties.
        /// </remarks>
        public static List<AIContent> ToAIContent(MessageResponseItem source)
        {
            List<AIContent> content = [];
            foreach (ResponseContentPart part in source.Content)
            {
                if (part.Kind == ResponseContentPartKind.OutputText)
                {
                    TextContent textContent = new TextContent(part.Text) { RawRepresentation = part };

                    if (part.OutputTextAnnotations is not null)
                    {
                        textContent.Annotations = new List<AIAnnotation>();
                        foreach (ResponseMessageAnnotation annotation in part.OutputTextAnnotations)
                        {
                            textContent.Annotations.Add(ToAIAnnotation(annotation));
                        }
                    }

                    content.Add(textContent);
                }
                else if (part.Kind == ResponseContentPartKind.InputText)
                {
                    // TODO: how to distinguish between input and output above?
                    TextContent textContent = new TextContent(part.Text);
                    content.Add(textContent);
                }
                else if (part.Kind == ResponseContentPartKind.Refusal)
                {
                    ErrorContent errorContent = new ErrorContent(part.Refusal) { RawRepresentation = part };
                    content.Add(errorContent);
                }
                else
                {
                    throw new NotSupportedException($"Content part '{part.GetType().Name}' not supported.");
                }
            }

            return content;
        }

        /// <summary>
        /// Converts an OpenAI <see cref="ReasoningResponseItem"/> to a list of <see cref="AIContent"/>.
        /// </summary>
        /// <param name="source">The reasoning response item to convert.</param>
        /// <returns>A list containing the extracted reasoning content, if any.</returns>
        public static List<AIContent> ToAIContent(ReasoningResponseItem source)
        {
            List<AIContent> content = [];

            if (source.SummaryParts.Count > 0 || !string.IsNullOrEmpty(source.EncryptedContent))
            {
                TextReasoningContent trc = new TextReasoningContent(source.GetSummaryText()) { RawRepresentation = source };
                if (!string.IsNullOrEmpty(source.EncryptedContent))
                {
                    trc.ProtectedData = source.EncryptedContent;
                }

                content.Add(trc);
            }

            return content;
        }

        /// <summary>
        /// Chooses the finish reason, giving incomplete response status precedence over executable calls.
        /// </summary>
        /// <param name="source">The response containing the status and native incomplete reason.</param>
        /// <param name="hasFunctionCalls">Whether executable function calls were returned.</param>
        /// <returns>
        /// ContentFilter for content-filtered incomplete responses; Length for token exhaustion or missing or
        /// unrecognized incomplete reasons. Otherwise ToolCalls for executable calls, or Stop.
        /// </returns>
        /// <remarks>SDK reason equality is case-insensitive. Retained metadata is not trimmed or normalized.</remarks>
        public static ChatFinishReason ToChatFinishReason(ResponseResult source, bool hasFunctionCalls)
        {
            if (source.Status == ResponseStatus.Incomplete)
            {
                return source.IncompleteStatusDetails?.Reason == ResponseIncompleteStatusReason.ContentFilter
                    ? ChatFinishReason.ContentFilter : ChatFinishReason.Length;
            }

            return hasFunctionCalls ? ChatFinishReason.ToolCalls : ChatFinishReason.Stop;
        }

        /// <summary>
        /// Converts an OpenAI <see cref="ResponseTokenUsage"/> to <see cref="UsageDetails"/>.
        /// </summary>
        /// <param name="usage">The OpenAI response token usage to convert, or null when unavailable.</param>
        /// <returns>Available token counts, or null when usage is absent. Missing detail objects yield null detail counts.</returns>
        /// <remarks>Reported zero counts remain zero. Total tokens are calculated as input plus output.</remarks>
        public static UsageDetails? ToUsageDetails(ResponseTokenUsage? usage)
        {
            if (usage is null)
            {
                return null;
            }

            return new UsageDetails
            {
                InputTokenCount = usage.InputTokenCount,
                OutputTokenCount = usage.OutputTokenCount,
                TotalTokenCount = usage.InputTokenCount + usage.OutputTokenCount,
                CachedInputTokenCount = usage.InputTokenDetails?.CachedTokenCount,
                ReasoningTokenCount = usage.OutputTokenDetails?.ReasoningTokenCount
            };
        }

        #endregion

        #region Microsoft.Extensions.AI to OpenAI conversion

        /// <summary>
        /// Converts <see cref="ChatOptions"/> to OpenAI <see cref="CreateResponseOptions"/>.
        /// </summary>
        /// <param name="inputMessages">Conversation messages.</param>
        /// <param name="chatOptions">The chat options to convert.</param>
        /// <param name="modelInfo">The model information used to determine conversion behavior.</param>
        /// <param name="streaming">The flag indicating whether streaming is enabled.</param>
        /// <returns>The OpenAI response creation options, or null if chat options are null.</returns>
        public static CreateResponseOptions ToResponseCreationOptions(
            IEnumerable<ChatMessage> inputMessages,
            ChatOptions? chatOptions,
            IModelInfo modelInfo,
            bool? streaming = null)
        {
            ReasoningSelection reasoning = ReasoningValidation.ResolveOptions(modelInfo, chatOptions);
            List<ResponseItem> inputItems = ToOpenAIResponses(inputMessages);
            CreateResponseOptions result = new CreateResponseOptions(modelInfo.Id, inputItems)
            {
                StreamingEnabled = streaming
            };

            if (chatOptions is null)
            {
                return result;
            }

            result.Instructions = chatOptions.Instructions;
            result.StoredOutputEnabled = false;
            result.Temperature = chatOptions.Temperature;
            result.TopP = chatOptions.TopP;
            result.MaxOutputTokenCount = chatOptions.MaxOutputTokens;
            result.TextOptions = ToOpenAITextOptions(chatOptions);
            result.ReasoningOptions = ToOpenAIReasoningOptions(reasoning);

            if (chatOptions.Tools is not null && chatOptions.Tools.Count > 0)
            {
                foreach (AITool tool in chatOptions.Tools)
                {
                    if (tool is AIFunctionDeclaration function)
                    {
                        result.Tools.Add(ToOpenAITool(function));
                        continue;
                    }

                    if (tool is HostedWebSearchTool webSearch)
                    {
                        // TODO: add user location
                        WebSearchTool webSearchTool = ResponseTool.CreateWebSearchTool();
                        webSearchTool.UserLocation = WebSearchToolLocation.CreateApproximateLocation(country: "US", city: "North Bend", region: "Washington");
                        result.Tools.Add(webSearchTool);
                    }

                    if (tool is HostedFileSearchTool fileSearch)
                    {
                        List<string> vectorStoreIds = [];
                        if (fileSearch.Inputs is not null)
                        {
                            foreach (AIContent input in fileSearch.Inputs)
                            {
                                if (input is HostedVectorStoreContent hostedVectorStore)
                                {
                                    vectorStoreIds.Add(hostedVectorStore.VectorStoreId);
                                }
                            }
                        }

                        if (vectorStoreIds.Count == 0)
                        {
                            throw new ArgumentException("Hosted file search tool must contain one or more hosted vector store ids.", nameof(chatOptions));
                        }

                        result.Tools.Add(ResponseTool.CreateFileSearchTool(vectorStoreIds));
                    }
                }

                result.ToolChoice = ToOpenAIToolChoice(chatOptions.ToolMode);
            }

            return result;
        }

        #endregion

        /// <summary>
        /// Converts a collection of <see cref="ChatMessage"/> objects to OpenAI <see cref="ResponseItem"/> objects.
        /// </summary>
        /// <param name="messages">The chat messages to convert.</param>
        /// <returns>A list of OpenAI response items.</returns>
        private static List<ResponseItem> ToOpenAIResponses(IEnumerable<ChatMessage> messages)
        {
            List<ResponseItem> responseItems = [];

            foreach (ChatMessage message in messages)
            {
                List<ResponseContentPart> parts = ToResponseContent(message);

                if (message.Role == ChatRole.System || message.Role == ChatRoles.Developer)
                {
                    if (parts.Count > 0)
                    {
                        responseItems.Add(ResponseItem.CreateSystemMessageItem(parts));
                    }
                }
                else if (message.Role == ChatRole.User)
                {
                    if (parts.Count > 0)
                    {
                        responseItems.Add(ResponseItem.CreateUserMessageItem(parts));
                    }
                }
                else if (message.Role == ChatRole.Assistant)
                {
                    if (parts.Count > 0)
                    {
                        responseItems.Add(ResponseItem.CreateAssistantMessageItem(parts));
                    }

                    responseItems.AddRange(ToResponseItems(message.Contents));
                }
                else if (message.Role == ChatRole.Tool)
                {
                    responseItems.AddRange(ToResponseItems(message.Contents));
                }
            }

            return responseItems;
        }

        /// <summary>
        /// Converts tool-related <see cref="AIContent"/> items to OpenAI <see cref="ResponseItem"/> objects.
        /// </summary>
        /// <param name="aiContents">The AI content items to convert.</param>
        /// <returns>A list of OpenAI response items created from the supplied content.</returns>
        private static List<ResponseItem> ToResponseItems(IList<AIContent> aiContents)
        {
            List<ResponseItem> result = new List<ResponseItem>();

            foreach (AIContent content in aiContents)
            {
                // Diagnostics remain in returned history but cannot be replayed as native calls.
                if (IsNonReplayableDiagnostic(content))
                {
                    continue;
                }

                // Canonical results are authoritative even when callers supply an old SDK output.
                // Regenerate without caching so subsequent result changes reach the next request.
                if (content is FunctionResultContent functionResult)
                {
                    result.Add(ResponseItem.CreateFunctionCallOutputItem(
                        functionResult.CallId, ToolResultRenderer.Render(functionResult, "OpenAI Responses")));
                    continue;
                }

                if (content.RawRepresentation is ResponseItem item)
                {
                    result.Add(item);
                    continue;
                }

                switch (content)
                {
                    case FunctionCallContent fcc:
                        FunctionCallResponseItem call = ResponseItem.CreateFunctionCallItem(
                            fcc.CallId,
                            fcc.Name,
                            BinaryData.FromString(JsonUtil.ArgumentsToJson(fcc.Arguments)));
                        content.RawRepresentation = call;
                        result.Add(call);
                        break;
                }
            }

            return result;
        }

        /// <summary>
        /// Determines whether diagnostic content describes an unusable call or search that cannot be replayed.
        /// </summary>
        private static bool IsNonReplayableDiagnostic(AIContent content)
            => content is ErrorContent { ErrorCode: IncompleteFunctionCallErrorCode or
                FailedHostedSearchErrorCode or IncompleteHostedSearchErrorCode };

        /// <summary>
        /// Converts a <see cref="ChatMessage"/> to a list of OpenAI <see cref="ResponseContentPart"/> objects.
        /// </summary>
        /// <param name="message">The chat message to convert.</param>
        /// <returns>A list of OpenAI response content parts.</returns>
        private static List<ResponseContentPart> ToResponseContent(ChatMessage message)
        {
            List<ResponseContentPart> parts = new List<ResponseContentPart>();

            foreach (AIContent content in message.Contents)
            {
                if (IsNonReplayableDiagnostic(content)) continue;

                if (content.RawRepresentation is ResponseContentPart rawRepresentation)
                {
                    parts.Add(rawRepresentation);
                    continue;
                }

                ResponseContentPart? raw;

                switch (content)
                {
                    case TextContent tc:
                        string text = tc.Text;
                        if (message.Role == ChatRole.Assistant)
                        {
                            // Citation coordinates refer to the unchanged text, including trailing whitespace.
                            bool hasAnnotations = tc.Annotations is { Count: > 0 };
                            if (!hasAnnotations) text = text.TrimEnd();
                            List<ResponseMessageAnnotation> annotations = ToResponseMessageAnnotations(tc.Annotations, text);
                            if (!string.IsNullOrWhiteSpace(text) || annotations.Count > 0)
                            {
                                raw = ResponseContentPart.CreateOutputTextPart(text, annotations);
                                content.RawRepresentation = raw;
                                parts.Add(raw);
                            }
                        }
                        else if (!string.IsNullOrWhiteSpace(text))
                        {
                            raw = ResponseContentPart.CreateInputTextPart(text);
                            content.RawRepresentation = raw;
                            parts.Add(raw);
                        }
                        break;

                    case DataContent dc when dc.HasTopLevelMediaType("image"):
                        raw = ResponseContentPart.CreateInputImagePart(new Uri(dc.Uri));
                        content.RawRepresentation = raw;
                        parts.Add(raw);
                        break;

                    case DataContent dc when string.Equals(dc.MediaType, "application/pdf", StringComparison.OrdinalIgnoreCase):
                        raw = ResponseContentPart.CreateInputFilePart(
                            BinaryData.FromBytes(dc.Data),
                            dc.MediaType,
                            dc.Name);
                        content.RawRepresentation = raw;
                        parts.Add(raw);
                        break;

                    case DataContent dc when dc.HasTopLevelMediaType("text"):
                        raw = ResponseContentPart.CreateInputTextPart(
                            WebUtility.HtmlDecode(
                                Encoding.UTF8.GetString(dc.Data.Span)));
                        content.RawRepresentation = raw;
                        parts.Add(raw);
                        break;

                    case DataContent dc:
                        MimeType? mimeType = MimeType.Parse(dc.MediaType);
                        if (mimeType is not null && mimeType.TypeFlags.HasFlag(TypeFlags.Binary))
                        {
                            raw = ResponseContentPart.CreateInputFilePart(
                                BinaryData.FromBytes(dc.Data),
                                dc.MediaType,
                                dc.Name);
                            content.RawRepresentation = raw;
                            parts.Add(raw);
                        }

                        break;
                }
            }

            return parts;
        }

        /// <summary>
        /// Converts a list of AI annotations to a list of OpenAI response message annotations.
        /// </summary>
        /// <param name="annotations">The AI annotations to convert in their original order, including duplicates.</param>
        /// <param name="text">The unchanged text used to validate caller-supplied spans.</param>
        /// <returns>A list of OpenAI response message annotations.</returns>
        /// <remarks>
        /// Native annotations take precedence. Generic URL citations require a title and complete nonempty
        /// spans within the text; each usable span becomes one annotation. Generic file citations require
        /// a file ID, filename/title and nonnegative integer <c>openai.responses.annotation_index</c>.
        /// The explicit <c>openai.responses.citation_type</c> value <c>file_path</c> reconstructs a path
        /// using its file ID and index. Insufficient metadata is omitted without inventing values.
        /// </remarks>
        private static List<ResponseMessageAnnotation> ToResponseMessageAnnotations(IList<AIAnnotation>? annotations, string text)
        {
            List<ResponseMessageAnnotation> result = new List<ResponseMessageAnnotation>();

            if (annotations is not null)
            {
                foreach (AIAnnotation annotation in annotations)
                {
                    if (annotation.RawRepresentation is ResponseMessageAnnotation native)
                    {
                        result.Add(native);
                        continue;
                    }

                    if (annotation is CitationAnnotation citation)
                    {
                        if (citation.Url is not null && !string.IsNullOrEmpty(citation.Title))
                        {
                            foreach (AnnotatedRegion region in citation.AnnotatedRegions ?? [])
                            {
                                if (region is TextSpanAnnotatedRegion { StartIndex: int start, EndIndex: int end } &&
                                    start >= 0 && end > start && end <= text.Length)
                                {
                                    result.Add(new UriCitationMessageAnnotation(citation.Url, start, end, citation.Title));
                                }
                            }
                        }
                        else if (citation.Url is null && !string.IsNullOrEmpty(citation.FileId) &&
                            citation.AdditionalProperties?.TryGetValue("openai.responses.annotation_index", out object? value) == true &&
                            value is int index && index >= 0)
                        {
                            if (citation.AdditionalProperties.TryGetValue("openai.responses.citation_type", out object? subtype) &&
                                subtype is "file_path")
                            {
                                result.Add(new FilePathMessageAnnotation(citation.FileId, index));
                            }
                            else if (!string.IsNullOrEmpty(citation.Title))
                            {
                                result.Add(new FileCitationMessageAnnotation(citation.FileId, index, citation.Title));
                            }
                        }
                    }
                }
            }

            return result;
        }

        /// <summary>
        /// Converts chat options to OpenAI reasoning options based on the model's reasoning capabilities.
        /// </summary>
        /// <param name="reasoning">The validated, effective reasoning controls.</param>
        /// <returns>OpenAI reasoning options, or null for provider defaults.</returns>
        private static ResponseReasoningOptions? ToOpenAIReasoningOptions(ReasoningSelection reasoning)
        {
            ResponseReasoningEffortLevel? effortLevel = reasoning.Override switch
            {
                "minimal" => ResponseReasoningEffortLevel.Minimal,
                "max" => ResponseReasoningEffortLevel.Max,
                _ => reasoning.Effort switch
                {
                    ReasoningEffort.None => ResponseReasoningEffortLevel.None,
                    ReasoningEffort.Low => ResponseReasoningEffortLevel.Low,
                    ReasoningEffort.Medium => ResponseReasoningEffortLevel.Medium,
                    ReasoningEffort.High => ResponseReasoningEffortLevel.High,
                    ReasoningEffort.ExtraHigh => ResponseReasoningEffortLevel.ExtraHigh,
                    _ => (ResponseReasoningEffortLevel?)null
                }
            };

            ResponseReasoningSummaryVerbosity? summaryVerbosity = reasoning.Output switch
            {
                ReasoningOutput.Full => ResponseReasoningSummaryVerbosity.Detailed,
                ReasoningOutput.Summary => ResponseReasoningSummaryVerbosity.Concise,
                _ => (ResponseReasoningSummaryVerbosity?)null
            };

            return effortLevel is null && summaryVerbosity is null ? null : new ResponseReasoningOptions
            {
                ReasoningEffortLevel = effortLevel,
                ReasoningSummaryVerbosity = summaryVerbosity
            };
        }

        /// <summary>
        /// Converts an <see cref="AIFunctionDeclaration"/> to an OpenAI <see cref="ResponseTool"/>.
        /// </summary>
        /// <param name="function">The AI function to convert.</param>
        /// <returns>An OpenAI function tool.</returns>
        private static ResponseTool ToOpenAITool(AIFunctionDeclaration function)
        {
            bool strictSchema = false;
            if (function.AdditionalProperties.TryGetValue("Strict", out object? obj) && obj is bool value)
            {
                strictSchema = value;
            }

            return ResponseTool.CreateFunctionTool(
                function.Name,
                BinaryData.FromObjectAsJson(NormalizeOpenAIFunctionSchema(function.JsonSchema)),
                strictSchema,
                function.Description);
        }

        /// <summary>
        /// Normalizes a function schema for OpenAI-compatible parameter validation.
        /// </summary>
        /// <param name="schema">The function schema.</param>
        /// <returns>The normalized schema.</returns>
        private static JsonElement NormalizeOpenAIFunctionSchema(JsonElement schema)
        {
            if (schema.ValueKind != JsonValueKind.Object)
            {
                return schema.Clone();
            }

            Dictionary<string, JsonElement> schemaProperties = new(JsonUtil.ToInputProperties(schema));
            if (schemaProperties.ContainsKey("properties") || !IsObjectSchema(schemaProperties))
            {
                return JsonUtil.ToJsonSchemaElement(schemaProperties.ToDictionary(x => x.Key, x => (object?)x.Value));
            }

            schemaProperties["properties"] = JsonSerializer.SerializeToElement(new Dictionary<string, object?>());
            return JsonUtil.ToJsonSchemaElement(schemaProperties.ToDictionary(x => x.Key, x => (object?)x.Value));
        }

        /// <summary>
        /// Determines whether the schema represents a JSON object.
        /// </summary>
        /// <param name="schemaProperties">Top-level schema properties.</param>
        /// <returns><see langword="true"/> if the schema type includes object; otherwise, <see langword="false"/>.</returns>
        private static bool IsObjectSchema(IReadOnlyDictionary<string, JsonElement> schemaProperties)
        {
            if (!schemaProperties.TryGetValue("type", out JsonElement type))
            {
                return false;
            }

            if (type.ValueKind == JsonValueKind.String)
            {
                return string.Equals(type.GetString(), "object", StringComparison.Ordinal);
            }

            if (type.ValueKind == JsonValueKind.Array)
            {
                return type.EnumerateArray()
                    .Any(item => item.ValueKind == JsonValueKind.String &&
                                 string.Equals(item.GetString(), "object", StringComparison.Ordinal));
            }

            return false;
        }

        /// <summary>
        /// Converts a <see cref="ChatToolMode"/> to an OpenAI <see cref="ResponseToolChoice"/>.
        /// </summary>
        /// <param name="toolMode">The tool mode to convert.</param>
        /// <returns>The OpenAI tool choice, or null if tool mode is null.</returns>
        /// <exception cref="NotSupportedException">Thrown when the tool mode is not supported.</exception>
        private static ResponseToolChoice? ToOpenAIToolChoice(ChatToolMode? toolMode)
        {
            if (toolMode is null)
            {
                return null;
            }

            if (toolMode.Equals(ChatToolMode.None))
            {
                return ResponseToolChoice.CreateNoneChoice();
            }

            if (toolMode.Equals(ChatToolMode.Auto))
            {
                return ResponseToolChoice.CreateAutoChoice();
            }

            if (toolMode.Equals(ChatToolMode.RequireAny))
            {
                return ResponseToolChoice.CreateRequiredChoice();
            }

            if (toolMode is RequiredChatToolMode requiredChatTool)
            {
                return ResponseToolChoice.CreateFunctionChoice(requiredChatTool.RequiredFunctionName);
            }

            throw new NotSupportedException($"Unsupported tool mode: {toolMode.GetType().Name}.");
        }

        /// <summary>
        /// Converts chat options to OpenAI text options including response format configuration.
        /// </summary>
        /// <param name="chatOptions">The chat options to convert.</param>
        /// <returns>OpenAI text options with configured response format.</returns>
        private static ResponseTextOptions ToOpenAITextOptions(ChatOptions? chatOptions)
        {
            ResponseTextFormat? responseTextFormat = null;

            if (chatOptions?.ResponseFormat is ChatResponseFormatJson format)
            {
                if (format.Schema is not null && format.SchemaName is not null)
                {
                    responseTextFormat = ResponseTextFormat.CreateJsonSchemaFormat(
                        format.SchemaName,
                        BinaryData.FromObjectAsJson(format.Schema),
                        format.SchemaDescription);
                }
                else
                {
                    responseTextFormat = ResponseTextFormat.CreateJsonObjectFormat();
                }
            }

            responseTextFormat ??= ResponseTextFormat.CreateTextFormat();
            return new ResponseTextOptions { TextFormat = responseTextFormat };
        }

        /// <summary>
        /// Converts an OpenAI <see cref="ResponseMessageAnnotation"/> to an <see cref="AIAnnotation"/>.
        /// </summary>
        /// <param name="annotation">The response message annotation to convert.</param>
        /// <returns>An AI annotation.</returns>
        private static AIAnnotation ToAIAnnotation(ResponseMessageAnnotation annotation)
        {
            if (annotation is UriCitationMessageAnnotation uriCitation)
            {
                return new CitationAnnotation
                {
                    Url = uriCitation.Uri,
                    Title = uriCitation.Title,
                    AnnotatedRegions = [new TextSpanAnnotatedRegion { StartIndex = uriCitation.StartIndex, EndIndex = uriCitation.EndIndex }],
                    RawRepresentation = annotation
                };
            }

            if (annotation is FileCitationMessageAnnotation fileCitation)
            {
                return new CitationAnnotation
                {
                    FileId = fileCitation.FileId,
                    Title = fileCitation.Filename,
                    RawRepresentation = annotation,
                    AdditionalProperties = new()
                    {
                        ["openai.responses.annotation_index"] = fileCitation.Index,
                        ["openai.responses.citation_type"] = "file_citation"
                    }
                };
            }

            if (annotation is FilePathMessageAnnotation filePath)
            {
                return new CitationAnnotation
                {
                    FileId = filePath.FileId,
                    RawRepresentation = annotation,
                    AdditionalProperties = new()
                    {
                        ["openai.responses.annotation_index"] = filePath.Index,
                        ["openai.responses.citation_type"] = "file_path"
                    }
                };
            }

            throw new NotSupportedException($"Unexpected annotation type: {annotation.GetType().Name}.");
        }
    }
}
