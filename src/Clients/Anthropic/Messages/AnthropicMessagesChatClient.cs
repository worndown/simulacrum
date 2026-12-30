using System.Runtime.CompilerServices;
using System.Text.Json;
using Anthropic;
using Anthropic.Core;
using Anthropic.Models.Messages;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Core;
using Simulacrum.AI.Core.Services;
using Simulacrum.AI.Core.Utilities;
using Simulacrum.AI.Services;
using Type = System.Type;

namespace Simulacrum.AI.Clients.Anthropic.Messages;

/// <summary>
/// Chat client for the Anthropic Messages API, implemented using the Anthropic SDK.
/// </summary>
/// <remarks>
/// Accepts an explicit base URI for any host that supports this protocol.
/// </remarks>
public sealed class AnthropicMessagesChatClient : ChatClientBase, IChatClient
{
    private readonly IAnthropicClient client;

    private bool RequiresMaxTokens => this.HostingProvider != Provider.OpenRouter &&
        !(this.HostingProvider is null && this.ClientMetadata.ProviderUri?.Host.Equals("openrouter.ai", StringComparison.OrdinalIgnoreCase) == true);

    /// <summary>
    /// Initializes the Messages adapter with an Anthropic client and model information.
    /// </summary>
    internal AnthropicMessagesChatClient(AnthropicClient client, ModelInfo modelInfo)
        : this(client, modelInfo.Id, modelInfo)
    {
    }

    /// <summary>
    /// Initializes the adapter with an exact request ID and optional diagnostics.
    /// </summary>
    internal AnthropicMessagesChatClient(AnthropicClient client, string modelId, ModelInfo? modelInfo = null,
        Provider? provider = Provider.Anthropic, Uri? endpoint = null)
        : base(modelId, provider, endpoint ?? new Uri((client ?? throw new ArgumentNullException(nameof(client))).BaseUrl), modelInfo)
    {
        ArgumentNullException.ThrowIfNull(client);
        // A fixed transport timeout avoids the SDK deriving one from MaxTokens,
        // which is optional on some Messages hosts.
        this.client = client.WithOptions(options => options with { Timeout = options.Timeout ?? RequestTimeout });
    }

    /// <summary>
    /// Initializes a new instance of the AnthropicMessagesChatClient class using default Anthropic endpoint.
    /// </summary>
    /// <param name="apiKey">Anthropic API key.</param>
    /// <param name="modelInfo">Model info.</param>
    public AnthropicMessagesChatClient(string apiKey, ModelInfo modelInfo)
        : this(new Uri("https://api.anthropic.com/"), apiKey, modelInfo, Provider.Anthropic)
    {
    }

    /// <summary>
    /// Creates an Anthropic Messages client without requiring model metadata.
    /// </summary>
    public AnthropicMessagesChatClient(string apiKey, string modelId)
        : this(new Uri("https://api.anthropic.com/"), apiKey, modelId, Provider.Anthropic)
    {
    }

    /// <summary>
    /// Creates a Messages client for the selected host and exact model or deployment ID.
    /// </summary>
    public AnthropicMessagesChatClient(Uri endpoint, string apiKey, string modelId, Provider? provider = null)
        : base(modelId, provider, NormalizeEndpoint(endpoint))
    {
        this.client = new AnthropicClient
        {
            BaseUrl = NormalizeEndpoint(endpoint).AbsoluteUri,
            ApiKey = apiKey,
            Timeout = RequestTimeout,
            MaxRetries = 3
        };
    }

    /// <summary>
    /// Initializes a new instance of the AnthropicMessagesChatClient class using specified endpoint.
    /// </summary>
    /// <param name="endpoint">Base URI of a host supporting the Anthropic Messages API. The SDK appends <c>v1/messages</c>.</param>
    /// <param name="apiKey">API key.</param>
    /// <param name="modelInfo">Model info.</param>
    /// <param name="provider">Hosting service, or null to identify the host by its endpoint.</param>
    public AnthropicMessagesChatClient(Uri endpoint, string apiKey, ModelInfo modelInfo, Provider? provider = null)
        : base(modelInfo, provider, NormalizeEndpoint(endpoint))
    {
        this.client = new AnthropicClient
        {
            BaseUrl = NormalizeEndpoint(endpoint).AbsoluteUri,
            ApiKey = apiKey,
            Timeout = RequestTimeout,
            MaxRetries = 3
        };
    }

