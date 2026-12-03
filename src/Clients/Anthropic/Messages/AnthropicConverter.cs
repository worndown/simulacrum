using System.Text;
using System.Text.Json;
using Anthropic.Core;
using Anthropic.Models.Messages;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Utilities;
using Type = Anthropic.Models.Messages.Type;

namespace Simulacrum.AI.Clients.Anthropic.Messages
{
    /// <summary>
    /// Converts between Microsoft.Extensions.AI types and Anthropic SDK types.
    /// </summary>
    internal static class AnthropicConverter
    {
        /// <summary>
        /// Converts chat messages and options to Anthropic API parameters.
        /// </summary>
        /// <param name="messages">The collection of chat messages to convert.</param>
        /// <param name="modelInfo">Information about the model being used.</param>
        /// <param name="options">Optional chat configuration options.</param>
        /// <returns>A <see cref="MessageCreateParams"/> object configured for the Anthropic API.</returns>
        public static MessageCreateParams ToMessageCreateParams(IEnumerable<ChatMessage> messages, IModelInfo modelInfo, ChatOptions? options)
        {
            ReasoningSelection reasoning = ReasoningValidation.ResolveOptions(modelInfo, options);
            if (reasoning.Override == "minimal")
            {
                throw ReasoningValidation.Unsupported(modelInfo, "minimal reasoning in the Anthropic Messages adapter");
            }

            (List<MessageParam> messageParams, MessageCreateParamsSystem? system) = ToMessageParams(messages, options);

            ToolChoice toolChoice = ToAnthropicToolChoice(options?.ToolMode);
            long maxTokens = options?.MaxOutputTokens ?? modelInfo.MaxTokens;
            ThinkingConfigParam? thinkingConfig = null;
            Effort? effort = null;
            JsonOutputFormat? format = null;
            OutputConfig? outputConfig = null;
            List<ToolUnion>? tools = null;
            List<string>? stopSequences = null;

            if (options?.StopSequences is not null && options.StopSequences.Count > 0)
            {
                stopSequences = options.StopSequences.ToList();
            }

            if (reasoning.Effort == ReasoningEffort.None)
            {
                thinkingConfig = new ThinkingConfigParam(new ThinkingConfigDisabled());
            }
            else
            {
                effort = reasoning.Override == "max" 
                    ? Effort.Max
                    : reasoning.Effort is { } requestedEffort ? ToEffort(requestedEffort) : null;
                if (effort is not null || reasoning.Output is ReasoningOutput.Summary or ReasoningOutput.Full)
                {
                    thinkingConfig = new ThinkingConfigParam(new ThinkingConfigAdaptive
                    {
                        Display = reasoning.Output switch
                        {
                            ReasoningOutput.None => Display.Omitted,
                            ReasoningOutput.Summary or ReasoningOutput.Full => Display.Summarized,
                            _ => null
                        }
                    });
                }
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
                    }
                }
            }

            if (options?.ResponseFormat is not null)
            {
                if (options.ResponseFormat == ChatResponseFormat.Json)
                {
                    // TODO: Anthropic messages protocol doesn't support non-schematized Json output
                    throw new SimulacrumChatException(modelInfo, "Only JSON schema response format is supported by Messages API.");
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
                Model = modelInfo.Id,
                MaxTokens = maxTokens,
                System = system,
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
                bool hasRawThinking = message.Contents.OfType<TextReasoningContent>()
                    .Any(content => content.RawRepresentation is ContentBlockParam);

                foreach (AIContent aiContent in message.Contents)
                {
                    // Results must reflect the canonical value, including explicit nulls.
                    // Signed thinking and other SDK blocks still follow the replay path below.
                    if (aiContent is FunctionResultContent functionResult)
                    {
                        contentBlocks.Add(new ContentBlockParam(new ToolResultBlockParam
                        {
                            ToolUseID = functionResult.CallId,
                            IsError = functionResult.Exception is not null,
                            Content = new ToolResultBlockParamContent(ToolResultRenderer.Render(functionResult, "Anthropic Messages"))
                        }));
                        continue;
                    }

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
                            // Streaming deltas are retained for display. The raw signed
                            // blocks contain the complete thinking text needed for replay.
                            if (hasRawThinking && string.IsNullOrEmpty(trc.ProtectedData)) break;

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

                    }
                }

                if (contentBlocks.Count == 0)
                {
                    continue;
                }

                if (message.Role == ChatRole.Assistant)
                {
                    messageList.Add(new AssistantMessageParam(contentBlocks));
                }
                else
                {
                    messageList.Add(new UserMessageParam(contentBlocks));
                }
            }

