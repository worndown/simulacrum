using System.ClientModel;
using System.ClientModel.Primitives;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;
using OpenAI;
using OpenAI.Responses;
using Simulacrum.AI.Services;

namespace Simulacrum.AI.Clients.OpenAI.Responses
{
    /// <summary>
    /// Chat client for the OpenAI Responses API, implemented using the OpenAI SDK.
    /// </summary>
    /// <remarks>
    /// Accepts an explicit base URI for any host that supports this protocol.
    /// Provider failure responses and streaming failure events throw <see cref="SimulacrumChatException"/>.
    /// Supplied provider strings are preserved unchanged in <see cref="Exception.Data"/> under
    /// <c>openai.responses.error_code</c> and <c>openai.responses.error_message</c>; missing values are omitted.
    /// Streaming updates yielded before a failure remain available to callers. Normal stream exhaustion without
    /// a non-null completed or incomplete terminal response throws <see cref="SimulacrumChatException"/>.
    /// Cancellation takes precedence over premature EOF. Early disposal releases resources without an EOF failure.
    /// Completed function calls remain executable even in incomplete responses. Calls with incomplete or
    /// in-progress status, and statusless calls outside completed responses, become non-executable
    /// <see cref="ErrorContent"/> with code <c>openai_responses_function_call_incomplete</c> and message
    /// <c>Function call did not complete.</c>. Their native items and exact unparsed arguments are retained,
    /// together with primitive item ID, call ID, name, arguments and wire status under
    /// <c>openai.responses.item_id</c>, <c>openai.responses.call_id</c>, <c>openai.responses.function_name</c>,
    /// <c>openai.responses.function_arguments</c> and <c>openai.responses.function_call_status</c>.
    /// Missing IDs and statuses are omitted. These diagnostics remain in history but are skipped on replay.
    /// Incomplete responses caused by content filtering finish with <see cref="ChatFinishReason.ContentFilter"/>.
    /// Token exhaustion and missing or unrecognized incomplete reasons finish with <see cref="ChatFinishReason.Length"/>.
    /// These reasons take precedence over completed calls. Other or absent response statuses finish with
    /// <see cref="ChatFinishReason.ToolCalls"/> when executable calls are present, otherwise <see cref="ChatFinishReason.Stop"/>.
    /// Incomplete reasons use case-insensitive SDK equality; retained metadata is not trimmed or normalized.
    /// Response-scoped additional properties retain native details under <c>openai.responses.incomplete_details</c>
    /// and the exact supplied reason under <c>openai.responses.incomplete_reason</c>; unavailable values are omitted.
    /// Hosted searches with Failed status return <see cref="ErrorContent"/> with code
    /// <c>openai_responses_hosted_search_failed</c> and message <c>Hosted web search call failed.</c> or
    /// <c>Hosted file search call failed.</c>. Other unfinished or absent statuses use code
    /// <c>openai_responses_hosted_search_incomplete</c> and messages ending in <c>did not complete.</c>.
    /// Completed searches produce no content. Diagnostics preserve native items by reference, search type under
    /// <c>openai.responses.hosted_search_type</c>, available item ID under <c>openai.responses.item_id</c>, and
    /// canonical SDK wire status under <c>openai.responses.hosted_search_status</c>; absent IDs and statuses are omitted.
    /// Search diagnostics accompany usable content without throwing or causing retries, remain in history,
    /// and are skipped on replay. The enclosing response continues to determine failure and finish reasons.
    /// Streaming defers function-call and hosted-search conversion until a completed or incomplete terminal response and merges
    /// buffered items with authoritative terminal output by output index. No calls are flushed on premature EOF,
    /// failure before finalization, cancellation or early disposal. Terminal metadata survives response aggregation.
    /// Searches finalize once per output index, including successful searches and redundant terminal copies.
    /// Search progress and completion notifications do not publish content. Enumeration continues after terminal
    /// responses so later provider failures still propagate; already yielded outcomes remain available.
    /// Completed output-text parts and their annotations retain native SDK objects for replay. URL citations
    /// expose unchanged text spans; file citations expose filenames as titles and retain indices and subtypes
    /// under <c>openai.responses.annotation_index</c> and <c>openai.responses.citation_type</c>.
    /// Streaming text deltas and completion carriers have integer <c>openai.responses.output_index</c> and
    /// <c>openai.responses.content_index</c> properties. Each output-text part completes once from
    /// <c>response.output_item.done</c>, retaining its exact text under <c>openai.responses.completed_text</c>.
    /// A carrier displays no text if deltas already supplied it; otherwise it displays the completed text once.
    /// Ordinary SDK aggregation supports display. Exact part association and replay require
    /// <see cref="StreamingResponseExtensions.ToChatResponseWithRawRepresentation"/> or an in-memory Conversation.
    /// Native replay is authoritative; generic citations with insufficient metadata are omitted.
    /// Absent usage yields null response usage and no streaming UsageContent. Missing usage-detail objects
    /// yield null cached-input or reasoning counts; available counters and reported zeros are preserved.
    /// Terminal updates still carry finish reasons, response identity, incomplete metadata and finalized calls.
    /// </remarks>
    public class OpenAIResponsesChatClient : ChatClientBase, IChatClient
    {
        private readonly ResponsesClient client;