    /// <summary>
    /// Performs application-defined tasks associated with freeing, releasing, or resetting unmanaged resources.
    /// </summary>
    public void Dispose()
    {
        this.client.Dispose();
    }

    /// <summary>
    /// Converts a completed tool block into a function call, retaining unusable input as diagnostic content.
    /// </summary>
    private static AIContent ToToolContent(AnthropicEventProcessor processor)
    {
        ToolUseBlock toolUseBlock = processor.ToolUseBlock!;
        string toolInput = processor.GetContent();
        IDictionary<string, object?>? arguments;
        if (toolInput.Length == 0)
        {
            arguments = JsonUtil.Convert(toolUseBlock.Input);
        }
        else if (JsonUtil.TryParseJson(toolInput, out JsonElement input) && input.ValueKind == JsonValueKind.Object)
        {
            arguments = JsonUtil.ExtractArguments(toolInput);
        }
        else
        {
            return new ErrorContent("Tool input did not form a complete JSON object.")
            {
                ErrorCode = "anthropic_tool_input_unusable",
                RawRepresentation = toolUseBlock,
                AdditionalProperties = new AdditionalPropertiesDictionary
                {
                    ["anthropic.tool_use_id"] = toolUseBlock.ID,
                    ["anthropic.tool_name"] = toolUseBlock.Name,
                    ["anthropic.content_block_index"] = processor.BlockIndex,
                    ["anthropic.partial_json"] = toolInput,
                    ["anthropic.tool_use_start"] = JsonSerializer.SerializeToElement(toolUseBlock)
                }
            };
        }

        return new FunctionCallContent(toolUseBlock.ID, toolUseBlock.Name, arguments);
    }

    /// <summary>
    /// Determines if this is a relevant text block we want to preserve.
    /// OpenRouter tends to return empty blocks for some reason.
    /// </summary>
    /// <param name="block">Text block to check.</param>
    /// <returns>true if block should be preserved; false to ignore the block.</returns>
    private static bool IsRelevantTextBlock(TextBlock block)
    {
        if (!string.IsNullOrWhiteSpace(block.Text))
        {
            return true;
        }

        return (block.Citations?.Count ?? 0) > 0;
    }

    #region IChatClient implementation

    /// <summary>Sends chat messages and returns the response.</summary>
    /// <param name="messages">The sequence of chat messages to send.</param>
    /// <param name="options">The chat options with which to configure the request.</param>
    /// <param name="cancellationToken">The cancellation token to monitor for cancellation requests.</param>
    /// <returns>The response messages generated by the client.</returns>
    /// <remarks>
    /// Hosted web-search failures are returned in block order as nonfatal <see cref="ErrorContent"/>,
    /// preserving assistant text, usage, and completion metadata. <see cref="ErrorContent.ErrorCode"/>
    /// contains the provider's wire code, and <see cref="ErrorContent.Message"/> is
    /// <c>Hosted web search failed: {code}.</c>. <see cref="AIContent.AdditionalProperties"/>
    /// contains <c>anthropic.tool_use_id</c> with the original tool-use ID.
    /// <see cref="AIContent.RawRepresentation"/> retains the native error block as a
    /// <see cref="ContentBlockParam"/> for replay. Transport errors and cancellation still propagate.
    /// <para>
    /// Finish reasons map <c>end_turn</c> and <c>stop_sequence</c> to <see cref="ChatFinishReason.Stop"/>,
    /// <c>max_tokens</c> and <c>model_context_window_exceeded</c> to <see cref="ChatFinishReason.Length"/>,
    /// <c>tool_use</c> to <see cref="ChatFinishReason.ToolCalls"/>, <c>refusal</c> to
    /// <see cref="ChatFinishReason.ContentFilter"/>, and <c>pause_turn</c> to a custom
    /// <see cref="ChatFinishReason"/> with value <c>pause_turn</c>. Unknown reasons map to
    /// <see cref="ChatFinishReason.Stop"/>; null remains null. Every non-null native reason is
    /// retained as its exact SDK wire string in <see cref="ChatResponse.AdditionalProperties"/>
    /// under <c>anthropic.stop_reason</c>; the key is omitted for null. These outcomes return
    /// available content and metadata without automatically continuing the turn.
    /// </para>
    /// </remarks>
    public async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        this.ValidateOptions(options);

