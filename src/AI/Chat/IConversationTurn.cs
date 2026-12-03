using Microsoft.Extensions.AI;
using Simulacrum.AI.Execution;

namespace Simulacrum.AI.Chat
{
    /// <summary>
    /// One explicitly journaled manual exchange. Generation never invokes tools. A stream's calls
    /// become eligible only after successful exhaustion, disposal and assembly. All operations use
    /// the begin client; null options use request defaults (invocation uses originating registrations).
    /// Abort/disposal retains evidence and appends no ordinary messages. Interrupted scopes cannot resume.
    /// </summary>
    public interface IConversationTurn : IAsyncDisposable
    {
        /// <summary>
        /// Gets the unique identifier of this journaled turn.
        /// </summary>
        Guid TurnId { get; }

        /// <summary>
        /// Gets the identifier of the conversation that will receive the committed turn.
        /// </summary>
        Guid ConversationId { get; }

        /// <summary>
        /// Gets the journal owner identifier assigned when the turn began.
        /// </summary>
        string OwnerId { get; }

        /// <summary>
        /// Gets the current execution status of the turn.
        /// </summary>
        ExecutionTurnStatus Status { get; }

        /// <summary>
        /// Gets the captured current-turn messages in order, before ordinary history commit.
        /// </summary>
        IReadOnlyList<ChatMessage> Transcript { get; }

        /// <summary>
        /// Gets the assembled responses produced by the turn's model requests.
        /// </summary>
        IReadOnlyList<ChatResponse> Responses { get; }

        /// <summary>
        /// Gets the captured tool calls that are currently eligible for explicit invocation.
        /// </summary>
        IReadOnlyList<ToolCallReference> PendingToolCalls { get; }

        /// <summary>
        /// Generates and journals one model response without invoking tools, using the begin client.
        /// </summary>
        Task<ChatResponse> GenerateResponseAsync(ChatOptions? options = null, CancellationToken cancellationToken = default);

        /// <summary>
        /// Streams one model response without invoking tools. Captures the response and makes its tool
        /// calls eligible only after successful stream exhaustion, disposal and assembly.
        /// </summary>
        IAsyncEnumerable<ChatResponseUpdate> GenerateStreamingResponseAsync(ChatOptions? options = null, CancellationToken cancellationToken = default);

        /// <summary>
        /// Invokes an eligible tool call and journals its result. Null options select the originating
        /// model request's captured tool registration.
        /// </summary>
        Task<FunctionResultContent> InvokeToolAsync(ToolCallReference call, ChatOptions? options = null, CancellationToken cancellationToken = default);

        /// <summary>Complete exchanges only; atomically commit history and journal. Successful repeats return the cached result.</summary>
        Task<ConversationTurnCommitResult> CommitAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// Interrupts the turn with the supplied reason, retaining journal evidence without committing history.
        /// </summary>
        Task AbortAsync(TurnInterruptionReason reason = TurnInterruptionReason.ExplicitAbort, CancellationToken cancellationToken = default);
    }

    /// <summary>Null ID defers new creation. An existing ID permits only the default path, avoiding an implicit move.</summary>
    /// <param name="ConversationId">Existing conversation identifier, or <c>null</c> to create a conversation on commit.</param>
    /// <param name="UserMessage">The user message that starts the turn.</param>
    /// <param name="Options">Default options for the turn's model requests.</param>
    /// <param name="Path">Containing-folder path for a new conversation; existing conversations require root.</param>
    public sealed record ConversationTurnRequest(
        Guid? ConversationId, ChatMessage UserMessage, ChatOptions? Options = null, string Path = ConversationPath.Root)
    {
        /// <summary>Validates the user message, conversation identifier and containing-folder path before execution.</summary>
        internal void Validate()
        {
            ArgumentNullException.ThrowIfNull(this.UserMessage);
            if (this.UserMessage.Contents is null || this.UserMessage.Contents.Any(c => c is null))
                throw new ArgumentException("User message content must not contain null entries.");
            if (this.ConversationId == Guid.Empty) { throw new ArgumentException("Conversation ID must not be empty."); }
            ConversationPath.Validate(this.Path);
            if (this.ConversationId is not null && this.Path != ConversationPath.Root)
            {
                throw new ArgumentException("An existing-conversation turn requires the default path.");
            }
        }
    }

    /// <summary>Ancillary failure after history committed; it never changes completed execution status.</summary>
    /// <param name="Stage">The post-commit stage that failed.</param>
    /// <param name="Error">Captured details of the failure.</param>
    /// <param name="ModelRequestIndex">The affected model request index, when applicable.</param>
    public sealed record PostCommitDiagnostic(string Stage, ToolErrorDiagnostic Error, int? ModelRequestIndex = null);

    /// <summary>
    /// Describes a confirmed history and journal commit, including responses and ancillary diagnostics.
    /// </summary>
    public sealed record ConversationTurnCommitResult
    {
        /// <summary>
        /// Creates a commit result with snapshots of the responses and post-commit diagnostics.
        /// </summary>
        internal ConversationTurnCommitResult(ExecutionTurnRecord completedTurn, Guid conversationId,
            IReadOnlyList<ChatResponse> responses, IReadOnlyList<PostCommitDiagnostic> diagnostics)
        {
            this.CompletedTurn = completedTurn;
            this.ConversationId = conversationId;
            this.Responses = Array.AsReadOnly(responses.ToArray());
            this.Diagnostics = Array.AsReadOnly(diagnostics.ToArray());
        }

        /// <summary>
        /// Gets the authoritative completed journal record used to construct this result.
        /// </summary>
        internal ExecutionTurnRecord CompletedTurn { get; }

        /// <summary>
        /// Gets the identifier of the committed turn.
        /// </summary>
        public Guid TurnId => this.CompletedTurn.Identity.TurnId;

        /// <summary>
        /// Gets the identifier of the conversation containing the committed messages.
        /// </summary>
        public Guid ConversationId { get; }

        /// <summary>
        /// Gets the completion timestamp recorded by the journal.
        /// </summary>
        public DateTimeOffset CompletedAt => this.CompletedTurn.CompletedAt!.Value;

        /// <summary>
        /// Gets a read-only snapshot of the responses produced during the committed turn.
        /// </summary>
        public IReadOnlyList<ChatResponse> Responses { get; }

        /// <summary>
        /// Gets ancillary failure diagnostics recorded after history and journal completion committed.
        /// </summary>
        public IReadOnlyList<PostCommitDiagnostic> Diagnostics { get; }
    }
}
