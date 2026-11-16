using System.Diagnostics;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Chat.Context;

namespace Simulacrum.AI.Chat
{
    /// <summary>
    /// Pure domain model for a chat conversation. Manages an append-only message list and
    /// drives chat completions, including the auto-invoke tool-calling loop. Not thread-safe:
    /// callers must serialize access; <see cref="CompleteAsync"/> and
    /// <see cref="CompleteStreamingAsync"/> must not be invoked concurrently on one instance.
    /// </summary>
    public class Conversation : IConversation
    {
        private readonly List<ChatMessage> messages;
        private readonly TimeProvider timeProvider;
        private IReadOnlyList<ChatResponse> lastTurnResponses = Array.Empty<ChatResponse>();

        /// <summary>
        /// Creates a new, empty conversation in the given folder (root by default).
        /// </summary>
        public Conversation(IChatClient chatClient, TimeProvider? timeProvider = null, string path = ConversationPath.Root)
        {
            ArgumentNullException.ThrowIfNull(chatClient);
            ConversationPath.Validate(path);
            this.ChatClient = chatClient;
            this.timeProvider = timeProvider ?? TimeProvider.System;
            this.messages = new List<ChatMessage>();

            this.Id = Guid.NewGuid();
            this.Path = path;
            this.CreatedAt = this.timeProvider.GetUtcNow();
            this.UpdatedAt = this.CreatedAt;
        }

        /// <summary>
        /// Rehydrates an existing conversation loaded from the store.
        /// </summary>
        public Conversation(
            Guid id,
            string? name,
            string path,
            DateTimeOffset createdAt,
            DateTimeOffset updatedAt,
            bool isFavorite,
            bool isArchived,
            IEnumerable<ChatMessage> messages,
            IChatClient chatClient,
            TimeProvider? timeProvider = null)
        {
            ArgumentNullException.ThrowIfNull(messages);
            ArgumentNullException.ThrowIfNull(chatClient);
            ConversationPath.Validate(path);
            this.ChatClient = chatClient;
            this.timeProvider = timeProvider ?? TimeProvider.System;
            this.messages = new List<ChatMessage>(messages);

            this.Id = id;
            this.Name = name;
            this.Path = path;
            this.CreatedAt = createdAt;
            this.UpdatedAt = updatedAt;
            this.IsFavorite = isFavorite;
            this.IsArchived = isArchived;
        }

        /// <inheritdoc />
        public Guid Id { get; }

        /// <inheritdoc />
        public string? Name { get; }

        /// <inheritdoc />
        public string Path { get; }

        /// <inheritdoc />
        public DateTimeOffset CreatedAt { get; }

        /// <inheritdoc />
        public DateTimeOffset UpdatedAt { get; private set; }

        /// <inheritdoc />
        public bool IsFavorite { get; }

        /// <inheritdoc />
        public bool IsArchived { get; }

        /// <inheritdoc />
        public IReadOnlyList<ChatMessage> Messages => this.messages.AsReadOnly();

        /// <inheritdoc />
        public IChatClient ChatClient { get; }

        /// <inheritdoc />
        public bool AutoInvokeTools { get; set; } = true;

        /// <inheritdoc />
        public int MaxToolRoundtrips { get; set; } = 10;

        /// <inheritdoc />
        public IChatContextBuilder? ContextBuilder { get; set; }

        /// <summary>
        /// The <see cref="ChatResponse"/> instances produced by the most recently completed
        /// turn (one per model call). Valid only immediately after a turn completes; consumed
        /// by the service layer to record per-call usage. Single-threaded by contract.
        /// </summary>
        internal IReadOnlyList<ChatResponse> LastTurnResponses => this.lastTurnResponses;