            if (messageList.Count == 0)
            {
                messageList.Add(new UserMessageParam(new MessageContentParam("\u200b"))); // zero-width space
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
        /// Converts Anthropic usage data to <see cref="UsageDetails"/>.
        /// </summary>
        /// <param name="usage">The usage data to convert.</param>
        /// <returns>A <see cref="UsageDetails"/> object representing the usage data.</returns>
        internal static UsageDetails ToUsageDetails(Usage usage) =>
            ToUsageDetails(usage.InputTokens, usage.OutputTokens, usage.CacheCreationInputTokens, usage.CacheReadInputTokens,
                usage.OutputTokensDetails?.ThinkingTokens);

        /// <summary>
        /// Converts Anthropic message delta usage data to <see cref="UsageDetails"/>.
        /// </summary>
        /// <param name="usage">The message delta usage data to convert.</param>
        /// <returns>A <see cref="UsageDetails"/> object representing the message delta usage data.</returns>
        internal static UsageDetails ToUsageDetails(MessageDeltaUsage usage) =>
            ToUsageDetails(usage.InputTokens, usage.OutputTokens, usage.CacheCreationInputTokens, usage.CacheReadInputTokens,
                usage.OutputTokensDetails?.ThinkingTokens);

        /// <summary>
        /// Converts Anthropic usage data to <see cref="UsageDetails"/>.
        /// </summary>
        /// <param name="inputTokens">The input token count.</param>
        /// <param name="outputTokens">The output token count.</param>
        /// <param name="cacheCreationInputTokens">The cache creation input token count.</param>
        /// <param name="cacheReadInputTokens">The cache read input token count.</param>
        /// <param name="reasoningTokens">The reasoning token count, already included in output tokens.</param>
        /// <returns>A <see cref="UsageDetails"/> object representing the usage data.</returns>
        internal static UsageDetails ToUsageDetails(long? inputTokens, long? outputTokens, long? cacheCreationInputTokens,
            long? cacheReadInputTokens, long? reasoningTokens)
        {
            long normalizedInputTokens = (inputTokens ?? 0) + (cacheCreationInputTokens ?? 0) + (cacheReadInputTokens ?? 0);
            UsageDetails usageDetails = new UsageDetails
            {
                InputTokenCount = normalizedInputTokens,
                OutputTokenCount = outputTokens,
                TotalTokenCount = normalizedInputTokens + (outputTokens ?? 0),
                CachedInputTokenCount = cacheReadInputTokens,
                ReasoningTokenCount = reasoningTokens,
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
                StopReason.ModelContextWindowExceeded => ChatFinishReason.Length,
                StopReason.PauseTurn => new ChatFinishReason("pause_turn"),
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
                Title = citation.Title ?? citation.DocumentTitle,
                Snippet = citation.CitedText,
                FileId = citation.FileID,
                RawRepresentation = citation,
                AdditionalProperties = new()
                {
                    ["anthropic.citation_type"] = citation.Type.Raw()
                }
            };

            // Provider coordinates locate the source, not characters in the answer.
            switch (citation.Value)
            {
                case CitationCharLocation location:
                    annotation.AdditionalProperties["anthropic.document_index"] = location.DocumentIndex;
                    annotation.AdditionalProperties["anthropic.start_char_index"] = location.StartCharIndex;
                    annotation.AdditionalProperties["anthropic.end_char_index"] = location.EndCharIndex;
                    break;
                case CitationPageLocation location:
                    annotation.AdditionalProperties["anthropic.document_index"] = location.DocumentIndex;
                    annotation.AdditionalProperties["anthropic.start_page_number"] = location.StartPageNumber;
                    annotation.AdditionalProperties["anthropic.end_page_number"] = location.EndPageNumber;
                    break;
                case CitationContentBlockLocation location:
                    annotation.AdditionalProperties["anthropic.document_index"] = location.DocumentIndex;
                    annotation.AdditionalProperties["anthropic.start_block_index"] = location.StartBlockIndex;
                    annotation.AdditionalProperties["anthropic.end_block_index"] = location.EndBlockIndex;
                    break;
                case CitationsSearchResultLocation location:
                    annotation.AdditionalProperties["anthropic.search_result_index"] = location.SearchResultIndex;
                    annotation.AdditionalProperties["anthropic.source"] = location.Source;
                    annotation.AdditionalProperties["anthropic.start_block_index"] = location.StartBlockIndex;
                    annotation.AdditionalProperties["anthropic.end_block_index"] = location.EndBlockIndex;
                    annotation.Url = Uri.TryCreate(location.Source, UriKind.Absolute, out Uri? source) ? source : null;
                    break;
                case CitationsWebSearchResultLocation location:
                    annotation.AdditionalProperties["anthropic.encrypted_index"] = location.EncryptedIndex;
                    annotation.Url = Uri.TryCreate(location.Url, UriKind.Absolute, out Uri? url) ? url : null;
                    break;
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
        /// Converts a hosted web-search error to nonfatal content with its native replay block.
        /// </summary>
        internal static ErrorContent ToWebSearchErrorContent(WebSearchToolResultBlock block, WebSearchToolResultError error)
        {
            string code = error.ErrorCode.Raw();
            return new ErrorContent($"Hosted web search failed: {code}.")
            {
                ErrorCode = code,
                AdditionalProperties = new()
                {
                    ["anthropic.tool_use_id"] = block.ToolUseID
                },
                RawRepresentation = new ContentBlockParam(WebSearchToolResultBlockParam.FromRawUnchecked(block.RawData))
            };
        }

        /// <summary>
        /// Converts an Anthropic <see cref="TextBlock"/> to a <see cref="TextContent"/> object, preserving its text and associated annotations.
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

            string text = textBlock.Text;
            return new TextContent(text)
            {
                Annotations = annotations,
                RawRepresentation = new ContentBlockParam(TextBlockParam.FromRawUnchecked(textBlock.RawData))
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
                ReasoningEffort.ExtraHigh => Effort.Xhigh,
                _ => throw new ArgumentOutOfRangeException(nameof(reasoningEffort))
            };
        }
    }
}
