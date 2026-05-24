using System.Text;
using System.Text.Json;
using Anthropic.Core;
using Anthropic.Models.Messages;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Utilities;
using Type = Anthropic.Models.Messages.Type;

namespace Simulacrum.AI.Providers
{
    /// <summary>
    /// Converts between Microsoft.Extensions.AI types and Anthropic SDK types.
    /// </summary>
    internal static class AnthropicConverter
    {
        private static readonly IReadOnlyDictionary<ReasoningEffort, float> TokenBudgetFractions =
            new Dictionary<ReasoningEffort, float>
            {
                { ReasoningEffort.High, 0.8f },
                { ReasoningEffort.Medium, 0.6f },
                { ReasoningEffort.Low, 0.3f },
            };

        /// <summary>
        /// Adds message to conversation history.
        /// </summary>
        /// <param name="parameters">Completion parameters.</param>
        /// <param name="message">Message to add.</param>
        public static void AddMessage(ref MessageCreateParams parameters, MessageParam message)
        {
            // MessageCreateParams is immutable, and in order to add message, we need to recreate it.
            List<MessageParam> messages = parameters.Messages.ToList();
            messages.Add(message);

            MessageCreateParams clone = new MessageCreateParams
            {
                Model = parameters.Model,
                MaxTokens = parameters.MaxTokens,
                Messages = messages,
                Thinking = parameters.Thinking,
                TopP = parameters.TopP,
                TopK = parameters.TopK,
                Temperature = parameters.Temperature,
                Tools = parameters.Tools,
                ToolChoice = parameters.ToolChoice,
            };

            parameters = clone;
        }

