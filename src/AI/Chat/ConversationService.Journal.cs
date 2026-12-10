using Microsoft.Extensions.AI;
using Simulacrum.AI.Chat.Context;
using Simulacrum.AI.Core.Execution;
using Simulacrum.AI.Execution;

namespace Simulacrum.AI.Chat;

/// <summary>Groups the tool executor, optional journal facade and journal options used by the conversation service.</summary>
/// <param name="Executor">The executor used for journaled tool calls.</param>
/// <param name="Journal">The configured journal facade, or <c>null</c> to use the conversation backend's journal.</param>
/// <param name="Options">The journal configuration for conversation turns.</param>
internal sealed record ConversationJournalDependencies(
    IToolExecutor Executor,
    ToolExecutionJournal? Journal,
    ToolExecutionJournalOptions Options)
{
    /// <summary>
    /// Creates default execution dependencies with automatic conversation journaling disabled.
    /// </summary>
    internal static ConversationJournalDependencies Disabled(TimeProvider timeProvider)
        => new(new ToolExecutor(timeProvider, new ToolExecutionJournalOptions()), null, new ToolExecutionJournalOptions());
}

/// <summary>Provides journaled turn creation, execution and atomic conversation-history completion.</summary>
public sealed partial class ConversationService
{
    /// <summary>
    /// Begins an explicit manual journaled turn with the supplied client, deferring history persistence
    /// until commit. Does not require automatic conversation journaling to be enabled.
    /// </summary>
    public async Task<IConversationTurn> BeginTurnAsync(
        ConversationTurnRequest request, IChatClient client, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        request = request with { Options = ToolRequestOptions.Snapshot(request.Options) };
        (JournaledTurnScope scope, ConversationData data, IJournaledConversationCommitStore commitStore, ToolExecutionJournalOptions options) =
            await this.BeginJournaledScopeAsync(request, client, request.ConversationId ?? Guid.NewGuid(), Guid.NewGuid(), cancellationToken).ConfigureAwait(false);
        return new ConversationTurn(scope, client, request.Options, async token =>
        {
            using TurnTelemetry telemetry = new(data.Id, scope.TurnId, client, "Conversation.Turn.Commit");
            try
            {
                (ConversationTurnCommitResult result, _) = await this.CommitJournaledTurnAsync(scope, commitStore,
                    request.ConversationId is null ? data : null, client, options, telemetry, token).ConfigureAwait(false);
                this.MaybeTriggerNaming(data, request.UserMessage);
                return result;
            }
            catch (Exception error)
            {
                telemetry.RecordFailure(error);
                throw;
            }
        });
    }

    /// <summary>
    /// Checks whether a stored completed turn matches the prepared commit's identity, version and final messages.
    /// </summary>
    private static bool MatchesCompletion(ExecutionTurnRecord turn, PreparedTurnCompletion prepared)
        => turn.Status == ExecutionTurnStatus.Completed && turn.Identity == prepared.Identity &&
           turn.PersistenceMode == ExecutionPersistenceMode.ConversationStore && turn.Interruption is null &&
           turn.Version == checked(prepared.ExpectedJournalVersion + 1) && turn.CompletedAt is not null &&
           turn.Snapshots.Count > 0 && turn.Snapshots[^1].Sequence == prepared.FinalSnapshot.Sequence &&
           turn.Snapshots[^1].Messages.Select(m => m.MessageId).SequenceEqual(prepared.Messages.Select(m => m.MessageId));

    /// <summary>
    /// Runs an automatic journaled exchange and atomically commits it when complete, retaining evidence
    /// for interrupted exchanges and reporting ancillary failures after a confirmed commit.
    /// </summary>
    private async Task<ConversationTurnCommitResult> CompleteJournaledAsync(
        ConversationTurnRequest request, IChatClient client, CancellationToken cancellationToken)
    {
        Guid conversationId = request.ConversationId ?? Guid.NewGuid();
        Guid turnId = Guid.NewGuid();
        using TurnTelemetry telemetry = new(conversationId, turnId, client);
        try
        {
            (JournaledTurnScope scope, ConversationData data, IJournaledConversationCommitStore commitStore, ToolExecutionJournalOptions options) =
                await this.BeginJournaledScopeAsync(request, client, conversationId, turnId, cancellationToken).ConfigureAwait(false);
            await using var scopeLifetime = scope.ConfigureAwait(false);
            Conversation domain = this.ToConversation(data, client);
            JournaledAutomaticTurnResult exchange = await domain.RunJournaledToolLoopAsync(scope, request.Options, cancellationToken).ConfigureAwait(false);
            if (!exchange.ExchangeComplete)
            {
                JournaledTurnIncompleteException error = new(scope.TurnId, exchange.IncompleteReason!.Value, exchange.Responses);
                await scope.AbortWithErrorAsync(error, error.Reason).ConfigureAwait(false);
                throw error;
            }

            (ConversationTurnCommitResult result, Exception? postCommitError) = await this.CommitJournaledTurnAsync(
                scope, commitStore, request.ConversationId is null ? data : null, client, options, telemetry, cancellationToken).ConfigureAwait(false);
            this.MaybeTriggerNaming(data, request.UserMessage);
            if (postCommitError is not null)
            {
                throw new JournaledConversationPostCommitException(scope.TurnId, data.Id, result.Responses, postCommitError);
            }

            return result;
        }
        catch (Exception error)
        {
            telemetry.RecordFailure(error);
            throw;
        }
    }

