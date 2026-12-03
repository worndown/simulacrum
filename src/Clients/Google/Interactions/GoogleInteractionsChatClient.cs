using System.Runtime.CompilerServices;
using System.Text;
using Google.GenAI;
using Google.GenAI.Types;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Services;
using Simulacrum.AI.Utilities;
using GoogleFinishReason = Google.GenAI.Types.FinishReason;
using Type = System.Type;

namespace Simulacrum.AI.Clients.Google.Interactions
{
    /// <summary>
    /// Chat client for Gemini's generateContent API, implemented using the Google GenAI SDK.
    /// </summary>
    /// <remarks>
    /// Completion metadata and usage are retained even when no content is supplied. Prompt feedback
    /// with no candidates signals a blocked request and produces <see cref="ChatFinishReason.ContentFilter"/>.
    /// Response-level additional properties expose supplied diagnostics: <c>google.finish_reason</c>
    /// is the exact SDK wire string, <c>google.finish_message</c> is the original candidate message,
    /// <c>google.safety_ratings</c> is the native candidate safety-rating list, and
    /// <c>google.prompt_feedback</c> is the native prompt-feedback object, including its reason,
    /// message, and ratings. Missing diagnostics are omitted.
    /// Function calls without a nonempty provider ID receive an opaque internal correlation ID.
    /// Content-level <c>google.function_call_id</c> retains the original nullable provider ID for replay
    /// after serialization; callers use the internal <c>CallId</c> for results.
    /// Nonempty ordinary and reasoning text parts are preserved exactly, including whitespace-only
    /// parts and whitespace at stream boundaries. Grounding and citation snapshots, including supplied
    /// empty objects, are retained in ordered <c>google.grounding_metadata</c> and
    /// <c>google.citation_metadata</c> response properties. Google Search queries and web sources use
    /// informational search content; the latest non-null entry point is retained verbatim under
    /// <c>google.search_entry_point</c> on the search result. Grounding byte offsets become UTF-16
    /// spans on the referenced ordinary text; legacy answer indices are rebased per affected part.
    /// Invalid or ambiguous associations retain spanless citations and original serializable metadata.
    /// Hosted code calls and results preserve nonempty provider IDs; ID-less results match pending
    /// ID-less calls in invocation order, including SDK continuation and recovery. Content-level
    /// <c>google.executable_code</c> and <c>google.code_execution_result</c> retain the original SDK
    /// payloads for replay after serialization. Every supplied execution result is retained, including
    /// results without output; supplied non-success outcomes become <see cref="ErrorContent"/>.
    /// Genuine filtering outcomes map to <see cref="ChatFinishReason.ContentFilter"/>; other provider
    /// errors and unknown nonblank outcomes retain their exact native string as a custom finish reason.
    /// Returned function calls promote only missing, STOP, or FINISH_REASON_UNSPECIFIED status to
    /// <see cref="ChatFinishReason.ToolCalls"/>. Provider errors, filtering, and token limits take precedence.
    /// </remarks>
    public sealed class GoogleInteractionsChatClient : ChatClientBase, IChatClient
    {
        private readonly Client client;

        /// <summary>
        /// Initializes the Google adapter with an SDK client and model information.
        /// </summary>
        internal GoogleInteractionsChatClient(Client client, IModelInfo modelInfo)
            : base(modelInfo, Provider.Google, new Uri("https://generativelanguage.googleapis.com/"))
        {
            this.client = client;
        }

        /// <summary>
        /// Initializes a new instance of the GoogleInteractionsChatClient class.
        /// </summary>
        /// <param name="apiKey">Gemini API key.</param>
        /// <param name="modelInfo">Model info.</param>
        /// <exception cref="ArgumentException"></exception>
        public GoogleInteractionsChatClient(string apiKey, IModelInfo modelInfo)
            : base(modelInfo, Provider.Google, new Uri("https://generativelanguage.googleapis.com/"))
        {
            if (string.IsNullOrEmpty(apiKey))
            {
                throw new ArgumentException("Missing Gemini API key.", nameof(apiKey));
            }

            this.client = new Client(vertexAI: false, apiKey: apiKey);
        }

