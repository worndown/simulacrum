using System.Text.Json;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Chat.Querying;
using Simulacrum.AI.Execution;

namespace Simulacrum.AI.Storage.Sqlite.Tests;

internal sealed class JournalConversationFunction(Func<CancellationToken, ValueTask<object?>> invoke) : AIFunction
{
    public override string Name => "echo";
    public override JsonElement JsonSchema => JsonSerializer.SerializeToElement(new { type = "object" });
    protected override ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken) => invoke(cancellationToken);
}

// The history and atomic capabilities still use real SQLite; faults target acknowledgement and reads.
internal sealed class JournalConversationFaultStore(SqliteConversationStore inner) : IConversationStore, IJournaledConversationCommitStore
{
    public Task ExportStoreAsync(string destinationPath, bool includeArchived, bool overwrite, CancellationToken cancellationToken = default) => inner.ExportStoreAsync(destinationPath, includeArchived, overwrite, cancellationToken);
    public Task ImportStoreAsync(string path, CancellationToken cancellationToken = default) => inner.ImportStoreAsync(path, cancellationToken);
    public Task ExportConversationAsync(Guid id, string filename, bool overwrite = false, CancellationToken cancellationToken = default) => inner.ExportConversationAsync(id, filename, overwrite, cancellationToken);
    public Task<Guid> ImportConversationAsync(string filename, CancellationToken cancellationToken = default) => inner.ImportConversationAsync(filename, cancellationToken);
    public Exception? BeforeCommit { get; set; }
    public Exception? AfterCommit { get; set; }
    public Exception? UsageError { get; set; }
    public bool StaleFirstCommitRead { get; set; }
    public int CommitCalls { get; private set; }
    public int UsageCalls { get; private set; }
    public Func<Task>? AfterAtomicCommit { get; set; }
    public JournalConversationFaultLedger Ledger { get; } = new(inner);

    public Task RecordUsageAsync(UsageRecord usage, CancellationToken cancellationToken = default)
    {
        this.UsageCalls++;
        return this.UsageError is not null && this.UsageCalls == 2 ? Task.FromException(this.UsageError) : inner.RecordUsageAsync(usage, cancellationToken);
    }

    public Task<ConversationData?> GetConversationAsync(Guid id, CancellationToken cancellationToken = default) => inner.GetConversationAsync(id, cancellationToken);
    public Task<ConversationMetadata?> GetConversationMetadataAsync(Guid id, CancellationToken cancellationToken = default) => inner.GetConversationMetadataAsync(id, cancellationToken);
    public Task<IReadOnlyList<ConversationMetadata>> GetConversationsAsync(ConversationQuery query, CancellationToken cancellationToken = default) => inner.GetConversationsAsync(query, cancellationToken);
    public Task<IReadOnlyList<ConversationMetadata>> SearchAsync(string text, ConversationQuery query, CancellationToken cancellationToken = default) => inner.SearchAsync(text, query, cancellationToken);
    public Task<IReadOnlyList<ConversationMetadata>> SearchRawAsync(string text, ConversationQuery query, CancellationToken cancellationToken = default) => inner.SearchRawAsync(text, query, cancellationToken);
    public Task CreateAsync(Conversation conversation, CancellationToken cancellationToken = default) => inner.CreateAsync(conversation, cancellationToken);
    public Task<IReadOnlyList<string>> GetFoldersAsync(string path = "/", bool recursive = false, CancellationToken cancellationToken = default) => inner.GetFoldersAsync(path, recursive, cancellationToken);
    public Task CreateFolderAsync(string path, CancellationToken cancellationToken = default) => inner.CreateFolderAsync(path, cancellationToken);
    public Task MoveFolderAsync(string source, string destination, CancellationToken cancellationToken = default) => inner.MoveFolderAsync(source, destination, cancellationToken);
    public Task DeleteFolderAsync(string path, bool recursive = false, CancellationToken cancellationToken = default) => inner.DeleteFolderAsync(path, recursive, cancellationToken);
    public Task UpdatePathAsync(Guid id, string path, DateTimeOffset expected, CancellationToken cancellationToken = default) => inner.UpdatePathAsync(id, path, expected, cancellationToken);
    public Task AppendMessagesAsync(Guid id, IReadOnlyList<ChatMessage> messages, int expected, CancellationToken cancellationToken = default) => inner.AppendMessagesAsync(id, messages, expected, cancellationToken);
    public Task UpdateNameAsync(Guid id, string name, DateTimeOffset expected, CancellationToken cancellationToken = default) => inner.UpdateNameAsync(id, name, expected, cancellationToken);
    public Task UpdateFlagsAsync(Guid id, bool? favorite, bool? archived, DateTimeOffset expected, CancellationToken cancellationToken = default) => inner.UpdateFlagsAsync(id, favorite, archived, expected, cancellationToken);
    public Task DeleteAsync(Guid id, DateTimeOffset expected, CancellationToken cancellationToken = default) => inner.DeleteAsync(id, expected, cancellationToken);
    public Task DeleteMultipleAsync(IReadOnlyList<Guid> ids, CancellationToken cancellationToken = default) => inner.DeleteMultipleAsync(ids, cancellationToken);
    public Task CompactAsync(CancellationToken cancellationToken = default) => inner.CompactAsync(cancellationToken);
    public Task<IReadOnlyList<UsageRecord>> GetUsageAsync(UsageQuery query, CancellationToken cancellationToken = default) => inner.GetUsageAsync(query, cancellationToken);
    public IToolExecutionJournalStore JournalStore => this.Ledger;