    /// <summary>
    /// Validates the request and atomic store capability, loads or prepares conversation data, shapes
    /// completed history and begins a journal scope for the current turn.
    /// </summary>
    private async Task<(JournaledTurnScope Scope, ConversationData Data, IJournaledConversationCommitStore CommitStore, ToolExecutionJournalOptions Options)> BeginJournaledScopeAsync(
        ConversationTurnRequest request, IChatClient client, Guid conversationId, Guid turnId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(client);
        request.Validate();
        ToolExecutionJournalOptions options = this.journalDependencies.Options with { };
        options.Validate();
        IJournaledConversationCommitStore commitStore = JournaledConversationCapabilities.RequireAtomicCommit(
            this.store, this.journalDependencies.Journal?.Store);
        ToolExecutionJournal journal = this.journalDependencies.Journal ?? new ToolExecutionJournal(commitStore.JournalStore, this.timeProvider, options);
        DateTimeOffset now = this.timeProvider.GetUtcNow();
        ConversationData data = request.ConversationId is not null
            ? await this.store.GetConversationAsync(conversationId, cancellationToken).ConfigureAwait(false)
              ?? throw new KeyNotFoundException($"Conversation {conversationId} not found.")
            : new ConversationData(conversationId, null, request.Path, now, now, false, false, []);
        IReadOnlyList<ChatMessage> shaped = data.Messages;
        if (this.contextBuilder is not null)
        {
            shaped = await this.contextBuilder.BuildAsync(data.Messages, new ContextProcessingContext
            {
                Options = request.Options,
                ClientMetadata = client.GetService(typeof(ChatClientMetadata)) as ChatClientMetadata
            }, cancellationToken).ConfigureAwait(false);
        }

        JournaledTurnStart start = new(new JournaledTurnIdentity(turnId, conversationId, options.ResolveOwnerId()),
            ExecutionPersistenceMode.ConversationStore, data.Messages, [request.UserMessage], shaped, data.Messages.Count);
        JournaledTurnScope scope = await JournaledTurnScope.BeginAsync(journal, start,
            this.journalDependencies.Executor, this.timeProvider, options, cancellationToken).ConfigureAwait(false);
        return (scope, data, commitStore, options);
    }