        /// <inheritdoc />
        public async Task<IReadOnlyList<ChatResponse>> CompleteAsync(
            ChatMessage userMessage,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(userMessage);

            int rollbackCount = this.messages.Count;
            List<ChatResponse> responses = new List<ChatResponse>();
            try
            {
                this.messages.Add(userMessage);

                // Shape the completed-turn history once for this turn (e.g. strip reasoning, compact).
                IReadOnlyList<ChatMessage>? history = await this.ShapeHistoryAsync(rollbackCount, options, cancellationToken).ConfigureAwait(false);

                if (this.AutoInvokeTools)
                {
                    await this.RunToolLoopAsync(history, rollbackCount, options, responses, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    ChatResponse response = await this.ChatClient
                        .GetResponseAsync(this.ComposeRequest(history, rollbackCount), options, cancellationToken)
                        .ConfigureAwait(false);
                    responses.Add(response);
                    this.AppendResponseMessages(response);
                }

                this.UpdatedAt = this.timeProvider.GetUtcNow();
                this.lastTurnResponses = responses;
                return responses;
            }
            catch
            {
                // Rollback: remove every message appended during this turn (user message and
                // all tool-loop messages). A single truncate covers the whole turn because all
                // appends happened after the snapshot. Covers both failure and cancellation.
                this.TruncateTo(rollbackCount);
                throw;
            }
        }

        /// <inheritdoc />
        public async IAsyncEnumerable<ChatResponseUpdate> CompleteStreamingAsync(
            ChatMessage userMessage,
            ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(userMessage);

            int rollbackCount = this.messages.Count;
            List<ChatResponseUpdate> updates = new List<ChatResponseUpdate>();

            this.messages.Add(userMessage);

            // Drive the enumerator manually so we can both yield updates and roll back on
            // failure/cancellation (you cannot yield from inside a catch clause).
            IAsyncEnumerator<ChatResponseUpdate> enumerator;
            try
            {
                IReadOnlyList<ChatMessage>? history = await this.ShapeHistoryAsync(rollbackCount, options, cancellationToken).ConfigureAwait(false);
                enumerator = this.ChatClient
                    .GetStreamingResponseAsync(this.ComposeRequest(history, rollbackCount), options, cancellationToken)
                    .GetAsyncEnumerator(cancellationToken);
            }
            catch
            {
                this.TruncateTo(rollbackCount);
                throw;
            }

            try
            {
                while (true)
                {
                    ChatResponseUpdate update;
                    try
                    {
                        if (!await enumerator.MoveNextAsync().ConfigureAwait(false))
                        {
                            break;
                        }

                        update = enumerator.Current;
                    }
                    catch
                    {
                        // Discard partial content and roll back the user message.
                        this.TruncateTo(rollbackCount);
                        throw;
                    }

                    updates.Add(update);
                    yield return update;
                }
            }
            finally
            {
                await enumerator.DisposeAsync().ConfigureAwait(false);
            }

            // Stream completed successfully: reassemble the final response (possibly multiple
            // messages) and append each in order. Streaming is always manual tool mode, so any
            // tool calls are surfaced to the caller, not invoked here.
            ChatResponse finalResponse = updates.ToChatResponseWithRawRepresentation();
            this.AppendResponseMessages(finalResponse);
            this.UpdatedAt = this.timeProvider.GetUtcNow();
            this.lastTurnResponses = [finalResponse];
        }

        /// <summary>
        /// Runs the auto-invoke tool-calling loop: repeatedly calls the model, appends each response,
        /// invokes any returned tool calls and feeds their results back, until the model returns no
        /// further calls or <see cref="MaxToolRoundtrips"/> is reached.
        /// </summary>
        private async Task RunToolLoopAsync(
            IReadOnlyList<ChatMessage>? history,
            int turnStart,
            ChatOptions? options,
            List<ChatResponse> responses,
            CancellationToken cancellationToken)
        {
            int toolRounds = 0;
            while (true)
            {
                ChatResponse response = await this.ChatClient
                    .GetResponseAsync(this.ComposeRequest(history, turnStart), options, cancellationToken)
                    .ConfigureAwait(false);
                responses.Add(response);
                this.AppendResponseMessages(response);

                List<FunctionCallContent> functionCalls = response.Messages
                    .SelectMany(static m => m.Contents)
                    .OfType<FunctionCallContent>()
                    .ToList();

                if (functionCalls.Count == 0)
                {
                    break; // Final text response — no tool calls.
                }

                if (toolRounds >= this.MaxToolRoundtrips)
                {
                    // Limit reached: leave the last assistant message (which may contain tool
                    // calls) appended and stop.
                    break;
                }

                foreach (FunctionCallContent call in functionCalls)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    FunctionResultContent result = await InvokeToolAsync(call, options, cancellationToken).ConfigureAwait(false);
                    this.messages.Add(new ChatMessage(ChatRole.Tool, new List<AIContent> { result }));
                }

                toolRounds++;
            }
        }

