using Microsoft.Extensions.AI;

namespace Simulacrum.AI.Chat
{
    /// <summary>
    /// Application service that orchestrates domain completion and persistence: load → complete →
    /// save messages → record per-call usage → trigger auto-naming. The caller passes the
    /// <c>IChatClient</c> per request — the service never picks one implicitly.
    /// </summary>
    public interface IConversationService
    {
        /// <summary>
        /// Raised (from a background thread) when a conversation is auto-named.
        /// </summary>
        event EventHandler<ConversationRenamedEventArgs>? ConversationRenamed;

        /// <summary>
        /// Begins an explicit journaled manual exchange, independently of automatic journaling options.
        /// Existing external service implementations retain all legacy behavior and explicitly reject
        /// scopes through this default implementation until they adopt the optional capability.
        /// </summary>
        Task<IConversationTurn> BeginTurnAsync(
            ConversationTurnRequest request,
            IChatClient client,
            CancellationToken cancellationToken = default)
            => throw new NotSupportedException("This conversation service does not support journaled turns.");

        /// <summary>
        /// Loads the conversation, runs a turn with <paramref name="client"/>, persists the new
        /// messages, records one usage row per model call (shared <c>TurnId</c>), triggers auto-naming
        /// when needed, and returns every <see cref="ChatResponse"/> produced.
        /// </summary>
        Task<IReadOnlyList<ChatResponse>> CompleteAsync(
            Guid conversationId,
            IChatClient client,
            ChatMessage userMessage,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Streaming counterpart of <see cref="CompleteAsync"/>. Yields updates to the caller, then —
        /// after the stream completes successfully — saves messages, records usage, and triggers
        /// auto-naming.
        /// </summary>
        IAsyncEnumerable<ChatResponseUpdate> CompleteStreamingAsync(
            Guid conversationId,
            IChatClient client,
            ChatMessage userMessage,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Creates a new conversation. With <paramref name="initialMessage"/>, runs the first turn
        /// using <paramref name="client"/> (required) and persists atomically. An interrupted first turn
        /// creates no ordinary history; opt-in journaling retains separate execution evidence.
        /// The containing folder defaults to root. Invalid paths are rejected before
        /// model invocation or persistence. Returns the new conversation ID.
        /// </summary>
        Task<Guid> CreateConversationAsync(
            IChatClient? client,
            ChatMessage? initialMessage,
            ChatOptions? options = null,
            string path = ConversationPath.Root,
            CancellationToken cancellationToken = default);
    }
}
