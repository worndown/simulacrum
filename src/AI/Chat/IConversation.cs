using Microsoft.Extensions.AI;
using Simulacrum.AI.Chat.Context;

namespace Simulacrum.AI.Chat
{
    /// <summary>
    /// Contract for a single chat conversation.
    /// A pure domain object: it manages an append-only message list
    /// and drives chat completions (including the tool-calling loop).
    /// It does <b>not</b> interact with persistence.
    /// </summary>
    public interface IConversation
    {
        /// <summary>
        /// Unique conversation identifier.
        /// </summary>
        Guid Id { get; }

        /// <summary>
        /// Conversation title/name. Null until auto-generated or set.
        /// </summary>
        string? Name { get; }

        /// <summary>
        /// Absolute, case-sensitive path of the containing folder. This is a snapshot of the
        /// location at construction or rehydration; reload after a stored move to see the new path.
        /// </summary>
        string Path { get; }

        /// <summary>
        /// When the conversation was created.
        /// </summary>
        DateTimeOffset CreatedAt { get; }

        /// <summary>
        /// When the conversation was last modified (new message appended, name changed,
        /// flags or path changed). Drives default sort in listings and optimistic-concurrency checks.
        /// </summary>
        DateTimeOffset UpdatedAt { get; }

        /// <summary>
        /// Whether the conversation is flagged as favorite.
        /// </summary>
        bool IsFavorite { get; }

        /// <summary>
        /// Whether the conversation is marked as archived.
        /// </summary>
        bool IsArchived { get; }

        /// <summary>
        /// Ordered list of all messages in the conversation. Append-only. This is a
        /// <b>live view</b>, not a snapshot — entries are added during
        /// <see cref="CompleteAsync"/>/<see cref="CompleteStreamingAsync"/> execution.
        /// </summary>
        IReadOnlyList<ChatMessage> Messages { get; }

        /// <summary>
        /// The chat client used for completions. Required at construction.
        /// </summary>
        IChatClient ChatClient { get; }

        /// <summary>
        /// Whether tool calls are automatically invoked (default: <c>true</c>).
        /// </summary>
        bool AutoInvokeTools { get; set; }

        /// <summary>
        /// Maximum number of tool-call iterations within a single turn (default: <c>10</c>).
        /// When the limit is reached the loop terminates with the last assistant message intact.
        /// </summary>
        int MaxToolRoundtrips { get; set; }

        /// <summary>
        /// Optional pipeline that shapes the completed-turn history sent to the model — e.g. stripping
        /// reasoning or compaction. <c>null</c> (default) sends the full history verbatim. The persisted
        /// transcript is unaffected, and the in-flight turn's messages are always sent verbatim.
        /// </summary>
        IChatContextBuilder? ContextBuilder { get; set; }

        /// <summary>
        /// Appends the user message, calls the chat client, handles the tool-calling loop
        /// (when auto-invoke is enabled), appends all resulting messages, and returns every
        /// <see cref="ChatResponse"/> produced during the turn — one per model call.
        /// On failure or cancellation, all messages appended during the turn are rolled back.
        /// </summary>
        Task<IReadOnlyList<ChatResponse>> CompleteAsync(
            ChatMessage userMessage,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Appends the user message, streams the response, yields updates to the caller, and
        /// reassembles + appends the final message(s) on completion. Always operates in
        /// <b>manual</b> tool mode. On failure or cancellation, partial content is discarded
        /// and the turn is rolled back.
        /// </summary>
        IAsyncEnumerable<ChatResponseUpdate> CompleteStreamingAsync(
            ChatMessage userMessage,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default);
    }
}