        /// <summary>
        /// Initializes the Responses adapter with an OpenAI Responses client and model information.
        /// </summary>
        internal OpenAIResponsesChatClient(ResponsesClient client, IModelInfo modelInfo)
            : base(modelInfo, Provider.OpenAI)
        {
            this.client = client ?? throw new ArgumentNullException(nameof(client));
        }

        /// <summary>
        /// Initializes a new instance of the OpenAIResponsesChatClient using default OpenAI endpoint.
        /// </summary>
        /// <param name="apiKey">OpenAI API key.</param>
        /// <param name="modelInfo">Model info.</param>
        public OpenAIResponsesChatClient(string apiKey, IModelInfo modelInfo)
            : base(modelInfo, Provider.OpenAI, new Uri("https://api.openai.com/v1/"))
        {
            this.client = CreateResponsesClient(apiKey, endpoint: null);
        }

        /// <summary>
        /// Initializes a new instance of the OpenAIResponsesChatClient using specified endpoint.
        /// </summary>
        /// <param name="endpoint">API base URI of a host supporting the OpenAI Responses API, including any required version path.</param>
        /// <param name="apiKey">API key.</param>
        /// <param name="modelInfo">Model info.</param>
        /// <param name="provider">Hosting service, or null to identify the host by its endpoint.</param>
        public OpenAIResponsesChatClient(Uri endpoint, string apiKey, IModelInfo modelInfo, Provider? provider = null)
            : base(modelInfo, provider, NormalizeEndpoint(endpoint))
        {
            this.client = CreateResponsesClient(apiKey, NormalizeEndpoint(endpoint));
        }

        /// <summary>
        /// Performs application-defined tasks associated with freeing, releasing, or resetting unmanaged resources.
        /// </summary>
        public void Dispose()
        {
        }

        /// <summary>Sends chat messages and returns the response.</summary>
        /// <param name="messages">The sequence of chat messages to send.</param>
        /// <param name="options">The chat options with which to configure the request.</param>
        /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
        /// <returns>The response messages generated by the client.</returns>
        /// <exception cref="SimulacrumChatException">The provider returns a failed response or an error envelope.</exception>
        public async Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            this.ValidateOptions(options);

            bool hasFunctionCalls = false;
            CreateResponseOptions responseOptions = OpenAIResponsesConverter.ToResponseCreationOptions(messages, options, this.ModelInfo);
            ClientResult<ResponseResult> response = await this.client.CreateResponseAsync(responseOptions, cancellationToken).ConfigureAwait(false);
            this.ThrowIfFailed(response.Value);