        /// <summary>
        /// Performs application-defined tasks associated with freeing, releasing, or resetting unmanaged resources.
        /// </summary>
        public void Dispose()
        {
            this.client.Dispose();
        }

        /// <summary>Sends chat messages and returns the response.</summary>
        /// <param name="messages">The sequence of chat messages to send.</param>
        /// <param name="options">The chat options with which to configure the request.</param>
        /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
        /// <returns>The response messages generated by the client.</returns>
        public async Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            this.ValidateOptions(options);

            // Prepare request
            (List<Content> contents, GenerateContentConfig config) = GoogleInteractionsConverter.CreateRequest(this.ModelInfo, messages, options);
            
            // Generate response
            GenerateContentResponse generatedResponse =
                await this.client.Models.GenerateContentAsync(this.ModelInfo.Id, contents, config, cancellationToken).ConfigureAwait(false);

            // Convert response
            List<AIContent> aiContents = [];
            GoogleAttributionAccumulator attribution = new(streaming: false);
            ResponseDetails responseDetails = this.PopulateResponseContents(generatedResponse, aiContents, attribution, new Queue<string>());
            AdditionalPropertiesDictionary? properties = responseDetails.AdditionalProperties;
            attribution.Complete(aiContents, ref properties);

            // Return response
            return new ChatResponse(new ChatMessage(ChatRole.Assistant, aiContents))
            {
                ModelId = this.ModelInfo.Id,
                CreatedAt = generatedResponse.CreateTime ?? DateTimeOffset.UtcNow,
                ResponseId = generatedResponse.ResponseId,
                FinishReason = ResolveFinishReason(responseDetails, responseDetails.HasFunctionCalls),
                Usage = responseDetails.UsageDetails,
                AdditionalProperties = properties
            };
        }

        /// <summary>Sends chat messages and streams the response.</summary>
        /// <param name="messages">The sequence of chat messages to send.</param>
        /// <param name="options">The chat options with which to configure the request.</param>
        /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
        /// <returns>The response messages generated by the client.</returns>
        /// <remarks>
        /// Supplied diagnostics accumulate across events; absent values do not erase earlier values.
        /// The latest supplied usage contains the SDK's cumulative totals, including continuation requests,
        /// and is emitted once with the diagnostics on the terminal update after SDK enumeration completes.
        /// Events without usage leave retained counts unchanged. If usage is never supplied, the terminal
        /// update retains the existing empty <see cref="UsageDetails"/> behavior.
        /// Normal SDK exhaustion requires a native terminal finish reason or prompt feedback without
        /// candidates; otherwise the stream throws <see cref="SimulacrumChatException"/> after any delivered content.
        /// The latest completion-bearing first-candidate outcome determines the terminal reason. Later
        /// missing, unspecified, or continuation status cannot erase it. Function-call presence accumulates
        /// independently, and blank native values retain diagnostics without a normalized finish reason.
        /// Text is delivered immediately. After successful SDK exhaustion and disposal, attribution is
        /// published in empty completion carriers followed by one informational search pair and the
        /// terminal usage update. Use <see cref="StreamingResponseExtensions.ToChatResponseWithRawRepresentation"/>
        /// (also used by Conversation) for exact fragment association and replay. Standard SDK aggregation
        /// preserves display text and attribution content. Previously delivered updates are never mutated.
        /// </remarks>
        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            this.ValidateOptions(options);

            // Prepare request
            (List<Content> contents, GenerateContentConfig config) = GoogleInteractionsConverter.CreateRequest(this.ModelInfo, messages, options);

            // Generate response
            var contentStream = this.client.Models.GenerateContentStreamAsync(
                this.ModelInfo.Id,
                contents,
                config).WithCancellation(cancellationToken).ConfigureAwait(false);

            ResponseDetails? completionDetails = null;
            bool hasProviderCompletion = false;
            bool hasFunctionCalls = false;
            string? modelId = null;
            string? responseId = null;
            DateTimeOffset? createdAt = null;
            UsageDetails? usageDetails = null;
            AdditionalPropertiesDictionary? additionalProperties = null;
            GoogleAttributionAccumulator attribution = new(streaming: true);
            Queue<string> pendingCodeCalls = new();

