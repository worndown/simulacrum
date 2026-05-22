using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using OpenAI.Responses;
using Simulacrum.AI.Utilities;
using ChatFinishReason = Microsoft.Extensions.AI.ChatFinishReason;
using ChatMessage = Microsoft.Extensions.AI.ChatMessage;

namespace Simulacrum.AI.Providers.Common
{
    /// <summary>
    /// Converts between Microsoft.Extensions.AI types and OpenAI SDK types.
    /// </summary>
    internal static class OpenAIConverter
    {
        #region OpenAI to Microsoft.Extensions.AI conversion

        public static void AddResponseContent(MessageResponseItem responseItem, IList<AIContent> contents)
        {
            foreach (ResponseContentPart part in responseItem.Content)
            {
                if (part.Kind == ResponseContentPartKind.OutputText)
                {
                    // TODO: set additional property indicating input?
                    TextContent textContent = new TextContent(part.Text);

                    if (part.OutputTextAnnotations is not null)
                    {
                        textContent.Annotations = new List<AIAnnotation>();
                        foreach (ResponseMessageAnnotation annotation in part.OutputTextAnnotations)
                        {
                            textContent.Annotations.Add(ToAIAnnotation(annotation));
                        }
                    }

                    contents.Add(textContent);
                }
                else if (part.Kind == ResponseContentPartKind.InputText)
                {
                    // TODO: set additional property indicating output?
                    TextContent textContent = new TextContent(part.Text);
                    contents.Add(textContent);
                }
                else
                {
                    throw new NotSupportedException($"Content part '{part.GetType().Name}' not supported.");
                }
            }
        }

        public static void AddReasoningContent(ReasoningResponseItem reasoningResponseItem, IList<AIContent> contents)
        {
            if (reasoningResponseItem.SummaryParts.Count == 1)
            {
                contents.Add(new TextReasoningContent(reasoningResponseItem.GetSummaryText()));
            }
            else
            {
                foreach (ReasoningSummaryPart part in reasoningResponseItem.SummaryParts)
                {
                    if (part is ReasoningSummaryTextPart textPart)
                    {
                        contents.Add(new TextReasoningContent(textPart.Text));
                    }
                    else
                    {
                        throw new NotSupportedException($"Reasoning part '{part.GetType().Name}' not supported.");
                    }
                }
            }
        }

        /// <summary>
        /// Converts an OpenAI <see cref="MessageResponseItem"/> to a <see cref="ChatResponseUpdate"/>.
        /// </summary>
        /// <param name="item">The message response item to convert.</param>
        /// <param name="modelId">The model id.</param>
        /// <param name="responseId">The response id.</param>
        /// <returns>A chat response update with the specified update type.</returns>
        public static ChatResponseUpdate ToChatResponseUpdate(MessageResponseItem item, string? modelId, string? responseId)
        {
            List<AIContent> content = ToAIContent(item);
           return new ChatResponseUpdate(ChatRole.Assistant, content)
            {
                CreatedAt = DateTimeOffset.UtcNow,
                ModelId = modelId,
                ResponseId = responseId
            };
        }

        /// <summary>
        ///  Converts an OpenAI <see cref="StreamingResponseOutputTextDeltaUpdate"/> to a <see cref="ChatResponseUpdate"/>.
        /// </summary>
        /// <param name="update">The streaming response output text delta update.</param>
        /// <param name="modelId">The model id.</param>
        /// <param name="responseId">The message id.</param>
        /// <returns>A ChatResponseUpdate with the text delta.</returns>
        public static ChatResponseUpdate ToChatResponseUpdate(StreamingResponseOutputTextDeltaUpdate update, string? modelId, string? responseId)
        {
            return new ChatResponseUpdate(ChatRole.Assistant, update.Delta)
            {
                CreatedAt = DateTimeOffset.UtcNow,
                ModelId = modelId,
                ResponseId = responseId
            };
        }