        /// <summary>
        /// Converts chat messages and options to Anthropic API parameters.
        /// </summary>
        /// <param name="messages">The collection of chat messages to convert.</param>
        /// <param name="modelInfo">Information about the model being used.</param>
        /// <param name="options">Optional chat configuration options.</param>
        /// <returns>A <see cref="MessageCreateParams"/> object configured for the Anthropic API.</returns>
        public static MessageCreateParams ToMessageCreateParams(IEnumerable<ChatMessage> messages, IModelInfo modelInfo, ChatOptions? options)
        {
            (List<MessageParam> messageParams, MessageCreateParamsSystem? system) = ToMessageParams(messages, options);

            Model model = ToModel(modelInfo.Id);
            ToolChoice toolChoice = ToAnthropicToolChoice(options?.ToolMode);
            long maxTokens = options?.MaxOutputTokens ?? modelInfo.MaxTokens;
            ThinkingConfigParam? thinkingConfig = null;
            Effort? effort = null;
            JsonOutputFormat? format = null;
            OutputConfig? outputConfig = null;
            List<ToolUnion>? tools = null;
            List<string>? stopSequences = null;
            double? temperature = null;
            float? topP = null;
            long? topK = null;

            if (options?.StopSequences is not null && options.StopSequences.Count > 0)
            {
                stopSequences = options.StopSequences.ToList();
            }

            if (options?.Temperature is not null)
            {
                temperature = options.Temperature;
            }

            if (options?.TopP is not null)
            {
                topP = options.TopP;
            }

            if (options?.TopK is not null)
            {
                topK = options.TopK;
            }

            ReasoningEffort? reasoningEffort = options?.Reasoning?.Effort;
            if (modelInfo.Reasoning.IsSupported &&
                reasoningEffort is not null &&
                reasoningEffort != ReasoningEffort.None)
            {
                switch (modelInfo.Reasoning.Strategy)
                {
                    case ReasoningStrategy.Adaptive:
                        effort = ToEffort(reasoningEffort.Value);
                        thinkingConfig = new ThinkingConfigParam(new ThinkingConfigAdaptive());
                        break;

                    case ReasoningStrategy.TokenBudget:
                        if (!TokenBudgetFractions.TryGetValue(reasoningEffort.Value, out float fraction))
                        {
                            fraction = TokenBudgetFractions[modelInfo.Reasoning.DefaultEffort];
                        }

                        long tokenBudget = (long)(fraction * maxTokens);
                        int minBudget = modelInfo.Reasoning.MinTokenBudget;
                        if (tokenBudget < minBudget)
                        {
                            if (maxTokens > minBudget)
                            {
                                tokenBudget = minBudget;
                            }
                            else
                            {
                                throw new ArgumentException("Increase MaxOutputTokens and/or thinking budget.");
                            }
                        }

                        thinkingConfig = new ThinkingConfigParam(new ThinkingConfigEnabled(tokenBudget));
                        break;

                    default:
                        thinkingConfig = new ThinkingConfigParam(new ThinkingConfigDisabled());
                        break;
                }
            }
            else
            {
                // Disable thinking explicitly
                thinkingConfig = new ThinkingConfigParam(new ThinkingConfigDisabled());
            }

            // Tools
            if (options?.Tools is not null && options.Tools.Count > 0)
            {
                tools = new List<ToolUnion>(options.Tools.Count);

                foreach (AITool aiTool in options.Tools)
                {
                    // Function tools
                    if (aiTool is AIFunctionDeclaration function)
                    {
                        Dictionary<string, JsonElement> inputSchemaData = new(JsonUtil.ToInputProperties(function.JsonSchema));
                        inputSchemaData.TryAdd("properties", JsonSerializer.SerializeToElement(new Dictionary<string, object?>()));
                        inputSchemaData.TryAdd("required", JsonSerializer.SerializeToElement(Array.Empty<string>()));
                        InputSchema inputSchema = InputSchema.FromRawUnchecked(inputSchemaData);

                        Tool tool = new Tool
                        {
                            InputSchema = inputSchema,
                            Name = function.Name,
                            Description = function.Description,
                            Type = Type.Custom
                        };

                        tools.Add(new ToolUnion(tool));
                        continue;
                    }

                    // Hosted web search tool
                    if (aiTool is HostedWebSearchTool)
                    {
                        // TODO: add current location
                        WebSearchTool20250305 webSearchTool = new WebSearchTool20250305
                        {
                            MaxUses = 3
                        };

                        tools.Add(new ToolUnion(webSearchTool));
                        continue;
                    }

                    // TODO: hosted file search
                }
            }

            if (options?.ResponseFormat is not null)
            {
                if (options.ResponseFormat == ChatResponseFormat.Json)
                {
                    // TODO: Anthropic doesn't support non-schematized Json output
                    throw new SimulacrumChatException(modelInfo, "Only JSON schema response format is supported.");
                }
                
                if (options.ResponseFormat is ChatResponseFormatJson { Schema: not null } jsonSchema)
                {
                    format = new JsonOutputFormat
                    {
                        Schema = JsonUtil.ToInputProperties(jsonSchema.Schema.Value)
                    };
                }
            }

            if (effort is not null || format is not null)
            {
                outputConfig = new OutputConfig
                {
                    Effort = effort,
                    Format = format
                };
            }

            return new MessageCreateParams
            {
                Messages = messageParams,
                Model = model,
                MaxTokens = maxTokens,
                System = system,
                Temperature = temperature,
                TopP = topP,
                TopK = topK,
                Tools = tools,
                ToolChoice = toolChoice,
                Thinking = thinkingConfig,
                OutputConfig = outputConfig,
                StopSequences = stopSequences
            };
        }