            ChatMessage returnMessage = new ChatMessage(ChatRole.Assistant, new List<AIContent>())
            {
                CreatedAt = response.Value.CreatedAt,
                MessageId = response.Value.Id,
                RawRepresentation = response
            };

            foreach (ResponseItem item in response.Value.OutputItems)
            {
                if (item is MessageResponseItem responseItem)
                {
                    foreach (AIContent aiContent in OpenAIResponsesConverter.ToAIContent(responseItem))
                    {
                        returnMessage.Contents.Add(aiContent);
                    }
                }
                else if (item is ReasoningResponseItem reasoningItem)
                {
                    foreach (AIContent aiContent in OpenAIResponsesConverter.ToAIContent(reasoningItem))
                    {
                        returnMessage.Contents.Add(aiContent);
                    }
                }
                else if (item is FunctionCallResponseItem functionCallItem)
                {
                    AIContent content = OpenAIResponsesConverter.ToAIContent(functionCallItem, response.Value.Status);
                    returnMessage.Contents.Add(content);
                    hasFunctionCalls |= content is FunctionCallContent;
                }
                else if (item is WebSearchCallResponseItem webSearchCallItem)
                {
                    if (OpenAIResponsesConverter.ToAIContent(webSearchCallItem) is { } diagnostic)
                    {
                        returnMessage.Contents.Add(diagnostic);
                    }
                }
                else if (item is FileSearchCallResponseItem fileSearchCallItem)
                {
                    if (OpenAIResponsesConverter.ToAIContent(fileSearchCallItem) is { } diagnostic)
                    {
                        returnMessage.Contents.Add(diagnostic);
                    }
                }
                else if (item.Kind == "openrouter:web_search")
                {
                    // TODO: OpenRouter emits this item which contains nothing but kind
                }
                else
                {
                    throw new SimulacrumChatException(this.ModelInfo, $"Unhandled response item: {item.GetType()}.", null, this.HostingProvider);
                }
            }

            return new ChatResponse(returnMessage)
            {
                CreatedAt = response.Value.CreatedAt,
                ModelId = response.Value.Model,
                ResponseId = response.Value.Id,
                Usage = OpenAIResponsesConverter.ToUsageDetails(response.Value.Usage),
                FinishReason = OpenAIResponsesConverter.ToChatFinishReason(response.Value, hasFunctionCalls),
                AdditionalProperties = OpenAIResponsesConverter.ToAdditionalProperties(response.Value)
            };
        }

        /// <summary>Sends chat messages and streams the response.</summary>
        /// <param name="messages">The sequence of chat messages to send.</param>
        /// <param name="options">The chat options with which to configure the request.</param>
        /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
        /// <returns>The response messages generated by the client.</returns>
        /// <exception cref="SimulacrumChatException">
        /// The provider reports a failure event or a failed terminal response envelope, including after an ordinary completion event.
        /// Normal stream exhaustion occurs before a non-null response.completed or response.incomplete envelope is finalized.
        /// Updates already yielded remain available; premature EOF publishes no buffered function calls, hosted-search diagnostics,
        /// usage or synthetic finish reason. Conversation rollback prevents partial output from entering successful history.
        /// </exception>
        /// <exception cref="OperationCanceledException">Cancellation is requested, including as premature EOF is reported.</exception>
        /// <remarks>
        /// Early disposal releases streaming resources without checking for premature EOF. Enumeration continues after terminal
        /// responses so later provider, parsing and transport failures propagate while previously yielded updates remain available.
        /// </remarks>
        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            this.ValidateOptions(options);

            CreateResponseOptions responseOptions = OpenAIResponsesConverter.ToResponseCreationOptions(messages, options, this.ModelInfo, true);

