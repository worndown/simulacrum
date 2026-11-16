namespace Simulacrum.AI.Chat;

/// <summary>
/// Convenience wrappers over <see cref="IConversationStore"/>'s token-based mutations. Each method
/// performs the read-modify-write dance for the caller: it loads the current <c>UpdatedAt</c>
/// concurrency token, applies the change, and retries once if a concurrent writer advanced the
/// token in between — returning a <see cref="MutationResult"/> rather than throwing.
/// <para>
/// Use these for unconditional "overwrite what's there" edits. A caller that needs a *conditional*
/// update (e.g. auto-naming, which renames only while the title is still null) must call the
/// token-based methods directly so its guard is evaluated against the freshly-read state.
/// </para>
/// </summary>
public static class ConversationStoreExtensions
{
    extension(IConversationStore store)
    {
        /// <summary>
        /// Moves a conversation to the given folder, resolving concurrency internally.
        /// See <see cref="MutationResult"/>.
        /// </summary>
        public Task<MutationResult> TryMoveAsync(
            Guid id,
            string path,
            CancellationToken cancellationToken = default)
        {
            ConversationPath.Validate(path);
            return MutateWithRetryAsync(
                store,
                id,
                md => store.UpdatePathAsync(id, path, md.UpdatedAt, cancellationToken),
                cancellationToken);
        }

        /// <summary>
        /// Renames a conversation, resolving concurrency internally. See <see cref="MutationResult"/>.
        /// </summary>
        public Task<MutationResult> TryRenameAsync(
            Guid id,
            string name,
            CancellationToken cancellationToken = default)
            => MutateWithRetryAsync(
                store,
                id,
                md => store.UpdateNameAsync(id, name, md.UpdatedAt, cancellationToken),
                cancellationToken);

        /// <summary>
        /// Sets the favorite and/or archived flags, resolving concurrency internally.
        /// See <see cref="MutationResult"/>.
        /// </summary>
        public Task<MutationResult> TrySetFlagsAsync(
            Guid id,
            bool? isFavorite,
            bool? isArchived,
            CancellationToken cancellationToken = default)
            => MutateWithRetryAsync(
                store,
                id,
                md => store.UpdateFlagsAsync(id, isFavorite, isArchived, md.UpdatedAt, cancellationToken),
                cancellationToken);

        /// <summary>
        /// Deletes a conversation, resolving concurrency internally. See <see cref="MutationResult"/>.
        /// </summary>
        public Task<MutationResult> TryDeleteAsync(
            Guid id,
            CancellationToken cancellationToken = default)
            => MutateWithRetryAsync(
                store,
                id,
                md => store.DeleteAsync(id, md.UpdatedAt, cancellationToken),
                cancellationToken);
    }

    /// <summary>
    /// Loads the conversation's current concurrency token, runs <paramref name="mutate"/> against it,
    /// and retries once on a stale-token conflict. Maps a missing/deleted conversation to
    /// <see cref="MutationResult.NotFound"/> and an exhausted retry budget to
    /// <see cref="MutationResult.Conflict"/>.
    /// </summary>
    private static async Task<MutationResult> MutateWithRetryAsync(
        IConversationStore store,
        Guid id,
        Func<ConversationMetadata, Task> mutate,
        CancellationToken cancellationToken)
    {
        // One read-modify-write, plus one retry if a concurrent writer advances the token in between.
        const int maxAttempts = 2;
        for (int attempt = 0; attempt < maxAttempts; attempt++)
        {
            ConversationMetadata? metadata = await store.GetConversationMetadataAsync(id, cancellationToken).ConfigureAwait(false);
            if (metadata is null)
            {
                return MutationResult.NotFound;
            }

            try
            {
                await mutate(metadata).ConfigureAwait(false);
                return MutationResult.Ok;
            }
            catch (ConcurrencyConflictException)
            {
                // A concurrent writer advanced the token between our read and write. Refetch and try
                // again on the next iteration; once the attempts run out we report Conflict below.
            }
            catch (KeyNotFoundException)
            {
                return MutationResult.NotFound;
            }
        }

        return MutationResult.Conflict;
    }
}