        /// <summary>
        /// Converts a collection of chat messages to Anthropic message parameters.
        /// </summary>
        /// <param name="messages">The chat messages to convert.</param>
        /// <param name="options">The chat options.</param>
        /// <returns>Anthropic message parameters.</returns>
        private static (List<MessageParam> Messages, MessageCreateParamsSystem? System) ToMessageParams(IEnumerable<ChatMessage> messages, ChatOptions? options)
        {
            List<MessageParam> messageList = [];
            List<TextBlockParam>? systemMessageList = null;
            MessageCreateParamsSystem? systemMessage = null;

            foreach (ChatMessage message in messages)
            {
                if (message.Role == ChatRole.System)
                {
                    foreach (AIContent content in message.Contents)
                    {
                        if (content is TextContent tc)
                        {
                            if (tc.RawRepresentation is not TextBlockParam textBlock)
                            {
                                textBlock = new TextBlockParam { Text = tc.Text };
                            }

                            (systemMessageList ??= []).Add(textBlock);
                            content.RawRepresentation = textBlock;
                        }
                    }

                    continue;
                }

                List<ContentBlockParam> contentBlocks = [];

                foreach (AIContent aiContent in message.Contents)
                {
                    if (aiContent.RawRepresentation is ContentBlockParam block)
                    {
                        contentBlocks.Add(block);
                        continue;
                    }

                    switch (aiContent)
                    {
                        case TextContent tc:
                            string text = tc.Text;
                            if (message.Role == ChatRole.Assistant)
                            {
                                text = text.TrimEnd();
                                if (!string.IsNullOrWhiteSpace(text))
                                {
                                    block = new ContentBlockParam(new TextBlockParam { Text = text });
                                    contentBlocks.Add(block);
                                    aiContent.RawRepresentation = block;
                                }
                            }
                            else if (!string.IsNullOrWhiteSpace(text))
                            {
                                block = new ContentBlockParam(new TextBlockParam { Text = text });
                                contentBlocks.Add(block);
                                aiContent.RawRepresentation = block;
                            }
                            break;

                        case TextReasoningContent trc when !string.IsNullOrEmpty(trc.Text):
                            block = new ContentBlockParam(new ThinkingBlockParam
                            {
                                Thinking = trc.Text,
                                Signature = trc.ProtectedData ?? string.Empty,
                            });
                            contentBlocks.Add(block);
                            aiContent.RawRepresentation = block;
                            break;

                        case TextReasoningContent trc when !string.IsNullOrEmpty(trc.ProtectedData):
                            block = new ContentBlockParam(new RedactedThinkingBlockParam
                            {
                                Data = trc.ProtectedData,
                            });
                            contentBlocks.Add(block);
                            aiContent.RawRepresentation = block;
                            break;

                        case DataContent dc when dc.HasTopLevelMediaType("image"):
                            block = new ContentBlockParam(new ImageBlockParam
                            {
                                Source = new ImageBlockParamSource(
                                    new Base64ImageSource
                                    {
                                        Data = dc.Base64Data.ToString(),
                                        MediaType = dc.MediaType
                                    })
                            });
                            contentBlocks.Add(block);
                            aiContent.RawRepresentation = block;
                            break;

                        case DataContent dc when string.Equals(dc.MediaType, "application/pdf", StringComparison.OrdinalIgnoreCase):
                            block = new ContentBlockParam(new DocumentBlockParam
                            {
                                Source = new DocumentBlockParamSource(new Base64PdfSource { Data = dc.Base64Data.ToString() }),
                                Title = dc.Name
                            });
                            contentBlocks.Add(block);
                            aiContent.RawRepresentation = block;
                            break;

                        case DataContent dc when dc.HasTopLevelMediaType("text"):
                            block = new ContentBlockParam(new DocumentBlockParam
                            {
                                Source = new DocumentBlockParamSource(
                                    new PlainTextSource
                                    {
                                        Data = Encoding.UTF8.GetString(Convert.FromBase64String(dc.Base64Data.ToString()))
                                    }),
                                Title = dc.Name
                            });
                            contentBlocks.Add(block);
                            aiContent.RawRepresentation = block;
                            break;

                        case UriContent uc when uc.HasTopLevelMediaType("image"):
                            block = new ContentBlockParam(new ImageBlockParam
                            {
                                Source = new ImageBlockParamSource(new UrlImageSource { Url = uc.Uri.AbsoluteUri })
                            });
                            contentBlocks.Add(block);
                            aiContent.RawRepresentation = block;
                            break;

                        case UriContent uc when string.Equals(uc.MediaType, "application/pdf", StringComparison.OrdinalIgnoreCase):
                            block = new ContentBlockParam(new DocumentBlockParam
                            {
                                Source = new DocumentBlockParamSource(new UrlPdfSource { Url = uc.Uri.AbsoluteUri })
                            });
                            contentBlocks.Add(block);
                            aiContent.RawRepresentation = block;
                            break;

                        case FunctionCallContent fcc:
                            block = new ContentBlockParam(new ToolUseBlockParam
                            {
                                ID = fcc.CallId,
                                Name = fcc.Name,
                                Input = JsonUtil.ToJsonSchemaDictionary(fcc.Arguments)
                            });
                            contentBlocks.Add(block);
                            aiContent.RawRepresentation = block;
                            break;

                        case FunctionResultContent frc:
                            block = new ContentBlockParam(new ToolResultBlockParam
                            {
                                ToolUseID = frc.CallId,
                                IsError = frc.Exception is not null,
                                Content = new ToolResultBlockParamContent(JsonSerializer.Serialize(frc.Result, AIJsonUtilities.DefaultOptions))
                            });
                            contentBlocks.Add(block);
                            aiContent.RawRepresentation = block;
                            break;
                    }
                }

                if (contentBlocks.Count == 0)
                {
                    continue;
                }

                messageList.Add(new MessageParam
                {
                    Role = message.Role == ChatRole.Assistant ? Role.Assistant : Role.User,
                    Content = new MessageParamContent(contentBlocks)
                });
            }

            if (messageList.Count == 0)
            {
                messageList.Add(new MessageParam { Role = Role.User, Content = new MessageParamContent("\u200b") }); // zero-width space
            }

            if (options is not null)
            {
                if (!string.IsNullOrEmpty(options.Instructions))
                {
                    (systemMessageList ??= []).Add(new TextBlockParam { Text = options.Instructions });
                }
            }

            if (systemMessageList is not null && systemMessageList.Count > 0)
            {
                systemMessage = new MessageCreateParamsSystem(systemMessageList);
            }

            return new ValueTuple<List<MessageParam>, MessageCreateParamsSystem?>(messageList, systemMessage);
        }

