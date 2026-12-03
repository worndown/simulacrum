using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Chat.Context;
using Simulacrum.AI.Execution;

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
        private readonly IToolExecutor executor;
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
            this.executor = new ToolExecutor(this.timeProvider, new());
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
            this.executor = new ToolExecutor(this.timeProvider, new());
            this.messages = new List<ChatMessage>(messages);

            this.Id = id;
            this.Name = name;
            this.Path = path;
            this.CreatedAt = createdAt;
            this.UpdatedAt = updatedAt;
            this.IsFavorite = isFavorite;
            this.IsArchived = isArchived;
        }

        /// <summary>
        /// Gets the unique conversation identifier.
        /// </summary>
        public Guid Id { get; }

        /// <summary>
        /// Gets the conversation title, or <c>null</c> when no title has been set.
        /// </summary>
        public string? Name { get; }

        /// <summary>
        /// Gets the absolute containing-folder path captured at construction or rehydration.
        /// </summary>
        public string Path { get; }

        /// <summary>
        /// Gets the conversation's creation timestamp.
        /// </summary>
        public DateTimeOffset CreatedAt { get; }

        /// <summary>
        /// Gets the last-modified timestamp, updated after a successful turn.
        /// </summary>
        public DateTimeOffset UpdatedAt { get; private set; }

        /// <summary>
        /// Gets whether the conversation is marked as a favorite.
        /// </summary>
        public bool IsFavorite { get; }

        /// <summary>
        /// Gets whether the conversation is archived.
        /// </summary>
        public bool IsArchived { get; }

        /// <summary>
        /// Gets a read-only live view of the ordered conversation messages.
        /// </summary>
        public IReadOnlyList<ChatMessage> Messages => this.messages.AsReadOnly();

        /// <summary>
        /// Gets the chat client used to generate responses.
        /// </summary>
        public IChatClient ChatClient { get; }

        /// <summary>
        /// Gets or sets whether non-streaming turns automatically invoke tools. Defaults to <c>true</c>.
        /// </summary>
        public bool AutoInvokeTools { get; set; } = true;

        /// <summary>
        /// Gets or sets the maximum number of tool-call iterations per turn. Defaults to <c>10</c>.
        /// </summary>
        public int MaxToolRoundtrips { get; set; } = 10;

        /// <summary>
        /// Gets or sets the optional pipeline that shapes completed-turn history for model requests.
        /// </summary>
        public IChatContextBuilder? ContextBuilder { get; set; }

        /// <summary>
        /// The <see cref="ChatResponse"/> instances produced by the most recently completed
        /// turn (one per model call). Valid only immediately after a turn completes; consumed
        /// by the service layer to record per-call usage. Single-threaded by contract.
        /// </summary>
        internal IReadOnlyList<ChatResponse> LastTurnResponses => this.lastTurnResponses;

        /// <summary>
        /// Appends a user message, generates responses and optionally invokes tools, rolling back the
        /// turn's messages on failure or cancellation. Returns one response per model call.
        /// </summary>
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

        /// <summary>
        /// Streams a response in manual tool mode and appends its messages after successful completion.
        /// Rolls back the turn's messages on failure, cancellation or early stream disposal.
        /// </summary>
        public async IAsyncEnumerable<ChatResponseUpdate> CompleteStreamingAsync(
            ChatMessage userMessage,
            ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(userMessage);

            int rollbackCount = this.messages.Count;
            List<ChatResponseUpdate> updates = [];
            bool succeeded = false;
            try
            {
                this.messages.Add(userMessage);
                IReadOnlyList<ChatMessage>? history = await this.ShapeHistoryAsync(rollbackCount, options, cancellationToken).ConfigureAwait(false);
                IAsyncEnumerator<ChatResponseUpdate> enumerator = this.ChatClient
                    .GetStreamingResponseAsync(this.ComposeRequest(history, rollbackCount), options, cancellationToken)
                    .GetAsyncEnumerator(cancellationToken);
                try
                {
                    while (await enumerator.MoveNextAsync().ConfigureAwait(false))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        ChatResponseUpdate update = enumerator.Current;
                        updates.Add(update);
                        yield return update;
                    }
                }
                finally
                {
                    await enumerator.DisposeAsync().ConfigureAwait(false);
                }

                // Success includes provider disposal and assembly. Streaming stays manual.
                cancellationToken.ThrowIfCancellationRequested();
                ChatResponse finalResponse = updates.ToChatResponseWithRawRepresentation();
                this.AppendResponseMessages(finalResponse);
                this.UpdatedAt = this.timeProvider.GetUtcNow();
                this.lastTurnResponses = [finalResponse];
                succeeded = true;
            }
            finally
            {
                // Also runs for an early break/explicit disposal, setup, disposal or assembly failure.
                if (!succeeded) this.TruncateTo(rollbackCount);
            }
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
                    FunctionResultContent result = await this.executor.InvokeAsync(call, options,
                        new(responses.Count - 1, 0, 0, 0), cancellationToken: cancellationToken).ConfigureAwait(false);
                    this.messages.Add(new ChatMessage(ChatRole.Tool, new List<AIContent> { result }));
                }

                toolRounds++;
            }
        }

        /// <summary>
        /// Drives the same serial tool loop using the scope's canonical current-turn buffer.
        /// Call-producing output at the limit remains incomplete and is never promoted to history.
        /// </summary>
        internal async Task<JournaledAutomaticTurnResult> RunJournaledToolLoopAsync(
            JournaledTurnScope scope, ChatOptions? options, CancellationToken cancellationToken)
        {
            int rounds = 0;
            while (true)
            {
                await scope.GenerateResponseAsync(this.ChatClient, options, cancellationToken).ConfigureAwait(false);
                IReadOnlyList<ToolCallReference> calls = scope.PendingToolCalls;
                if (calls.Count == 0)
                {
                    IReadOnlyList<ChatMessage> transcript = scope.Transcript;
                    bool complete = transcript.Count > 0 && transcript[^1].Role == ChatRole.Assistant;
                    return new(scope.Responses, complete, complete ? null : TurnInterruptionReason.OutstandingToolCalls);
                }
                if (!this.AutoInvokeTools) return new(scope.Responses, false, TurnInterruptionReason.OutstandingToolCalls);
                if (rounds >= this.MaxToolRoundtrips) return new(scope.Responses, false, TurnInterruptionReason.RoundtripLimit);
                foreach (ToolCallReference call in calls)
                    await scope.InvokeToolAsync(call, options, cancellationToken).ConfigureAwait(false);
                rounds++;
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

    /// <summary>
    /// Captures responses and completion eligibility from the automatic journaled tool loop.
    /// </summary>
    /// <param name="Responses">Responses produced by the turn's model calls.</param>
    /// <param name="ExchangeComplete">Whether the exchange is eligible for history commit.</param>
    /// <param name="IncompleteReason">Why the exchange is incomplete, or <c>null</c> when complete.</param>
    internal sealed record JournaledAutomaticTurnResult(
        IReadOnlyList<ChatResponse> Responses, bool ExchangeComplete, TurnInterruptionReason? IncompleteReason = null);
}