        ChatMessage chatMessage = new(ChatRole.Assistant, new List<AIContent>());
        MessageCreateParams parameters = AnthropicConverter.ToMessageCreateParams(messages, this.ModelId, options, this.RequiresMaxTokens);
        Message message = await this.client.Messages.Create(parameters, cancellationToken).ConfigureAwait(false);

        foreach (ContentBlock contentBlock in message.Content)
        {
            if (contentBlock.TryPickText(out TextBlock? textBlock))
            {
                if (IsRelevantTextBlock(textBlock))
                {
                    chatMessage.Contents.Add(AnthropicConverter.ToTextContent(textBlock));
                }
            }
            else if (contentBlock.TryPickThinking(out ThinkingBlock? thinkingBlock))
            {
                // Signed thinking must be replayed with its original text and signature.
                string thinking = thinkingBlock.Thinking;
                chatMessage.Contents.Add(
                    new TextReasoningContent(thinking)
                    {
                        ProtectedData = thinkingBlock.Signature,
                        RawRepresentation = new ContentBlockParam(
                            new ThinkingBlockParam
                            {
                                Thinking = thinking,
                                Signature = thinkingBlock.Signature
                            })
                    });
            }
            else if (contentBlock.TryPickRedactedThinking(out RedactedThinkingBlock? redactedThinkingBlock))
            {
                // Redacted thinking blocks are encrypted by Anthropic, and we can't see what's inside.
                chatMessage.Contents.Add(
                    new TextReasoningContent(null)
                    {
                        ProtectedData = redactedThinkingBlock.Data,
                        RawRepresentation = new ContentBlockParam(new RedactedThinkingBlockParam
                        {
                            Data = redactedThinkingBlock.Data
                        })
                    });
            }
            else if (contentBlock.TryPickToolUse(out ToolUseBlock? toolUseBlock))
            {
                FunctionCallContent fcc = new(
                    toolUseBlock.ID,
                    toolUseBlock.Name,
                    JsonUtil.Convert(toolUseBlock.Input))
                {
                    RawRepresentation = new ContentBlockParam(new ToolUseBlockParam
                    {
                        ID = toolUseBlock.ID,
                        Name = toolUseBlock.Name,
                        Input = toolUseBlock.Input
                    })
                };

                chatMessage.Contents.Add(fcc);
            }
            else if (contentBlock.TryPickServerToolUse(out ServerToolUseBlock? _))
            {
                // In case of hosted web search we have list of search queries and tool name here
            }
            else if (contentBlock.TryPickWebSearchToolResult(out WebSearchToolResultBlock? webSearchToolResultBlock))
            {
                if (webSearchToolResultBlock.Content.TryPickError(out WebSearchToolResultError? error))
                {
                    chatMessage.Contents.Add(AnthropicConverter.ToWebSearchErrorContent(webSearchToolResultBlock, error));
                }
                else if (webSearchToolResultBlock.Content.TryPickWebSearchResultBlocks(out IReadOnlyList<WebSearchResultBlock>? results))
                {
                    WebSearchToolResultContent aiContent = new(webSearchToolResultBlock.ToolUseID)
                    {
                        Annotations = new List<AIAnnotation>()
                    };

                    List<WebSearchResultBlockParam> blocks = new(results.Count);

                    foreach (WebSearchResultBlock block in results)
                    {
                        aiContent.Annotations.Add(
                            new CitationAnnotation
                            {
                                Title = block.Title,
                                Url = new Uri(block.Url)
                            });

                        blocks.Add(new WebSearchResultBlockParam
                        {
                            Url = block.Url,
                            Title = block.Title,
                            EncryptedContent = block.EncryptedContent,
                            PageAge = block.PageAge,
                            Type = block.Type
                        });
                    }

                    aiContent.RawRepresentation = new ContentBlockParam(
                        new WebSearchToolResultBlockParam
                        {
                            ToolUseID = webSearchToolResultBlock.ToolUseID,
                            Content = new WebSearchToolResultBlockParamContent(blocks)
                        });

                    chatMessage.Contents.Add(aiContent);
                }
                else
                {
                    throw this.CreateChatException($"Unexpected Web Search tool result: {webSearchToolResultBlock}");
                }
            }
            else
            {
                throw this.CreateChatException($"Unsupported content block type: {contentBlock.GetType().Name}.");
            }
        }