        /// <summary>
        /// Invokes a single tool call against the matching <see cref="AIFunction"/> in
        /// <paramref name="options"/>, returning its <see cref="FunctionResultContent"/>. A missing tool
        /// or a thrown exception is captured in the result so the model can react; cancellation
        /// propagates as a turn-level failure.
        /// </summary>
        private static async Task<FunctionResultContent> InvokeToolAsync(
            FunctionCallContent call,
            ChatOptions? options,
            CancellationToken cancellationToken)
        {
            using Activity? activity = Telemetry.ActivitySource.StartActivity("Conversation.ToolCall");
            activity?.SetTag(Telemetry.TagToolName, call.Name);
            Telemetry.ToolCalls.Add(1, new KeyValuePair<string, object?>(Telemetry.TagToolName, call.Name));

            AIFunction? tool = options?.Tools?
                .OfType<AIFunction>()
                .FirstOrDefault(f => string.Equals(f.Name, call.Name, StringComparison.Ordinal));

            if (tool is null)
            {
                return new FunctionResultContent(call.CallId, $"Tool not found: {call.Name}");
            }

            try
            {
                AIFunctionArguments arguments = new AIFunctionArguments(call.Arguments);
                object? result = await tool.InvokeAsync(arguments, cancellationToken).ConfigureAwait(false);
                return new FunctionResultContent(call.CallId, result);
            }
            catch (OperationCanceledException)
            {
                throw; // Cancellation is a turn-level failure → rollback, not a tool error.
            }
            catch (Exception ex)
            {
                // Capture the failure as the tool result so the model can decide how to proceed.
                return new FunctionResultContent(call.CallId, ex.Message) { Exception = ex };
            }
        }

        /// <summary>
        /// Shapes the completed-turn history (everything before <paramref name="turnStart"/>) through
        /// <see cref="ContextBuilder"/>, run once per turn. Returns <c>null</c> when no builder is set,
        /// signalling <see cref="ComposeRequest"/> to forward the live history verbatim.
        /// </summary>
        private async ValueTask<IReadOnlyList<ChatMessage>?> ShapeHistoryAsync(
            int turnStart,
            ChatOptions? options,
            CancellationToken cancellationToken)
        {
            if (this.ContextBuilder is null)
            {
                return null;
            }

            List<ChatMessage> history = this.messages.GetRange(0, turnStart);
            ContextProcessingContext context = new ContextProcessingContext
            {
                Options = options,
                ClientMetadata = this.ChatClient.GetService(typeof(ChatClientMetadata)) as ChatClientMetadata,
            };

            return await this.ContextBuilder.BuildAsync(history, context, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Builds the message list to send: the shaped history followed by the current turn's messages
        /// (<c>_messages[turnStart..]</c>) verbatim, so an in-flight thinking/tool exchange stays intact.
        /// When <paramref name="shapedHistory"/> is <c>null</c> (no builder), the live list is sent as-is.
        /// </summary>
        private IReadOnlyList<ChatMessage> ComposeRequest(IReadOnlyList<ChatMessage>? shapedHistory, int turnStart)
        {
            if (shapedHistory is null)
            {
                return this.messages;
            }

            List<ChatMessage> request = new List<ChatMessage>(shapedHistory.Count + (this.messages.Count - turnStart));
            request.AddRange(shapedHistory);
            for (int i = turnStart; i < this.messages.Count; i++)
            {
                request.Add(this.messages[i]);
            }

            return request;
        }

        /// <summary>
        /// Appends every message from a model response to the conversation, in order.
        /// </summary>
        private void AppendResponseMessages(ChatResponse response)
        {
            foreach (ChatMessage message in response.Messages)
            {
                this.messages.Add(message);
            }
        }

        /// <summary>
        /// Removes every message appended past <paramref name="count"/>, rolling back the current turn.
        /// </summary>
        private void TruncateTo(int count)
        {
            if (this.messages.Count > count)
            {
                this.messages.RemoveRange(count, this.messages.Count - count);
            }
        }
    }
}
