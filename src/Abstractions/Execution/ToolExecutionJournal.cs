namespace Simulacrum.AI.Execution;

/// <summary>
/// Application access to invocation evidence. Obtain this object from the SQLite store or DI.
/// Review, acknowledgement and purge never execute tools or alter surviving conversation history.
/// Backend write operations and raw-scope integration are internal to the bundled implementation.
/// </summary>
public sealed class ToolExecutionJournal
{
    internal ToolExecutionJournal(IToolExecutionJournalStore store, TimeProvider? timeProvider = null,
        ToolExecutionJournalOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        this.Store = store;
        this.TimeProvider = timeProvider ?? TimeProvider.System;
        this.Options = options is null ? new ToolExecutionJournalOptions() : options with { };
        this.Options.Validate();
    }

    internal IToolExecutionJournalStore Store { get; }
    internal TimeProvider TimeProvider { get; }
    internal ToolExecutionJournalOptions Options { get; }

    /// <summary>
    /// Gets the current detached review for a turn, or null if the turn does not exist.
    /// </summary>
    public async Task<ExecutionReviewRecord?> GetReviewAsync(Guid turnId, CancellationToken cancellationToken = default)
    {
        if (turnId == Guid.Empty)
        {
            throw new ArgumentException("Turn ID must not be empty.", nameof(turnId));
        }

        ExecutionReviewRecord? review = await this.Store.GetReviewAsync(turnId, cancellationToken).ConfigureAwait(false);
        return review?.FromJournal(this.Store);
    }

    /// <summary>
    /// Gets a page of detached execution reviews matching the supplied filters and continuation cursor.
    /// </summary>
    public async Task<ExecutionReviewPage> QueryReviewsAsync(ExecutionReviewQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        query.Validate();
        ExecutionReviewPage page = await this.Store.QueryReviewsAsync(query, cancellationToken).ConfigureAwait(false);
        return new ExecutionReviewPage(Array.AsReadOnly(page.Records.Select(r => r.FromJournal(this.Store)).ToArray()), page.NextCursor);
    }

    /// <summary>
    /// Review exactly the supplied revision. Refresh the record after acknowledgement or evidence changes.
    /// </summary>
    public async Task AcknowledgeReviewAsync(
        ExecutionReviewRecord review, string reviewerId, string? note = null, CancellationToken cancellationToken = default)
    {
        this.ValidateOrigin(review);
        ArgumentException.ThrowIfNullOrWhiteSpace(reviewerId);
        await this.Store.AcknowledgeReviewAsync(review.TurnId, review.ExecutionVersion, review.ReviewVersion, reviewerId, note,
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Explicit single-turn deletion with revision checks; active evidence requires opt-in.
    /// </summary>
    public Task PurgeAsync(ExecutionReviewRecord review, bool allowActiveTurn = false, CancellationToken cancellationToken = default)
    {
        this.ValidateOrigin(review);
        return this.Store.PurgeAsync(review.TurnId, review.ExecutionVersion, review.ReviewVersion, allowActiveTurn, cancellationToken);
    }

    /// <summary>
    /// Explicit same-backend orphan deletion. Default skips active turns regardless of age.
    /// Quiesce execution before opting into active deletion. The cutoff matches creation strictly before the instant.
    /// </summary>
    public Task<JournalPurgeResult> PurgeOrphanedAsync(
        bool allowActiveTurns = false, DateTimeOffset? createdBefore = null, CancellationToken cancellationToken = default)
        => this.Store is IJournalOrphanMaintenanceStore maintenance
            ? maintenance.PurgeOrphanedAsync(new OrphanedJournalPurgeRequest(allowActiveTurns, createdBefore), cancellationToken)
            : throw new NotSupportedException("This journal has no authoritative conversation database for orphan cleanup.");

    private void ValidateOrigin(ExecutionReviewRecord review)
    {
        ArgumentNullException.ThrowIfNull(review);
        if (!ReferenceEquals(review.Origin, this.Store))
        {
            throw new ArgumentException("Use a review obtained from this journal before acknowledging or purging it.", nameof(review));
        }
    }
}