        /// <summary>
        /// Converts an OpenAI <see cref="StreamingResponseCompletedUpdate"/> to a final <see cref="ChatResponseUpdate"/>.
        /// </summary>
        /// <param name="update">The streaming response completed update.</param>
        /// <param name="functionCallContent">Optional function call content if caller needs to handle it.</param>
        /// <returns>A ChatResponseUpdate with final information.</returns>
        public static ChatResponseUpdate ToChatResponseUpdate(StreamingResponseCompletedUpdate update, AIContent? functionCallContent)
        {
            ChatRole chatRole = ChatRole.Assistant;
            ChatFinishReason? finishReason = null;
            List<AIContent> contents = new List<AIContent>();

            if (functionCallContent is not null)
            {
                contents.Add(functionCallContent);
                finishReason = ChatFinishReason.ToolCalls;
                chatRole = ChatRole.Tool;
            }

            contents.Add(
                new UsageContent
                {
                    Details = ToUsageDetails(update.Response.Usage)
                });

            return new ChatResponseUpdate
            {
                Role = chatRole,
                FinishReason = finishReason ?? ToChatFinishReason(update.Response.Status),
                Contents = contents,
                CreatedAt = DateTimeOffset.UtcNow,
                ModelId = update.Response.Model,
                ResponseId = update.Response.Id,
                AdditionalProperties = new AdditionalPropertiesDictionary(),
            };
        }

        /// <summary>
        /// Converts an OpenAI <see cref="StreamingResponseReasoningSummaryTextDeltaUpdate"/> to a <see cref="ChatResponseUpdate"/>.
        /// </summary>
        /// <param name="reasoningUpdate">The streaming response reasoning delta update.</param>
        /// <param name="modelId">The model id.</param>
        /// <param name="responseId">The response id.</param>
        /// <returns>A ChatResponseUpdate with the reasoning delta update.</returns>
        public static ChatResponseUpdate ToChatResponseUpdate(StreamingResponseReasoningSummaryTextDeltaUpdate reasoningUpdate, string? modelId, string? responseId)
        {
            return CreateReasoningResponseUpdate(reasoningUpdate.Delta, modelId, responseId);
        }

        /// <summary>
        /// Converts an OpenAI <see cref="ResponseStatus"/> to a <see cref="ChatFinishReason"/>.
        /// </summary>
        /// <param name="responseStatus">The response status to convert.</param>
        /// <returns>The corresponding chat finish reason.</returns>
        public static ChatFinishReason ToChatFinishReason(ResponseStatus? responseStatus)
        {
            if (responseStatus is ResponseStatus.Incomplete)
            {
                return ChatFinishReason.Length;
            }

            return ChatFinishReason.Stop;
        }