        /// <summary>
        /// Creates a chat response update with the specified parameters.
        /// </summary>
        /// <param name="thinking">Indicates whether this update represents reasoning content.</param>
        /// <param name="responseId">The message id.</param>
        /// <param name="modelId">The model id.</param>
        /// <returns>A <see cref="ChatResponseUpdate"/> configured with the specified parameters.</returns>
        internal static ChatResponseUpdate ToChatResponseUpdate(bool thinking, string? responseId, string? modelId)
        {
            ChatResponseUpdate update = new ChatResponseUpdate
            {
                Role = ChatRole.Assistant,
                CreatedAt = DateTimeOffset.UtcNow,
                ResponseId = responseId,
                ModelId = modelId,
                IsReasoning = thinking
            };
            return update;
        }

        /// <summary>
        /// Creates a chat response update with the specified parameters.
        /// </summary>
        /// <param name="thinking">Indicates whether this update represents reasoning content.</param>
        /// <param name="text">The text content of the update.</param>
        /// <param name="responseId">The response id.</param>
        /// <param name="modelId">The model id.</param>
        /// <returns>A <see cref="ChatResponseUpdate"/> configured with the specified parameters.</returns>
        internal static ChatResponseUpdate ToChatResponseUpdate(bool thinking, string text, string? responseId, string? modelId)
        {
            AIContent content = thinking ? new TextReasoningContent(text) : new TextContent(text);
            ChatResponseUpdate update = new ChatResponseUpdate(ChatRole.Assistant, [content])
            {
                CreatedAt = DateTimeOffset.UtcNow,
                ResponseId = responseId,
                ModelId = modelId,
                IsReasoning = thinking
            };
            return update;
        }

        /// <summary>
        /// Creates a chat response update with the specified parameters.
        /// </summary>
        /// <param name="textBlock">The text content of the update.</param>
        /// <param name="responseId">The response id.</param>
        /// <param name="modelId">The model id.</param>
        /// <returns>A <see cref="ChatResponseUpdate"/> configured with the specified parameters.</returns>
        internal static ChatResponseUpdate ToChatResponseUpdate(TextBlock textBlock, string? responseId, string? modelId)
        {
            TextContent content = new TextContent(textBlock.Text);

            if (textBlock.Citations is not null && textBlock.Citations.Count > 0)
            {
                content.Annotations = new List<AIAnnotation>(textBlock.Citations.Count);

                foreach (TextCitation citation in textBlock.Citations)
                {
                    content.Annotations.Add(ToAIAnnotation(citation));
                }
            }

            ChatResponseUpdate update = new ChatResponseUpdate(ChatRole.Assistant, [content])
            {
                CreatedAt = DateTimeOffset.UtcNow,
                ResponseId = responseId,
                ModelId = modelId
            };

            return update;
        }