    public Task<JournaledConversationCommitResult> CommitCreateAsync(JournaledConversationCreate request, CancellationToken cancellationToken = default)
        => this.Commit(request.Identity.TurnId, () => ((IJournaledConversationCommitStore)inner).CommitCreateAsync(request, cancellationToken));

    public Task<JournaledConversationCommitResult> CommitAppendAsync(JournaledConversationAppend request, CancellationToken cancellationToken = default)
        => this.Commit(request.Identity.TurnId, () => ((IJournaledConversationCommitStore)inner).CommitAppendAsync(request, cancellationToken));

    private async Task<JournaledConversationCommitResult> Commit(Guid turnId, Func<Task<JournaledConversationCommitResult>> action)
    {
        this.CommitCalls++;
        if (this.BeforeCommit is not null)
        {
            throw this.BeforeCommit;
        }

        ExecutionReviewRecord? stale = this.StaleFirstCommitRead ? await ((IToolExecutionJournalStore)inner).GetReviewAsync(turnId) : null;
        JournaledConversationCommitResult result = await action();
        if (this.AfterAtomicCommit is not null)
        {
            await this.AfterAtomicCommit();
        }

        this.Ledger.ReadOverrideOnce = stale;
        if (this.AfterCommit is not null)
        {
            throw this.AfterCommit;
        }

        return result;
    }
}

internal sealed class JournalConversationFaultLedger(IToolExecutionJournalStore inner) : IToolExecutionJournalStore
{
    public Exception? ReadError { get; set; }
    public Exception? CheckpointError { get; set; }
    public Exception? OutcomeError { get; set; }
    public ExecutionReviewRecord? ReadOverrideOnce { get; set; }
    public int InterruptCalls { get; private set; }
    public Func<Task>? AfterCheckpoint { get; set; }
    public Func<Task>? BeforeOutcome { get; set; }
    public Func<Task>? AfterOutcome { get; set; }
    public Task<ExecutionTurnRecord> BeginTurnAsync(BeginExecutionTurn request, CancellationToken cancellationToken = default) => inner.BeginTurnAsync(request, cancellationToken);
    public Task<ExecutionTurnRecord> SaveSnapshotAsync(ExecutionWrite write, CancellationToken cancellationToken = default) => inner.SaveSnapshotAsync(write, cancellationToken);

    public async Task<ExecutionTurnRecord> CheckpointInvocationAsync(ExecutionWrite write, ToolInvocationCheckpoint checkpoint, CancellationToken cancellationToken = default)
    {
        if (this.CheckpointError is not null)
        {
            throw this.CheckpointError;
        }

        ExecutionTurnRecord result = await inner.CheckpointInvocationAsync(write, checkpoint, cancellationToken);
        if (this.AfterCheckpoint is not null)
        {
            await this.AfterCheckpoint();
        }

        return result;
    }

    public Task<ExecutionTurnRecord> RecordNotInvokedAsync(ExecutionWrite write, FunctionCallContent call, ToolCallPosition position, ToolInvocationOutcome outcome, CancellationToken cancellationToken = default)
        => inner.RecordNotInvokedAsync(write, call, position, outcome, cancellationToken);

    public async Task<ExecutionTurnRecord> RecordOutcomeAsync(ExecutionWrite write, ToolInvocationOutcome outcome, CancellationToken cancellationToken = default)
    {
        if (this.OutcomeError is not null)
        {
            throw this.OutcomeError;
        }

        if (this.BeforeOutcome is not null)
        {
            await this.BeforeOutcome();
        }

        ExecutionTurnRecord result = await inner.RecordOutcomeAsync(write, outcome, cancellationToken);
        if (this.AfterOutcome is not null)
        {
            await this.AfterOutcome();
        }

        return result;
    }

    public Task<ExecutionTurnRecord> InterruptTurnAsync(ExecutionWrite write, TurnInterruption interruption, IReadOnlyList<ToolErrorDiagnostic>? cleanupErrors = null, CancellationToken cancellationToken = default)
    {
        this.InterruptCalls++;
        return inner.InterruptTurnAsync(write, interruption, cleanupErrors, cancellationToken);
    }

    public Task<ExecutionTurnRecord> CompleteTurnAsync(ExecutionWrite write, bool exchangeComplete, CancellationToken cancellationToken = default) => inner.CompleteTurnAsync(write, exchangeComplete, cancellationToken);

    public Task<ExecutionReviewRecord?> GetReviewAsync(Guid turnId, CancellationToken cancellationToken = default)
    {
        if (this.ReadOverrideOnce is { } review)
        {
            this.ReadOverrideOnce = null;
            return Task.FromResult<ExecutionReviewRecord?>(review);
        }

        return this.ReadError is null ? inner.GetReviewAsync(turnId, cancellationToken) : Task.FromException<ExecutionReviewRecord?>(this.ReadError);
    }

    public Task<ExecutionReviewPage> QueryReviewsAsync(ExecutionReviewQuery query, CancellationToken cancellationToken = default) => inner.QueryReviewsAsync(query, cancellationToken);

    public Task AcknowledgeReviewAsync(Guid turnId, long expectedExecutionVersion, long expectedReviewVersion, string reviewerId, string? note = null, CancellationToken cancellationToken = default)
        => inner.AcknowledgeReviewAsync(turnId, expectedExecutionVersion, expectedReviewVersion, reviewerId, note, cancellationToken);

    public Task PurgeAsync(Guid turnId, long expectedExecutionVersion, long expectedReviewVersion, bool allowActiveTurn = false, CancellationToken cancellationToken = default)
        => inner.PurgeAsync(turnId, expectedExecutionVersion, expectedReviewVersion, allowActiveTurn, cancellationToken);
}