            // Process streaming updates
            await foreach (GenerateContentResponse generatedResponse in contentStream)
            {
                if (modelId is null)
                {
                    modelId = !string.IsNullOrWhiteSpace(generatedResponse.ModelVersion) ? generatedResponse.ModelVersion : this.ModelInfo.Id;
                    responseId = generatedResponse.ResponseId;
                    createdAt = generatedResponse.CreateTime ?? DateTimeOffset.UtcNow;
                }

                List<AIContent> aiContents = new List<AIContent>();
                ResponseDetails responseDetails = this.PopulateResponseContents(generatedResponse, aiContents, attribution, pendingCodeCalls);
                if (responseDetails.UsageDetails is { } suppliedUsage)
                {
                    usageDetails = suppliedUsage;
                }
                if (responseDetails.AdditionalProperties is { } suppliedProperties)
                {
                    additionalProperties ??= new();
                    foreach ((string key, object? value) in suppliedProperties)
                    {
                        additionalProperties[key] = value;
                    }
                }
                hasProviderCompletion |= responseDetails.HasProviderCompletion;
                hasFunctionCalls |= responseDetails.HasFunctionCalls;
                if (responseDetails.HasProviderCompletion)
                {
                    completionDetails = responseDetails;
                }

                if (aiContents.Count > 0)
                {
                    yield return new ChatResponseUpdate(ChatRole.Assistant, aiContents)
                    {
                        ResponseId = responseId,
                        ModelId = modelId,
                        CreatedAt = createdAt
                    };
                }
            }

            // Validate only after normal SDK enumeration and disposal, leaving recovery and early disposal intact.
            cancellationToken.ThrowIfCancellationRequested();
            if (!hasProviderCompletion)
            {
                throw new SimulacrumChatException(this.ModelInfo,
                    "Google generateContent stream ended before receiving a terminal finish reason or blocked-prompt completion.",
                    null, this.HostingProvider);
            }

            List<AIContent> completedAttribution = [];
            attribution.Complete(completedAttribution, ref additionalProperties);
            cancellationToken.ThrowIfCancellationRequested();
            if (completedAttribution.Count > 0)
                yield return new ChatResponseUpdate(ChatRole.Assistant, completedAttribution)
                {
                    ResponseId = responseId,
                    ModelId = modelId,
                    CreatedAt = createdAt
                };