        /// <summary>
        /// Creates a chat response update with the specified parameters.
        /// </summary>
        /// <param name="thinkingBlock">The thinking block.</param>
        /// <param name="responseId">The response id.</param>
        /// <param name="modelId">The model id.</param>
        /// <returns>A <see cref="ChatResponseUpdate"/> configured with the specified parameters.</returns>
        internal static ChatResponseUpdate ToChatResponseUpdate(ThinkingBlock thinkingBlock, string? responseId, string? modelId)
        {
            ChatResponseUpdate update = new ChatResponseUpdate(ChatRole.Assistant, [new TextReasoningContent(thinkingBlock.Thinking)])
            {
                CreatedAt = DateTimeOffset.UtcNow,
                ResponseId = responseId,
                ModelId = modelId,
                IsReasoning = true
            };

            return update;
        }

        /// <summary>
        /// Converts Anthropic usage data to <see cref="UsageDetails"/>.
        /// </summary>
        /// <param name="usage">The usage data to convert.</param>
        /// <returns>A <see cref="UsageDetails"/> object representing the usage data.</returns>
        internal static UsageDetails ToUsageDetails(Usage usage) =>
            ToUsageDetails(usage.InputTokens, usage.OutputTokens, usage.CacheCreationInputTokens, usage.CacheReadInputTokens);

        /// <summary>
        /// Converts Anthropic message delta usage data to <see cref="UsageDetails"/>.
        /// </summary>
        /// <param name="usage">The message delta usage data to convert.</param>
        /// <returns>A <see cref="UsageDetails"/> object representing the message delta usage data.</returns>
        internal static UsageDetails ToUsageDetails(MessageDeltaUsage usage) =>
            ToUsageDetails(usage.InputTokens, usage.OutputTokens, usage.CacheCreationInputTokens, usage.CacheReadInputTokens);

        /// <summary>
        /// Converts Anthropic usage data to <see cref="UsageDetails"/>.
        /// </summary>
        /// <param name="inputTokens">The input token count.</param>
        /// <param name="outputTokens">The output token count.</param>
        /// <param name="cacheCreationInputTokens">The cache creation input token count.</param>
        /// <param name="cacheReadInputTokens">The cache read input token count.</param>
        /// <returns>A <see cref="UsageDetails"/> object representing the usage data.</returns>
        internal static UsageDetails ToUsageDetails(long? inputTokens, long? outputTokens, long? cacheCreationInputTokens, long? cacheReadInputTokens)
        {
            UsageDetails usageDetails = new UsageDetails
            {
                InputTokenCount = inputTokens,
                OutputTokenCount = outputTokens,
                TotalTokenCount = (inputTokens ?? 0) + (outputTokens ?? 0),
            };

            if (cacheCreationInputTokens is not null)
            {
                (usageDetails.AdditionalCounts ??= [])[nameof(Usage.CacheCreationInputTokens)] = cacheCreationInputTokens.Value;
            }

            if (cacheReadInputTokens is not null)
            {
                (usageDetails.AdditionalCounts ??= [])[nameof(Usage.CacheReadInputTokens)] = cacheReadInputTokens.Value;
            }

            return usageDetails;
        }

        /// <summary>
        /// Converts a stop event type string to a <see cref="ChatFinishReason"/>.
        /// </summary>
        /// <param name="stopReason">The stop reason event type string from the streaming response.</param>
        /// <returns>The corresponding <see cref="ChatFinishReason"/> value.</returns>
        internal static ChatFinishReason? ToChatFinishReason(ApiEnum<string, StopReason>? stopReason)
        {
            return stopReason?.Value() switch
            {
                null => null,
                StopReason.EndTurn => ChatFinishReason.Stop,
                StopReason.StopSequence => ChatFinishReason.Stop,
                StopReason.Refusal => ChatFinishReason.ContentFilter,
                StopReason.MaxTokens => ChatFinishReason.Length,
                StopReason.ToolUse => ChatFinishReason.ToolCalls,
                _ => ChatFinishReason.Stop,
            };
        }

        /// <summary>
        /// Converts a text citation to an AI annotation.
        /// </summary>
        /// <param name="citation">The text citation to convert.</param>
        /// <returns>An <see cref="AIAnnotation"/> representing the text citation.</returns>
        internal static AIAnnotation ToAIAnnotation(TextCitation citation)
        {
            CitationAnnotation annotation = new CitationAnnotation
            {
                Title = citation.Title,
                Snippet = citation.CitedText,
                FileId = citation.FileID,
                AnnotatedRegions =
                [
                    new TextSpanAnnotatedRegion
                    {
                        StartIndex = (int?)citation.StartBlockIndex,
                        EndIndex = (int?)citation.EndBlockIndex,

                    }
                ]
            };

            if (citation.Value is CitationsWebSearchResultLocation webCitation)
            {
                annotation.Url = Uri.TryCreate(webCitation.Url, UriKind.Absolute, out Uri? url) ? url : null;
            }

            return annotation;
        }

