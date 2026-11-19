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
        Guid TurnId { get; }
        Guid ConversationId { get; }
        string OwnerId { get; }
        ExecutionTurnStatus Status { get; }
        IReadOnlyList<ChatMessage> Transcript { get; }
        IReadOnlyList<ChatResponse> Responses { get; }
        IReadOnlyList<ToolCallReference> PendingToolCalls { get; }

        Task<ChatResponse> GenerateResponseAsync(ChatOptions? options = null, CancellationToken cancellationToken = default);
        IAsyncEnumerable<ChatResponseUpdate> GenerateStreamingResponseAsync(ChatOptions? options = null, CancellationToken cancellationToken = default);
        Task<FunctionResultContent> InvokeToolAsync(ToolCallReference call, ChatOptions? options = null, CancellationToken cancellationToken = default);
        /// <summary>Complete exchanges only; atomically commit history and journal. Successful repeats return the cached result.</summary>
        Task<ConversationTurnCommitResult> CommitAsync(CancellationToken cancellationToken = default);
        Task AbortAsync(TurnInterruptionReason reason = TurnInterruptionReason.ExplicitAbort, CancellationToken cancellationToken = default);
    }

    /// <summary>Null ID defers new creation. An existing ID permits only the default path, avoiding an implicit move.</summary>
    public sealed record ConversationTurnRequest(
        Guid? ConversationId, ChatMessage UserMessage, ChatOptions? Options = null, string Path = ConversationPath.Root)
    {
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
    public sealed record PostCommitDiagnostic(string Stage, ToolErrorDiagnostic Error, int? ModelRequestIndex = null);
    public sealed record ConversationTurnCommitResult
    {
        internal ConversationTurnCommitResult(ExecutionTurnRecord completedTurn, Guid conversationId,
            IReadOnlyList<ChatResponse> responses, IReadOnlyList<PostCommitDiagnostic> diagnostics)
        {
            this.CompletedTurn = completedTurn;
            this.ConversationId = conversationId;
            this.Responses = Array.AsReadOnly(responses.ToArray());
            this.Diagnostics = Array.AsReadOnly(diagnostics.ToArray());
        }

        internal ExecutionTurnRecord CompletedTurn { get; }
        public Guid TurnId => this.CompletedTurn.Identity.TurnId;
        public Guid ConversationId { get; }
        public DateTimeOffset CompletedAt => this.CompletedTurn.CompletedAt!.Value;
        public IReadOnlyList<ChatResponse> Responses { get; }
        public IReadOnlyList<PostCommitDiagnostic> Diagnostics { get; }
    }
}