            cancellationToken.ThrowIfCancellationRequested();
            // Resolve only after normal SDK completion; provisional calls cannot mask a provider outcome.
            yield return new ChatResponseUpdate(ChatRole.Assistant, [new UsageContent(usageDetails ?? new UsageDetails())])
            {
                ResponseId = responseId,
                ModelId = modelId,
                CreatedAt = createdAt,
                FinishReason = ResolveFinishReason(completionDetails!, hasFunctionCalls),
                AdditionalProperties = additionalProperties
            };
        }

        /// <summary>Asks the <see cref="T:Microsoft.Extensions.AI.IChatClient" /> for an object of the specified type <paramref name="serviceType" />.</summary>
        /// <param name="serviceType">The type of object being requested.</param>
        /// <param name="serviceKey">An optional key that can be used to help identify the target service.</param>
        /// <returns>The found object, otherwise <see langword="null" />.</returns>
        /// <exception cref="T:System.ArgumentNullException"><paramref name="serviceType" /> is <see langword="null" />.</exception>
        /// <remarks>
        /// The purpose of this method is to allow for the retrieval of strongly typed services that might be provided by the <see cref="T:Microsoft.Extensions.AI.IChatClient" />,
        /// including itself or any services it might be wrapping. For example, to access the <see cref="T:Microsoft.Extensions.AI.ChatClientMetadata" /> for the instance,
        /// <see cref="M:Microsoft.Extensions.AI.IChatClient.GetService(System.Type,System.Object)" /> may be used to request it.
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
        /// Converts the first response candidate into content while collecting completion, usage, and attribution details.
        /// </summary>
        private ResponseDetails PopulateResponseContents(
            GenerateContentResponse googleResponse,
            IList<AIContent> responseContents,
            GoogleAttributionAccumulator attribution,
            Queue<string> pendingCodeCalls)
        {
            ResponseDetails responseDetails = new ResponseDetails();
            attribution.Observe(googleResponse);

            AddDiagnosticIfPresent("google.prompt_feedback", googleResponse.PromptFeedback);
            if (googleResponse.UsageMetadata is { } usageMetadata)
            {
                responseDetails.UsageDetails = GoogleInteractionsConverter.ConvertUsageDetails(usageMetadata);
            }

            // Populate the response messages. There should only be at most one candidate, but if there are more, ignore all but the first.
            if (googleResponse.Candidates is { Count: > 0 } &&
                googleResponse.Candidates[0] is { } candidate)
            {
                // Completion metadata is independent of whether the candidate contains any content.
                responseDetails.NativeFinishReason = candidate.FinishReason;
                responseDetails.FinishReason = GoogleInteractionsConverter.ConvertFinishReason(candidate.FinishReason);
                AddDiagnosticIfPresent("google.finish_reason", candidate.FinishReason?.ToString());
                AddDiagnosticIfPresent("google.finish_message", candidate.FinishMessage);
                AddDiagnosticIfPresent("google.safety_ratings", candidate.SafetyRatings);

                // Convert all the response content parts to AIContent
                if (candidate.Content?.Parts is { } parts)
                {
                    for (int partIndex = 0; partIndex < parts.Count; partIndex++)
                    {
                        Part part = parts[partIndex];
                        AIContent? content = null;

                        if (!string.IsNullOrEmpty(part.Text))
                        {
                            content = part.Thought is true ?
                              new TextReasoningContent(part.Text) :
                              new TextContent(part.Text);
                        }
                        else if (part.InlineData is { } inlineData)
                        {
                            content = new DataContent(inlineData.Data, inlineData.MimeType ?? "application/octet-stream")
                            {
                                Name = inlineData.DisplayName,
                            };
                        }
                        else if (part.FileData is { FileUri: not null } fileData)
                        {
                            content = new UriContent(new Uri(fileData.FileUri), fileData.MimeType ?? "application/octet-stream");
                        }
                        else if (part.FunctionCall is { Name: not null } functionCall)
                        {
                            content = new FunctionCallContent(
                                string.IsNullOrEmpty(functionCall.Id) ? Guid.NewGuid().ToString("N") : functionCall.Id,
                                functionCall.Name,
                                JsonUtil.NormalizeArguments(functionCall.Args!))
                            {
                                AdditionalProperties = new()
                                {
                                    [GoogleInteractionsConverter.FunctionCallIdProperty] = functionCall.Id
                                }
                            };
                            responseDetails.HasFunctionCalls = true;
                        }
                        else if (part.FunctionResponse is { } functionResponse)
                        {
                            content = new FunctionResultContent(
                              functionResponse.Id ?? "",
                              functionResponse.Response?.TryGetValue("output", out object? output) is true
                                  ? output
                                  : functionResponse.Response?.TryGetValue("error", out object? error) is true
                                      ? error
                                      : null);
                        }
                        else if (part.ExecutableCode is { Code: not null } executableCode)
                        {
                            string? callId = executableCode.Id;
                            if (string.IsNullOrEmpty(callId))
                            {
                                callId = Guid.NewGuid().ToString("N");
                                pendingCodeCalls.Enqueue(callId);
                            }
                            content = new CodeInterpreterToolCallContent(callId)
                            {
                                Inputs = [new DataContent(Encoding.UTF8.GetBytes(executableCode.Code),
                                    executableCode.Language == Language.Python ? "text/x-python" : "text/x-source-code")],
                                AdditionalProperties = new()
                                {
                                    [GoogleInteractionsConverter.ExecutableCodeProperty] = executableCode
                                }
                            };
                        }
                        else if (part.CodeExecutionResult is { } codeExecutionResult)
                        {
                            string? resultId = codeExecutionResult.Id;
                            if (string.IsNullOrEmpty(resultId))
                            {
                                resultId = pendingCodeCalls.TryDequeue(out string? pendingId)
                                    ? pendingId : Guid.NewGuid().ToString("N");
                            }
                            List<AIContent> outputs = [];
                            if (codeExecutionResult.Outcome == Outcome.OutcomeOk)
                            {
                                if (codeExecutionResult.Output is { } output) outputs.Add(new TextContent(output));
                            }
                            else if (codeExecutionResult.Outcome is not null || codeExecutionResult.Output is not null)
                            {
                                outputs.Add(new ErrorContent(codeExecutionResult.Output ?? "")
                                {
                                    ErrorCode = codeExecutionResult.Outcome?.ToString() ?? ""
                                });
                            }
                            content = new CodeInterpreterToolResultContent(resultId)
                            {
                                Outputs = outputs,
                                AdditionalProperties = new()
                                {
                                    [GoogleInteractionsConverter.CodeExecutionResultProperty] = codeExecutionResult
                                }
                            };
                        }

                        attribution.AddPart(part, partIndex, content);
                        if (content is not null)
                        {
                            content.RawRepresentation = part;
                            responseContents.Add(content);
                        }

                        if (part.ThoughtSignature is { } thoughtSignature)
                        {
                            responseContents.Add(new TextReasoningContent(null)
                            {
                                ProtectedData = Convert.ToBase64String(thoughtSignature),
                            });
                        }
                    }
                }
            }
            else if (googleResponse.Candidates is null or { Count: 0 } && googleResponse.PromptFeedback is not null)
            {
                // The SDK documents prompt feedback with no candidates as the blocked-request signal,
                // even when the feedback does not include a specific block reason.
                responseDetails.IsBlockedPromptCompletion = true;
                responseDetails.FinishReason = ChatFinishReason.ContentFilter;
            }

            return responseDetails;

            void AddDiagnosticIfPresent(string key, object? value)
            {
                if (value is not null)
                {
                    (responseDetails.AdditionalProperties ??= new())[key] = value;
                }
            }
        }

        /// <summary>
        /// Resolves the normalized finish reason, recognizing function calls when no stronger completion reason applies.
        /// </summary>
        private static ChatFinishReason? ResolveFinishReason(ResponseDetails details, bool hasFunctionCalls)
        {
            return hasFunctionCalls && !details.IsBlockedPromptCompletion &&
                (details.NativeFinishReason is null || details.NativeFinishReason == GoogleFinishReason.Stop ||
                    details.NativeFinishReason == GoogleFinishReason.FinishReasonUnspecified)
                ? ChatFinishReason.ToolCalls : details.FinishReason;
        }

        /// <summary>
        /// Collects completion state, usage, and provider diagnostics from a Google response.
        /// </summary>
        private record ResponseDetails
        {
            /// <summary>
            /// Gets or sets the finish reason supplied by the Google candidate.
            /// </summary>
            public GoogleFinishReason? NativeFinishReason { get; set; }

            /// <summary>
            /// Gets or sets whether prompt feedback without candidates indicates a blocked request.
            /// </summary>
            public bool IsBlockedPromptCompletion { get; set; }

            /// <summary>
            /// Gets or sets whether the response contains function calls.
            /// </summary>
            public bool HasFunctionCalls { get; set; }

            /// <summary>
            /// Gets whether the provider has reported a blocked prompt or a terminal candidate finish reason.
            /// </summary>
            public bool HasProviderCompletion => this.IsBlockedPromptCompletion ||
                this.NativeFinishReason is { } reason &&
                reason != GoogleFinishReason.FinishReasonUnspecified && reason != GoogleFinishReason.Continuation;

            /// <summary>
            /// Gets or sets the normalized chat finish reason.
            /// </summary>
            public ChatFinishReason? FinishReason { get; set; }

            /// <summary>
            /// Gets or sets the token usage converted from provider metadata.
            /// </summary>
            public UsageDetails? UsageDetails { get; set; }

            /// <summary>
            /// Gets or sets the provider diagnostics retained with the response.
            /// </summary>
            public AdditionalPropertiesDictionary? AdditionalProperties { get; set; }
        }
    }
}