        /// <summary>
        /// Converts a <see cref="ChatToolMode"/> to an Anthropic <see cref="ToolChoice"/>.
        /// </summary>
        /// <param name="toolMode">The tool mode to convert.</param>
        /// <returns>The corresponding Anthropic tool choice, or <c>null</c> if <paramref name="toolMode"/> is <c>null</c>.</returns>
        /// <exception cref="ArgumentException">Thrown when the tool mode requires a function name but none is provided.</exception>
        /// <exception cref="NotSupportedException">Thrown when the tool mode type is not supported.</exception>
        internal static ToolChoice ToAnthropicToolChoice(ChatToolMode? toolMode)
        {
            if (toolMode is null)
            {
                // Tool choice is a mandatory parameter
                return new ToolChoice(new ToolChoiceNone());
            }

            if (toolMode.Equals(ChatToolMode.None))
            {
                return new ToolChoice(new ToolChoiceNone());
            }

            if (toolMode.Equals(ChatToolMode.Auto))
            {
                return new ToolChoice(new ToolChoiceAuto());
            }

            if (toolMode.Equals(ChatToolMode.RequireAny))
            {
                return new ToolChoice(new ToolChoiceAny());
            }

            if (toolMode is RequiredChatToolMode requiredChatTool)
            {
                if (string.IsNullOrEmpty(requiredChatTool.RequiredFunctionName))
                {
                    throw new ArgumentException("Tool mode is missing required function name.", nameof(toolMode));
                }

                return new ToolChoice(new ToolChoiceTool(requiredChatTool.RequiredFunctionName));
            }

            throw new NotSupportedException($"Unsupported tool mode: {toolMode.GetType().Name}.");
        }

        /// <summary>
        /// Converts an Anthropic <see cref="TextBlock"/> to a <see cref="TextContent"/> object, including any citations.
        /// </summary>
        /// <param name="textBlock">The text block to convert.</param>
        /// <returns>A <see cref="TextContent"/> object with the text and any associated annotations.</returns>
        public static TextContent ToTextContent(TextBlock textBlock)
        {
            List<AIAnnotation>? annotations = null;

            if (textBlock.Citations is not null && textBlock.Citations.Count > 0)
            {
                annotations = new List<AIAnnotation>(textBlock.Citations.Count);
                foreach (TextCitation citation in textBlock.Citations)
                {
                    annotations.Add(ToAIAnnotation(citation));
                }
            }

            return new TextContent(textBlock.Text)
            {
                Annotations = annotations,
                RawRepresentation = new ContentBlockParam(new TextBlockParam { Text = textBlock.Text })
            };
        }

        /// <summary>
        /// Converts a model ID string to an Anthropic <see cref="Model"/> enumeration value.
        /// </summary>
        /// <param name="modelId">The string identifier of the model.</param>
        /// <returns>The corresponding <see cref="Model"/> enumeration value, or -1 if the model ID is not recognized.</returns>
        private static Model ToModel(string modelId)
        {
            return modelId switch
            {
                "claude-opus-4-6" => Model.ClaudeOpus4_6,
                "claude-sonnet-4-6" => Model.ClaudeSonnet4_6,
                "claude-haiku-4-5" => Model.ClaudeHaiku4_5,
                "claude-opus-4-5" => Model.ClaudeOpus4_5,
                "claude-sonnet-4-5" => Model.ClaudeSonnet4_5,
                _ => (Model)(-1),
            };
        }

        /// <summary>
        /// Converts reasoning effort to Anthropic effort.
        /// </summary>
        /// <param name="reasoningEffort">Reasoning effort level.</param>
        /// <returns>The corresponding effort.</returns>
        private static Effort ToEffort(ReasoningEffort reasoningEffort)
        {
            return reasoningEffort switch
            {
                ReasoningEffort.Low => Effort.Low,
                ReasoningEffort.Medium => Effort.Medium,
                ReasoningEffort.High => Effort.High,
                ReasoningEffort.ExtraHigh => Effort.Max,
                _ => Effort.Medium
            };
        }
    }
}