        /// <summary>
        /// Converts an OpenAI <see cref="ResponseTokenUsage"/> to <see cref="UsageDetails"/>.
        /// </summary>
        /// <param name="usage">The OpenAI response token usage to convert.</param>
        /// <returns>A <see cref="UsageDetails"/> object representing the token usage.</returns>
        public static UsageDetails ToUsageDetails(ResponseTokenUsage usage)
        {
            return new UsageDetails
            {
                InputTokenCount = usage.InputTokenCount,
                OutputTokenCount = usage.OutputTokenCount,
                TotalTokenCount = usage.InputTokenCount + usage.OutputTokenCount,
                CachedInputTokenCount = usage.InputTokenDetails.CachedTokenCount,
                ReasoningTokenCount = usage.OutputTokenDetails.ReasoningTokenCount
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
            result.ReasoningOptions = ToOpenAIReasoningOptions(chatOptions, modelInfo);

            if (chatOptions.Tools is not null && chatOptions.Tools.Count > 0)
            {
                // TODO: why it is here? we overwrite it below
                result.ToolChoice = ResponseToolChoice.CreateWebSearchChoice();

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

        private static List<ResponseItem> ToResponseItems(IList<AIContent> aiContents)
        {
            List<ResponseItem> result = new List<ResponseItem>();

            foreach (AIContent content in aiContents)
            {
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

                    case FunctionResultContent { Result: not null } frc:
                        FunctionCallOutputResponseItem output = ResponseItem.CreateFunctionCallOutputItem(frc.CallId, frc.Result.ToString());
                        content.RawRepresentation = output;
                        result.Add(output);
                        break;
                }
            }

            return result;
        }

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
                            text = text.TrimEnd();
                            List<ResponseMessageAnnotation> annotations = ToResponseMessageAnnotations(tc.Annotations);
                            if (!string.IsNullOrWhiteSpace(text))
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
        /// <param name="annotations">The AI annotations to convert.</param>
        /// <returns>A list of OpenAI response message annotations.</returns>
        private static List<ResponseMessageAnnotation> ToResponseMessageAnnotations(IList<AIAnnotation>? annotations)
        {
            List<ResponseMessageAnnotation> result = new List<ResponseMessageAnnotation>();

            if (annotations is not null)
            {
                foreach (AIAnnotation annotation in annotations)
                {
                    // TODO: better conversion needed
                    if (annotation is CitationAnnotation citation)
                    {
                        if (citation.Url is not null)
                        {
                            result.Add(new UriCitationMessageAnnotation(citation.Url, 1, 2, citation.Title));
                        }
                        else if (citation.FileId is not null)
                        {
                            // TODO: is citation.Title is file name?
                            result.Add(new FileCitationMessageAnnotation(citation.FileId, 1, citation.Title));
                        }
                    }
                }
            }

            return result;
        }

        /// <summary>
        /// Converts an OpenAI <see cref="ReasoningResponseItem"/> to a list of <see cref="AIContent"/>.
        /// </summary>
        /// <param name="source">The reasoning response item to convert.</param>
        /// <returns>A list of AI content containing reasoning text.</returns>
        /// <exception cref="NotSupportedException">Thrown when reasoning part type is not supported.</exception>
        private static List<AIContent> ToReasoningContent(ReasoningResponseItem source)
        {
            List<AIContent> content = [];

            if (source.SummaryParts.Count == 1)
            {
                content.Add(new TextReasoningContent(source.GetSummaryText()));
            }
            else
            {
                foreach (ReasoningSummaryPart part in source.SummaryParts)
                {
                    if (part is ReasoningSummaryTextPart textPart)
                    {
                        content.Add(new TextReasoningContent(textPart.Text));
                    }
                    else
                    {
                        throw new NotSupportedException($"Reasoning part '{part.GetType().Name}' not supported.");
                    }
                }
            }

            if (content.Count == 0)
            {
                content.Add(new TextReasoningContent(string.Empty));
            }

            return content;
        }

        /// <summary>
        /// Converts an OpenAI <see cref="MessageResponseItem"/> to a list of <see cref="AIContent"/>.
        /// </summary>
        /// <param name="source">The message response item to convert.</param>
        /// <returns>A list of AI content extracted from the message response item.</returns>
        /// <exception cref="NotSupportedException">Thrown when content part type is not supported.</exception>
        private static List<AIContent> ToAIContent(MessageResponseItem source)
        {
            List<AIContent> content = [];
            foreach (ResponseContentPart part in source.Content)
            {
                if (part.Kind == ResponseContentPartKind.OutputText)
                {
                    // TODO: set additional property indicating input?
                    TextContent textContent = new TextContent(part.Text);
                    content.Add(textContent);
                }
                else if (part.Kind == ResponseContentPartKind.InputText)
                {
                    // TODO: set additional property indicating output?
                    TextContent textContent = new TextContent(part.Text);
                    content.Add(textContent);
                }
                else if (part.Kind == ResponseContentPartKind.Refusal)
                {
                    ErrorContent errorContent = new ErrorContent(part.Refusal);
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
        /// Creates a <see cref="ChatResponseUpdate"/> object.
        /// </summary>
        /// <param name="text">Text to be included with the update.</param>
        /// <param name="modelId">The model id.</param>
        /// <param name="responseId">The response id.</param>
        /// <returns>A ChatResponseUpdate object.</returns>
        private static ChatResponseUpdate CreateReasoningResponseUpdate(string text, string? modelId, string? responseId)
        {
            return new ChatResponseUpdate(
                ChatRole.Assistant,
                new List<AIContent>
                {
                    new TextReasoningContent(text)
                })
            {
                CreatedAt = DateTimeOffset.UtcNow,
                ModelId = modelId,
                ResponseId = responseId,
                IsReasoning = true
            };
        }

        /// <summary>
        /// Converts chat options to OpenAI reasoning options based on the model's reasoning capabilities.
        /// </summary>
        /// <param name="chatOptions">The chat options containing reasoning budget.</param>
        /// <param name="modelInfo">The model information to determine if reasoning is supported.</param>
        /// <returns>OpenAI reasoning options, or null if not applicable.</returns>
        private static ResponseReasoningOptions? ToOpenAIReasoningOptions(ChatOptions chatOptions, IModelInfo modelInfo)
        {
            ReasoningEffort? reasoningEffort = chatOptions.Reasoning?.Effort;

            if (!modelInfo.Reasoning.IsSupported ||
                modelInfo.Reasoning.Strategy != ReasoningStrategy.EffortLevel ||
                reasoningEffort is null)
            {
                return null;
            }

            ReasoningEffort effectiveBudget = reasoningEffort.Value;

            // Clamp to supported budgets if the requested one isn't available.
            // None is handled specially via CanDisable below, so only clamp non-None values here.
            // For models that can't disable (CanDisable=false) and don't list None in SupportedEfforts,
            // fall back to DefaultEffort.
            if (modelInfo.Reasoning.SupportedEfforts is { } supported)
            {
                if (effectiveBudget == ReasoningEffort.None && !modelInfo.Reasoning.CanDisable && !supported.Contains(ReasoningEffort.None))
                {
                    effectiveBudget = modelInfo.Reasoning.DefaultEffort;
                }
                else if (effectiveBudget != ReasoningEffort.None && !supported.Contains(effectiveBudget))
                {
                    effectiveBudget = modelInfo.Reasoning.DefaultEffort;
                }
            }

            ResponseReasoningEffortLevel effortLevel = effectiveBudget switch
            {
                ReasoningEffort.None when modelInfo.Reasoning.CanDisable => ResponseReasoningEffortLevel.None,
                ReasoningEffort.None => ResponseReasoningEffortLevel.Minimal,
                ReasoningEffort.Low => ResponseReasoningEffortLevel.Low,
                ReasoningEffort.Medium => ResponseReasoningEffortLevel.Medium,
                ReasoningEffort.High or ReasoningEffort.ExtraHigh => ResponseReasoningEffortLevel.High,
                _ => ResponseReasoningEffortLevel.Medium,
            };

            return new ResponseReasoningOptions
            {
                ReasoningEffortLevel = effortLevel,
                ReasoningSummaryVerbosity = ResponseReasoningSummaryVerbosity.Auto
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
                // Hosted web search tool
                return new CitationAnnotation
                {
                    Url = uriCitation.Uri,
                    Title = uriCitation.Title
                };
            }

            if (annotation is FileCitationMessageAnnotation fileCitation)
            {
                // Hosted vector store file citation
                return new CitationAnnotation
                {
                    FileId = fileCitation.FileId,
                };
            }

            if (annotation is FilePathMessageAnnotation filePath)
            {
                return new CitationAnnotation
                {
                    FileId = filePath.FileId
                };
            }

            throw new NotSupportedException($"Unexpected annotation type: {annotation.GetType().Name}.");
        }
    }
}