        return new ChatResponse
        {
            Messages = [chatMessage],
            CreatedAt = DateTimeOffset.UtcNow,
            FinishReason = AnthropicConverter.ToChatFinishReason(message.StopReason),
            AdditionalProperties = message.StopReason is { } stopReason
                ? new AdditionalPropertiesDictionary { ["anthropic.stop_reason"] = stopReason.Raw() }
                : null,
            Usage = AnthropicConverter.ToUsageDetails(message.Usage),
            ModelId = message.Model.Raw(),
            ResponseId = message.ID
        };
    }

    /// <summary>Sends chat messages and streams the response.</summary>
    /// <param name="messages">The sequence of chat messages to send.</param>
    /// <param name="options">The chat options with which to configure the request.</param>
    /// <param name="cancellationToken">The cancellation token to monitor for cancellation requests.</param>
    /// <returns>The response messages generated by the client.</returns>
    /// <remarks>
    /// Hosted web-search failures are emitted once at content-block completion as nonfatal
    /// assistant <see cref="ErrorContent"/>, with the current response ID, model ID, and creation time.
    /// <see cref="ErrorContent.ErrorCode"/> contains the provider's wire code, and
    /// <see cref="ErrorContent.Message"/> is <c>Hosted web search failed: {code}.</c>.
    /// <see cref="AIContent.AdditionalProperties"/> contains <c>anthropic.tool_use_id</c> with the original tool-use ID,
    /// and <see cref="AIContent.RawRepresentation"/> retains the native error block as a
    /// <see cref="ContentBlockParam"/> for replay. Subsequent text, usage, and completion metadata
    /// continue to stream. Transport errors and cancellation still propagate.
    /// <para>
    /// Nonempty text and thinking supplied in <c>content_block_start</c> are emitted once,
    /// including whitespace-only content. Thinking display updates contain no
    /// <see cref="TextReasoningContent.ProtectedData"/> or <see cref="AIContent.RawRepresentation"/>.
    /// At <c>content_block_stop</c>, signed thinking emits an empty display update with the complete
    /// initial-plus-delta thinking and signature retained for replay. Use
    /// <see cref="StreamingResponseExtensions.ToChatResponseWithRawRepresentation"/> to preserve
    /// each completed signed block when aggregating updates into conversation history.
    /// Initial tool input is retained when JSON fragments are absent or empty; complete
    /// JSON-object fragments replace it.
    /// </para>
    /// <para>
    /// Tool input that does not form a complete JSON object is returned as nonfatal
    /// <see cref="ErrorContent"/> in the terminal update, alongside usage and completion metadata.
    /// Its <see cref="ErrorContent.ErrorCode"/> is <c>anthropic_tool_input_unusable</c> and its
    /// <see cref="ErrorContent.Message"/> is <c>Tool input did not form a complete JSON object.</c>.
    /// <see cref="AIContent.RawRepresentation"/> retains the original SDK <see cref="ToolUseBlock"/>.
    /// <see cref="AIContent.AdditionalProperties"/> contains <c>anthropic.tool_use_id</c> (original call ID),
    /// <c>anthropic.tool_name</c> (original tool name), <c>anthropic.content_block_index</c> (block index),
    /// <c>anthropic.partial_json</c> (exact concatenation of received fragments), and
    /// <c>anthropic.tool_use_start</c> (a detached <see cref="JsonElement"/> snapshot of the original tool-use block).
    /// This error is diagnostic content and is ignored when converting messages into requests;
    /// it does not represent an executable or replayable tool invocation.
    /// </para>
    /// <para>
    /// Finish reasons map <c>end_turn</c> and <c>stop_sequence</c> to <see cref="ChatFinishReason.Stop"/>,
    /// <c>max_tokens</c> and <c>model_context_window_exceeded</c> to <see cref="ChatFinishReason.Length"/>,
    /// <c>tool_use</c> to <see cref="ChatFinishReason.ToolCalls"/>, <c>refusal</c> to
    /// <see cref="ChatFinishReason.ContentFilter"/>, and <c>pause_turn</c> to a custom
    /// <see cref="ChatFinishReason"/> with value <c>pause_turn</c>. Unknown reasons map to
    /// <see cref="ChatFinishReason.Stop"/>; null remains null. The latest non-null
    /// <c>message_delta</c> reason is retained across null or omitted reasons. At <c>message_stop</c>,
    /// the terminal update emits its finish reason and exact SDK wire string together in
    /// <see cref="ChatResponseUpdate.AdditionalProperties"/> under <c>anthropic.stop_reason</c>.
    /// The key is omitted if no non-null reason was supplied. This metadata remains response-scoped
    /// after aggregation. These outcomes return available content and metadata without automatically
    /// continuing the turn.
    /// </para>
    /// <para>
    /// Successful enumeration requires receipt of <c>message_stop</c>. If the stream ends normally
    /// before that event, previously emitted updates remain available and enumeration throws
    /// <see cref="SimulacrumChatException"/> without emitting terminal content or metadata.
    /// Cancellation and SDK or transport errors propagate unchanged. Breaking enumeration or
    /// explicitly disposing its enumerator releases response resources without reporting premature EOF.
    /// </para>
    /// </remarks>
    /// <exception cref="SimulacrumChatException">The stream ends before receiving <c>message_stop</c>.</exception>
    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        this.ValidateOptions(options);

        MessageCreateParams parameters = AnthropicConverter.ToMessageCreateParams(messages, this.ModelId, options, this.RequiresMaxTokens);
        Dictionary<long, AnthropicEventProcessor> blockMap = new();

        ApiEnum<string, StopReason>? stopReason = null;
        string? messageId = null;
        string? modelId = null;
        DateTimeOffset? createdAt = null;

        long? inputTokens = null;
        long? cacheCreationInputTokens = null;
        long? cacheReadInputTokens = null;
        long? outputTokens = null;
        long? reasoningTokens = null;
        List<AIContent> toolContents = new();
        bool messageStopReceived = false;

        await foreach (RawMessageStreamEvent streamEvent in this.client.Messages.CreateStreaming(parameters).WithCancellation(cancellationToken))
        {
            if (streamEvent.TryPickStart(out RawMessageStartEvent? messageStart))
            {
                createdAt = DateTimeOffset.UtcNow;
                Usage startUsage = messageStart.Message.Usage;
                inputTokens = startUsage.InputTokens;
                cacheCreationInputTokens = startUsage.CacheCreationInputTokens;
                cacheReadInputTokens = startUsage.CacheReadInputTokens;
                outputTokens = startUsage.OutputTokens;
                reasoningTokens = startUsage.OutputTokensDetails?.ThinkingTokens;

                if (string.IsNullOrWhiteSpace(messageId))
                {
                    messageId = messageStart.Message.ID;
                }

                if (string.IsNullOrWhiteSpace(modelId))
                {
                    modelId = messageStart.Message.Model;
                }
            }
            else if (streamEvent.TryPickDelta(out RawMessageDeltaEvent? messageDelta))
            {
                stopReason = messageDelta.Delta.StopReason ?? stopReason;
                if (messageDelta.Usage is { } deltaUsage)
                {
                    // Deltas report cumulative snapshots; absent optional counters retain their previous values.
                    inputTokens = deltaUsage.InputTokens ?? inputTokens;
                    cacheCreationInputTokens = deltaUsage.CacheCreationInputTokens ?? cacheCreationInputTokens;
                    cacheReadInputTokens = deltaUsage.CacheReadInputTokens ?? cacheReadInputTokens;
                    outputTokens = deltaUsage.OutputTokens;
                    reasoningTokens = deltaUsage.OutputTokensDetails?.ThinkingTokens ?? reasoningTokens;
                }
            }
            else if (streamEvent.TryPickStop(out RawMessageStopEvent? _))
            {
                messageStopReceived = true;
                UsageDetails usageDetails = AnthropicConverter.ToUsageDetails(
                    inputTokens, outputTokens, cacheCreationInputTokens, cacheReadInputTokens, reasoningTokens);
                List<AIContent> contents = [new UsageContent(usageDetails)];
                contents.AddRange(toolContents);

                yield return new ChatResponseUpdate
                {
                    Role = ChatRole.Assistant,
                    Contents = contents,
                    FinishReason = AnthropicConverter.ToChatFinishReason(stopReason),
                    AdditionalProperties = stopReason is not null
                        ? new AdditionalPropertiesDictionary { ["anthropic.stop_reason"] = stopReason.Raw() }
                        : null,
                    CreatedAt = createdAt,
                    ResponseId = messageId,
                    ModelId = modelId
                };
            }
            else if (streamEvent.TryPickContentBlockStart(out RawContentBlockStartEvent? contentBlockStart))
            {
                AnthropicEventProcessor processor = new(contentBlockStart);
                blockMap[contentBlockStart.Index] = processor;
                if (processor.TextBlock is { Text.Length: > 0 } textBlock)
                {
                    yield return new ChatResponseUpdate(ChatRole.Assistant,
                    [
                        new TextContent(textBlock.Text)
                        {
                            AdditionalProperties = new AdditionalPropertiesDictionary { ["anthropic.content_block_index"] = processor.BlockIndex }
                        }
                    ])
                    {
                        CreatedAt = createdAt,
                        ResponseId = messageId,
                        ModelId = modelId
                    };
                }
                else if (processor.ThinkingBlock is { Thinking.Length: > 0 } thinkingBlock)
                {
                    yield return new ChatResponseUpdate(ChatRole.Assistant, [new TextReasoningContent(thinkingBlock.Thinking)])
                    {
                        CreatedAt = createdAt,
                        ResponseId = messageId,
                        ModelId = modelId
                    };
                }
            }
            else if (streamEvent.TryPickContentBlockDelta(out RawContentBlockDeltaEvent? contentBlockDelta))
            {
                AnthropicEventProcessor processor = blockMap[contentBlockDelta.Index];
                string delta = processor.ProcessBlockDelta(contentBlockDelta);

                if (processor.TextBlock is not null && contentBlockDelta.Delta.TryPickText(out _))
                {
                    yield return new ChatResponseUpdate(ChatRole.Assistant,
                    [
                        new TextContent(delta)
                        {
                            AdditionalProperties = new AdditionalPropertiesDictionary { ["anthropic.content_block_index"] = processor.BlockIndex }
                        }
                    ])
                    {
                        CreatedAt = createdAt,
                        ResponseId = messageId,
                        ModelId = modelId
                    };
                }
                else if (processor.ThinkingBlock is not null)
                {
                    yield return new ChatResponseUpdate(ChatRole.Assistant, [new TextReasoningContent(delta)])
                    {
                        CreatedAt = createdAt,
                        ResponseId = messageId,
                        ModelId = modelId
                    };
                }
            }
            else if (streamEvent.TryPickContentBlockStop(out RawContentBlockStopEvent? contentBlockStop))
            {
                AnthropicEventProcessor processor = blockMap[contentBlockStop.Index];

                // Handle tool calls
                if (processor.ToolUseBlock is not null)
                {
                    toolContents.Add(ToToolContent(processor));
                }

                if (processor.WebSearchToolResultBlock is { } webSearchBlock &&
                    webSearchBlock.Content.TryPickError(out WebSearchToolResultError? error))
                {
                    yield return new ChatResponseUpdate(ChatRole.Assistant,
                        [AnthropicConverter.ToWebSearchErrorContent(webSearchBlock, error)])
                    {
                        CreatedAt = createdAt,
                        ResponseId = messageId,
                        ModelId = modelId
                    };
                }

                // Process regular messages
                processor.FinishBlock();

                if (processor.TextBlock is { } textBlock && IsRelevantTextBlock(textBlock))
                {
                    TextContent completed = AnthropicConverter.ToTextContent(textBlock);
                    completed.Text = string.Empty;
                    completed.AdditionalProperties = new AdditionalPropertiesDictionary { ["anthropic.content_block_index"] = processor.BlockIndex };
                    yield return new ChatResponseUpdate(ChatRole.Assistant, [completed])
                    {
                        CreatedAt = createdAt,
                        ResponseId = messageId,
                        ModelId = modelId
                    };
                }

                if (processor.ThinkingBlock is not null || processor.RedactedThinkingBlock is not null)
                {
                    // Keep completed signed thinking for replay without repeating its display text.
                    string? signature = processor.RedactedThinkingBlock?.Data ?? processor.GetSignature();
                    if (!string.IsNullOrEmpty(signature))
                    {
                        TextReasoningContent trc = new(null)
                        {
                            ProtectedData = signature,
                            RawRepresentation = processor.RedactedThinkingBlock is { } redacted
                                ? new ContentBlockParam(new RedactedThinkingBlockParam { Data = redacted.Data })
                                : new ContentBlockParam(new ThinkingBlockParam
                                {
                                    Thinking = processor.GetContent(),
                                    Signature = signature
                                })
                        };

                        yield return new ChatResponseUpdate(ChatRole.Assistant, [trc])
                        {
                            CreatedAt = createdAt,
                            ResponseId = messageId,
                            ModelId = modelId
                        };
                    }
                }
            }
        }

        if (!messageStopReceived)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw this.CreateChatException("Anthropic message stream ended before receiving message_stop.");
        }
    }

    /// <summary>Asks the chat client for an object of the specified type <paramref name="serviceType" />.</summary>
    /// <param name="serviceType">The type of object being requested.</param>
    /// <param name="serviceKey">An optional key that can be used to help identify the target service.</param>
    /// <returns>The found object, otherwise <see langword="null" />.</returns>
    /// <remarks>
    /// The purpose of this method is to allow for the retrieval of strongly typed services that might be provided by the chat client,
    /// including itself or any services it might be wrapping.
    /// </remarks>
    public object? GetService(Type serviceType, object? serviceKey = null)
    {
        ArgumentNullException.ThrowIfNull(serviceType);

        if (serviceKey is not null)
        {
            return null;
        }

        if (serviceType == typeof(ModelInfo))
        {
            return this.ModelInfo;
        }

        if (serviceType == typeof(ChatClientMetadata))
        {
            return this.ClientMetadata;
        }

        if (serviceType == typeof(ISummarizer))
        {
            return new Summarizer(this);
        }

        if (serviceType.IsInstanceOfType(this))
        {
            return this;
        }

        return null;
    }

    #endregion
}
