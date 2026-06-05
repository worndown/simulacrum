using Microsoft.Extensions.AI;
using Simulacrum.AI.Chat.Querying;

namespace Simulacrum.AI.Chat
{
    /// <summary>
    /// Repository abstraction for conversation persistence.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Optimistic concurrency. A conversation can be mutated by more than one actor at a time — most
    /// commonly a user action (rename, flag, delete) racing the library's background auto-naming. To
    /// stop those races from silently losing writes, every mutation is <em>optimistic</em>: the caller
    /// states the version it believes it is editing, and the store applies the change only if that
    /// version still matches the stored state. For example, SQLite has no native row-version column,
    /// so this is enforced with conditional writes rather than a provider feature.
    /// </para>
    /// <para>
    /// The token. For the metadata mutations (<see cref="UpdateNameAsync"/>,
    /// <see cref="UpdateFlagsAsync"/>, <see cref="DeleteAsync"/>) the version is the conversation's
    /// <c>UpdatedAt</c> timestamp: read it first (<see cref="GetConversationMetadataAsync"/> or
    /// <see cref="GetConversationAsync"/>) and pass it back as <c>expectedUpdatedAt</c>. Every successful
    /// write advances <c>UpdatedAt</c> to a strictly greater value, so a token is valid for exactly one
    /// mutation. <see cref="AppendMessagesAsync"/> uses a different token — the next message order index —
    /// documented on that method.
    /// </para>
    /// <para>
    /// Caller contract. Read -> mutate with the token you read -> on
    /// <see cref="ConcurrencyConflictException"/>, re-read and retry (the token moved because another
    /// writer committed first); on <see cref="KeyNotFoundException"/>, the conversation no longer exists.
    /// For the common "overwrite what's there" edits, prefer extension helpers
    /// (<c>TryRenameAsync</c> / <c>TrySetFlagsAsync</c> / <c>TryDeleteAsync</c>): they perform
    /// that read-modify-write-retry for you and return a <see cref="MutationResult"/> instead of
    /// throwing. Call the token-based methods directly only when you need a <em>conditional</em> mutation
    /// — e.g. auto-naming, which renames only while the title is still unset and must not clobber a
    /// manual rename made in the meantime; the token is what makes that guard race-safe.
    /// </para>
    /// <para>
    /// Implementer contract. An implementation MUST apply each mutation only when the supplied token
    /// matches current state; MUST throw <see cref="ConcurrencyConflictException"/> on a token mismatch
    /// against an existing conversation; MUST throw <see cref="KeyNotFoundException"/> when the
    /// conversation does not exist; and MUST advance <c>UpdatedAt</c> to a strictly greater value on
    /// every successful metadata write, so that no token is ever valid for two writes even when the
    /// system clock has not advanced.
    /// </para>
    /// </remarks>
    public interface IConversationStore
    {
        /// <summary>
        /// Lists conversations (metadata only) with paging, ordering, and flag filtering.
        /// </summary>
        Task<IReadOnlyList<ConversationMetadata>> GetConversationsAsync(
            ConversationQuery query,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Loads a single conversation with all messages and content parts, or <c>null</c> if absent.
        /// Its <see cref="ConversationData.UpdatedAt"/> is the optimistic-concurrency token for metadata
        /// mutations, and its message count is the <c>expectedNextOrderIndex</c> for
        /// <see cref="AppendMessagesAsync"/>.
        /// </summary>
        Task<ConversationData?> GetConversationAsync(Guid id, CancellationToken cancellationToken = default);

        /// <summary>
        /// Loads just the metadata for a conversation, or <c>null</c> if absent. The returned
        /// <see cref="ConversationMetadata.UpdatedAt"/> is the optimistic-concurrency token to pass back
        /// to <see cref="UpdateNameAsync"/>, <see cref="UpdateFlagsAsync"/>, or <see cref="DeleteAsync"/>.
        /// </summary>
        Task<ConversationMetadata?> GetConversationMetadataAsync(Guid id, CancellationToken cancellationToken = default);

        /// <summary>
        /// Full-text search over titles and message text. <paramref name="searchText"/> is treated as
        /// a literal phrase (quoted/escaped for FTS5) — callers cannot inject FTS5 operators.
        /// </summary>
        Task<IReadOnlyList<ConversationMetadata>> SearchAsync(
            string searchText,
            ConversationQuery query,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Full-text search accepting a raw FTS5 expression (operators like <c>NEAR</c>, <c>AND</c>,
        /// <c>OR</c>, prefix <c>*</c>, column filters). Malformed expressions throw
        /// <see cref="ArgumentException"/>. For advanced callers only.
        /// </summary>
        Task<IReadOnlyList<ConversationMetadata>> SearchRawAsync(
            string ftsExpression,
            ConversationQuery query,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Persists a new conversation (with any initial messages). Not subject to a concurrency token.
        /// </summary>
        Task CreateAsync(Conversation conversation, CancellationToken cancellationToken = default);

        /// <summary>
        /// Appends new messages (and their content parts) to a conversation in a single transaction,
        /// applying them only if <paramref name="expectedNextOrderIndex"/> matches the conversation's
        /// current next order index (optimistic concurrency — see the type-level remarks).
        /// </summary>
        /// <param name="id">The conversation to append to.</param>
        /// <param name="newMessages">The messages to append, in order.</param>
        /// <param name="expectedNextOrderIndex">
        /// The order index the first new message is expected to occupy — i.e. the number of messages the
        /// caller had already loaded. This asserts the append builds on exactly the messages the caller
        /// saw: if another writer appended in the meantime the indices no longer line up and the write is
        /// rejected, forcing the caller to reload first. (This token is the message count, not
        /// <c>UpdatedAt</c>.)
        /// </param>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <exception cref="ConcurrencyConflictException">
        /// The conversation's actual next order index differs from <paramref name="expectedNextOrderIndex"/>
        /// because a concurrent append landed first. A successful append also advances <c>UpdatedAt</c>.
        /// </exception>
        /// <exception cref="KeyNotFoundException">The conversation does not exist.</exception>
        Task AppendMessagesAsync(
            Guid id,
            IReadOnlyList<ChatMessage> newMessages,
            int expectedNextOrderIndex,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Updates the conversation title, applying the change only if <paramref name="expectedUpdatedAt"/>
        /// still matches the stored <c>UpdatedAt</c> (optimistic concurrency — see the type-level remarks).
        /// </summary>
        /// <param name="id">The conversation to rename.</param>
        /// <param name="name">The new title.</param>
        /// <param name="expectedUpdatedAt">
        /// The <c>UpdatedAt</c> value read immediately beforehand (e.g. from
        /// <see cref="GetConversationMetadataAsync"/>). The write is rejected if the stored value has
        /// since changed.
        /// </param>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <exception cref="ConcurrencyConflictException">
        /// The conversation exists but its <c>UpdatedAt</c> no longer equals
        /// <paramref name="expectedUpdatedAt"/> — another writer committed first; re-read and retry.
        /// </exception>
        /// <exception cref="KeyNotFoundException">The conversation does not exist.</exception>
        Task UpdateNameAsync(
            Guid id,
            string name,
            DateTimeOffset expectedUpdatedAt,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Modifies the favorite and/or archived flags, applying the change only if
        /// <paramref name="expectedUpdatedAt"/> still matches the stored <c>UpdatedAt</c> (optimistic
        /// concurrency — see the type-level remarks).
        /// </summary>
        /// <param name="id">The conversation to update.</param>
        /// <param name="isFavorite"><c>true</c>/<c>false</c> to set the flag; <c>null</c> to leave it unchanged.</param>
        /// <param name="isArchived"><c>true</c>/<c>false</c> to set the flag; <c>null</c> to leave it unchanged.</param>
        /// <param name="expectedUpdatedAt">
        /// The <c>UpdatedAt</c> value read immediately beforehand (e.g. from
        /// <see cref="GetConversationMetadataAsync"/>). The write is rejected if the stored value has
        /// since changed.
        /// </param>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <exception cref="ConcurrencyConflictException">
        /// The conversation exists but its <c>UpdatedAt</c> no longer equals
        /// <paramref name="expectedUpdatedAt"/> — another writer committed first; re-read and retry.
        /// </exception>
        /// <exception cref="KeyNotFoundException">The conversation does not exist.</exception>
        Task UpdateFlagsAsync(
            Guid id,
            bool? isFavorite,
            bool? isArchived,
            DateTimeOffset expectedUpdatedAt,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Deletes a conversation and its messages (CASCADE), applying the delete only if
        /// <paramref name="expectedUpdatedAt"/> still matches the stored <c>UpdatedAt</c> (optimistic
        /// concurrency — see the type-level remarks). Usage rows are unaffected.
        /// </summary>
        /// <param name="id">The conversation to delete.</param>
        /// <param name="expectedUpdatedAt">
        /// The <c>UpdatedAt</c> value read immediately beforehand (e.g. from
        /// <see cref="GetConversationMetadataAsync"/>). The delete is rejected if the stored value has
        /// since changed.
        /// </param>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <exception cref="ConcurrencyConflictException">
        /// The conversation exists but its <c>UpdatedAt</c> no longer equals
        /// <paramref name="expectedUpdatedAt"/> — another writer committed first; re-read and retry.
        /// </exception>
        /// <exception cref="KeyNotFoundException">The conversation does not exist.</exception>
        Task DeleteAsync(Guid id, DateTimeOffset expectedUpdatedAt, CancellationToken cancellationToken = default);

        /// <summary>
        /// Bulk-deletes conversations unconditionally (no concurrency token) — last writer wins.
        /// </summary>
        Task DeleteMultipleAsync(IReadOnlyList<Guid> ids, CancellationToken cancellationToken = default);

        /// <summary>
        /// Saves a per-call usage record (append-only).
        /// </summary>
        Task RecordUsageAsync(UsageRecord usage, CancellationToken cancellationToken = default);

        /// <summary>
        /// Queries usage statistics with optional filtering.
        /// </summary>
        Task<IReadOnlyList<UsageRecord>> GetUsageAsync(UsageQuery filter, CancellationToken cancellationToken = default);
    }
}