    /// <summary>
    /// Atomically commits prepared turn messages and journal completion, reconciles acknowledgement
    /// failures against stored evidence and records ancillary post-commit diagnostics.
    /// </summary>
    private async Task<(ConversationTurnCommitResult Result, Exception? PostCommitError)> CommitJournaledTurnAsync(
        JournaledTurnScope scope, IJournaledConversationCommitStore store, ConversationData? creation,
        IChatClient client, ToolExecutionJournalOptions options, TurnTelemetry telemetry, CancellationToken cancellationToken)
    {
        PreparedTurnCompletion prepared;
        try
        {
            prepared = scope.PrepareCommit();
        }
        catch (Exception error)
        {
            await scope.AbortWithErrorAsync(error, TurnInterruptionReason.JournalFailure).ConfigureAwait(false);
            throw;
        }

        Exception? acknowledgementError = null;
        ExecutionTurnRecord completed;
        try
        {
            JournaledConversationCommitResult committed = creation is null
                ? await store.CommitAppendAsync(new JournaledConversationAppend(scope.ConversationId!.Value, prepared.Messages,
                    scope.CompletedHistory.Count, prepared.Identity, prepared.ExpectedJournalVersion, prepared.FinalSnapshot), cancellationToken).ConfigureAwait(false)
                : await store.CommitCreateAsync(new JournaledConversationCreate(creation with { Messages = prepared.Messages }, prepared.Identity,
                    prepared.ExpectedJournalVersion, prepared.FinalSnapshot), cancellationToken).ConfigureAwait(false);
            scope.ApplyCommittedCompletion(committed.CompletedTurn);
            completed = committed.CompletedTurn;
        }
        catch (Exception error)
        {
            // A read failure leaves ownership/durability unknown. Never issue a speculative cleanup write.
            ExecutionReviewRecord review;
            try
            {
                review = await this.ReadCommitStateAsync(store.JournalStore, scope.TurnId, options).ConfigureAwait(false);
            }
            catch (Exception readError)
            {
                scope.PreserveCommitEvidence();
                throw new JournaledConversationCommitException(scope.TurnId, scope.ConversationId!.Value, true,
                    new AggregateException(error, readError));
            }

            if (MatchesCompletion(review.Turn, prepared))
            {
                scope.ApplyCommittedCompletion(review.Turn);
                completed = review.Turn;
            }
            else if (review.Status == ExecutionTurnStatus.Completed)
            {
                scope.PreserveCommitEvidence();
                throw new JournaledConversationCommitException(scope.TurnId, scope.ConversationId!.Value, true, error);
            }
            else
            {
                try
                {
                    if (review.Status == ExecutionTurnStatus.Active)
                    {
                        await scope.AbortWithErrorAsync(error, TurnInterruptionReason.CommitFailure).ConfigureAwait(false);
                    }
                    else
                    {
                        scope.PreserveCommitEvidence();
                    }
                }
                catch (Exception cleanupError)
                {
                    // A terminal-state race during cleanup must not overwrite a completed commit.
                    ExecutionReviewRecord? latest = null;
                    try
                    {
                        latest = await this.ReadCommitStateAsync(store.JournalStore, scope.TurnId, options).ConfigureAwait(false);
                    }
                    catch
                    {
                    }

                    scope.PreserveCommitEvidence();
                    if (latest is not null && MatchesCompletion(latest.Turn, prepared))
                    {
                        scope.ApplyCommittedCompletion(latest.Turn);
                        return await this.FinishJournaledCommitAsync(scope, prepared, latest.Turn, client,
                            error, telemetry, cancellationToken).ConfigureAwait(false);
                    }

                    throw new JournaledConversationCommitException(scope.TurnId, scope.ConversationId!.Value,
                        latest is null || latest.Status == ExecutionTurnStatus.Completed, new AggregateException(error, cleanupError));
                }

                throw;
            }

            acknowledgementError = error;
        }

        return await this.FinishJournaledCommitAsync(scope, prepared, completed, client, acknowledgementError, telemetry, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Reads authoritative journal state for commit reconciliation within the configured cleanup timeout.
    /// </summary>
    private async Task<ExecutionReviewRecord> ReadCommitStateAsync(IToolExecutionJournalStore store,
        Guid turnId, ToolExecutionJournalOptions options)
    {
        using CancellationTokenSource cleanup = new(options.CleanupTimeout, this.timeProvider);
        ExecutionReviewRecord? review = await store.GetReviewAsync(turnId, cleanup.Token).WaitAsync(cleanup.Token).ConfigureAwait(false);
        return review ?? throw new InvalidOperationException("The journal disappeared during commit reconciliation.");
    }

    /// <summary>
    /// Records per-call usage after a confirmed commit and returns the result with any ancillary failure diagnostics.
    /// </summary>
    private async Task<(ConversationTurnCommitResult Result, Exception? PostCommitError)> FinishJournaledCommitAsync(
        JournaledTurnScope scope, PreparedTurnCompletion prepared, ExecutionTurnRecord completed, IChatClient client,
        Exception? acknowledgementError, TurnTelemetry telemetry, CancellationToken cancellationToken)
    {
        telemetry.RecordHistoryCommit(prepared.Responses.Count);
        List<PostCommitDiagnostic> diagnostics = [];
        Exception? postCommitError = acknowledgementError;
        if (acknowledgementError is not null)
        {
            diagnostics.Add(new PostCommitDiagnostic("commit acknowledgement", JournalCodec.CaptureException(acknowledgementError)));
        }

        int? requestIndex = null;
        try
        {
            UsageRecord[] usage = this.PrepareTurnUsage(scope.ConversationId!.Value, scope.TurnId, prepared.Responses, client);
            for (int i = 0; i < usage.Length; i++)
            {
                requestIndex = i;
                await this.store.RecordUsageAsync(usage[i], cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception error)
        {
            diagnostics.Add(new PostCommitDiagnostic("usage", JournalCodec.CaptureException(error), requestIndex));
            postCommitError = postCommitError is null ? error : new AggregateException(postCommitError, error);
        }

        if (postCommitError is not null)
        {
            telemetry.RecordFailure(postCommitError);
        }

        return (new ConversationTurnCommitResult(completed, scope.ConversationId!.Value, prepared.Responses, diagnostics), postCommitError);
    }
}