            DateTimeOffset? createdAt = null;
            string? modelId = null;
            string? responseId = null;
            bool hasTerminalResponse = false;
            SortedDictionary<int, ResponseItem> bufferedItems = new();
            HashSet<int> finalizedSearches = [];
            HashSet<(int OutputIndex, int ContentIndex)> textPartsWithDeltas = [];
            HashSet<(int OutputIndex, int ContentIndex)> completedTextParts = [];
            HashSet<(int OutputIndex, int ContentIndex)> completedRefusalParts = [];

            AsyncStreamingResult<StreamingResponseUpdate> responseUpdates = await this.client.CreateResponseStreamingAsync(responseOptions, cancellationToken);

            await foreach (StreamingResponseUpdate update in responseUpdates)
            {
                if (update is StreamingResponseFailedUpdate failedUpdate)
                {
                    throw this.CreateFailure(failedUpdate.Response?.Error);
                }

                if (update is StreamingResponseErrorUpdate errorUpdate)
                {
                    throw this.CreateFailure(errorUpdate.Code, errorUpdate.Message);
                }

                if (update is StreamingResponseCreatedUpdate responseCreatedUpdate)
                {
                    // This is very first update. Capture model and message ids
                    createdAt = responseCreatedUpdate.Response.CreatedAt;
                    modelId = responseCreatedUpdate.Response.Model;
                    responseId = responseCreatedUpdate.Response.Id;
                    continue;
                }

                if (update is StreamingResponseReasoningSummaryTextDeltaUpdate reasoningUpdate)
                {
                    if (!string.IsNullOrEmpty(reasoningUpdate.Delta))
                    {
                        yield return new ChatResponseUpdate(
                            ChatRole.Assistant,
                            new List<AIContent> { new TextReasoningContent(reasoningUpdate.Delta) })
                        {
                            CreatedAt = createdAt,
                            ModelId = modelId,
                            ResponseId = responseId
                        };
                    }
                }

                if (update is StreamingResponseReasoningSummaryPartDoneUpdate or StreamingResponseReasoningSummaryPartAddedUpdate)
                {
                    // Add a new line to separate reasoning summary parts
                    yield return new ChatResponseUpdate(
                        ChatRole.Assistant,
                        new List<AIContent> { new TextReasoningContent(Environment.NewLine) })
                    {
                        CreatedAt = createdAt,
                        ModelId = modelId,
                        ResponseId = responseId
                    };
                }

                if (update is StreamingResponseOutputTextDeltaUpdate textUpdate)
                {
                    var key = (textUpdate.OutputIndex, textUpdate.ContentIndex);
                    if (!string.IsNullOrEmpty(textUpdate.Delta) && !completedTextParts.Contains(key))
                    {
                        textPartsWithDeltas.Add(key);
                        yield return new ChatResponseUpdate(ChatRole.Assistant,
                            [new TextContent(textUpdate.Delta)
                            {
                                AdditionalProperties = TextPartProperties(key.OutputIndex, key.ContentIndex)
                            }])
                        {
                            CreatedAt = createdAt,
                            ModelId = modelId,
                            ResponseId = responseId
                        };
                    }

                    continue;
                }

                if (update is StreamingResponseOutputItemDoneUpdate outputItemDoneUpdate)
                {
                    if (outputItemDoneUpdate.Item is MessageResponseItem messageItem)
                    {
                        // Item completion is authoritative for text, annotations and refusal placement.
                        List<AIContent> completedContents = [];
                        List<AIContent> converted = OpenAIResponsesConverter.ToAIContent(messageItem);
                        for (int contentIndex = 0; contentIndex < converted.Count; contentIndex++)
                        {
                            AIContent content = converted[contentIndex];
                            var key = (OutputIndex: outputItemDoneUpdate.OutputIndex, ContentIndex: contentIndex);
                            if (content is ErrorContent && completedRefusalParts.Add(key))
                            {
                                completedContents.Add(content);
                            }
                            else if (content is TextContent text && messageItem.Content[contentIndex].Kind == ResponseContentPartKind.OutputText &&
                                completedTextParts.Add(key))
                            {
                                text.AdditionalProperties = TextPartProperties(key.OutputIndex, key.ContentIndex);
                                text.AdditionalProperties["openai.responses.completed_text"] = text.Text;
                                if (textPartsWithDeltas.Contains(key)) text.Text = string.Empty;
                                completedContents.Add(text);
                            }
                        }

                        if (completedContents.Count > 0)
                        {
                            yield return new ChatResponseUpdate(ChatRole.Assistant, completedContents)
                            {
                                CreatedAt = createdAt,
                                ModelId = modelId,
                                ResponseId = responseId
                            };
                        }
                    }

                    if (outputItemDoneUpdate.Item is ReasoningResponseItem reasoningItem)
                    {
                        // Keep the original item for replay, without repeating summary deltas.
                        yield return new ChatResponseUpdate(ChatRole.Assistant,
                            [new TextReasoningContent(null)
                            {
                                ProtectedData = reasoningItem.EncryptedContent,
                                RawRepresentation = reasoningItem
                            }])
                        {
                            CreatedAt = createdAt,
                            ModelId = modelId,
                            ResponseId = responseId
                        };
                    }

                    if (outputItemDoneUpdate.Item is FunctionCallResponseItem)
                    {
                        bufferedItems[outputItemDoneUpdate.OutputIndex] = outputItemDoneUpdate.Item;
                    }
                    else if (outputItemDoneUpdate.Item is WebSearchCallResponseItem or FileSearchCallResponseItem &&
                        !finalizedSearches.Contains(outputItemDoneUpdate.OutputIndex))
                    {
                        bufferedItems[outputItemDoneUpdate.OutputIndex] = outputItemDoneUpdate.Item;
                    }

                    continue;
                }

                ResponseResult? terminalResponse = update switch
                {
                    StreamingResponseIncompleteUpdate incompleteUpdate => incompleteUpdate.Response,
                    StreamingResponseCompletedUpdate completedUpdate => completedUpdate.Response,
                    _ => null
                };
                if (terminalResponse is not null)
                {
                    ChatResponseUpdate terminalUpdate = this.CreateTerminalUpdate(terminalResponse, bufferedItems, finalizedSearches, createdAt, modelId, responseId);
                    hasTerminalResponse = true;
                    yield return terminalUpdate;
                }
            }

            if (!hasTerminalResponse)
            {
                cancellationToken.ThrowIfCancellationRequested();
                throw new SimulacrumChatException(this.ModelInfo,
                    "OpenAI Responses stream ended before receiving response.completed or response.incomplete.", null, this.HostingProvider);
            }
        }

        /// <summary>
        /// Creates metadata that identifies a text part's output item and content indices.
        /// </summary>
        private static AdditionalPropertiesDictionary TextPartProperties(int outputIndex, int contentIndex) => new()
        {
            ["openai.responses.output_index"] = outputIndex,
            ["openai.responses.content_index"] = contentIndex
        };

        /// <summary>Asks the chat client for an object of the specified type.</summary>
        /// <param name="serviceType">The type of object being requested.</param>
        /// <param name="serviceKey">An optional key that can be used to help identify the target service.</param>
        /// <returns>The found object, otherwise 'null'.</returns>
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

            if (serviceType == typeof(IModelInfo))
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

        /// <summary>
        /// Finalizes buffered calls and search diagnostics and creates the terminal update with usage and completion metadata.
        /// </summary>
        private ChatResponseUpdate CreateTerminalUpdate(ResponseResult response,
            SortedDictionary<int, ResponseItem> bufferedItems, HashSet<int> finalizedSearches,
            DateTimeOffset? createdAt, string? modelId, string? responseId)
        {
            this.ThrowIfFailed(response);

            for (int index = 0; index < response.OutputItems.Count; index++)
            {
                // Terminal output is authoritative even when it replaces a buffered item with another kind.
                if (response.OutputItems[index] is FunctionCallResponseItem or WebSearchCallResponseItem or FileSearchCallResponseItem)
                {
                    bufferedItems[index] = response.OutputItems[index];
                }
                else bufferedItems.Remove(index);
            }

            List<AIContent> contents = [];
            bool hasFunctionCalls = false;
            foreach (var (index, item) in bufferedItems)
            {
                if (item is FunctionCallResponseItem call)
                {
                    AIContent content = OpenAIResponsesConverter.ToAIContent(call, response.Status);
                    contents.Add(content);
                    hasFunctionCalls |= content is FunctionCallContent;
                }
                else if (finalizedSearches.Add(index))
                {
                    // Successful searches are finalized too, suppressing earlier or redundant unfinished copies.
                    ErrorContent? diagnostic = item switch
                    {
                        WebSearchCallResponseItem web => OpenAIResponsesConverter.ToAIContent(web),
                        FileSearchCallResponseItem file => OpenAIResponsesConverter.ToAIContent(file),
                        _ => null
                    };
                    if (diagnostic is not null) contents.Add(diagnostic);
                }
            }
            bufferedItems.Clear();

            if (OpenAIResponsesConverter.ToUsageDetails(response.Usage) is { } usage)
            {
                contents.Add(new UsageContent { Details = usage });
            }
            return new ChatResponseUpdate
            {
                Role = ChatRole.Assistant,
                FinishReason = OpenAIResponsesConverter.ToChatFinishReason(response, hasFunctionCalls),
                Contents = contents,
                AdditionalProperties = OpenAIResponsesConverter.ToAdditionalProperties(response),
                CreatedAt = createdAt,
                ModelId = modelId,
                ResponseId = responseId
            };
        }

        /// <summary>
        /// Throws a model-specific chat exception when the provider reports response failure or an error.
        /// </summary>
        private void ThrowIfFailed(ResponseResult response)
        {
            if (response.Status == ResponseStatus.Failed || response.Error is not null)
            {
                throw this.CreateFailure(response.Error);
            }
        }

        /// <summary>
        /// Creates a model-specific chat exception from the provider's response error.
        /// </summary>
        private SimulacrumChatException CreateFailure(ResponseError? error)
            => this.CreateFailure(error?.Code.ToString(), error?.Message);

        /// <summary>
        /// Creates a chat exception that retains the provider's error code and message.
        /// </summary>
        private SimulacrumChatException CreateFailure(string? code, string? message)
        {
            string description = "OpenAI Responses provider reported a failure.";
            if (!string.IsNullOrWhiteSpace(code))
            {
                description += $" Code: {code}.";
            }

            if (!string.IsNullOrWhiteSpace(message))
            {
                description += $" Message: {message}";
            }

            SimulacrumChatException failure = new(this.ModelInfo, description, null, this.HostingProvider);
            if (code is not null)
            {
                failure.Data["openai.responses.error_code"] = code;
            }

            if (message is not null)
            {
                failure.Data["openai.responses.error_message"] = message;
            }

            return failure;
        }

        /// <summary>
        /// Creates OpenAI responses client.
        /// </summary>
        /// <param name="apiKey">API key.</param>
        /// <param name="endpoint">Endpoint URI or null.</param>
        /// <returns>OpenAI responses client instance.</returns>
        private static ResponsesClient CreateResponsesClient(string apiKey, Uri? endpoint)
        {
            OpenAIClientOptions options = endpoint is null
                ? new OpenAIClientOptions { NetworkTimeout = RequestTimeout, RetryPolicy = new ClientRetryPolicy() }
                : new OpenAIClientOptions { Endpoint = endpoint, NetworkTimeout = RequestTimeout, RetryPolicy = new ClientRetryPolicy() };

            OpenAIClient openAIClient = new OpenAIClient(new ApiKeyCredential(apiKey), options);
            return openAIClient.GetResponsesClient();
        }
    }
}
