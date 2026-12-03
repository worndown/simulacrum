using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Core.Execution;
using Simulacrum.AI.Execution;
using Simulacrum.AI.Storage.Sqlite.Entities;
using Simulacrum.AI.Storage.Sqlite.Mapping;

namespace Simulacrum.AI.Storage.Sqlite;

/// <summary>
/// Commits conversation messages and journal completion together in a single SQLite transaction.
/// </summary>
public sealed partial class SqliteConversationStore : IJournaledConversationCommitStore
{
    /// <summary>
    /// Journal store participating in this store's atomic conversation commits.
    /// </summary>
    IToolExecutionJournalStore IJournaledConversationCommitStore.JournalStore => this;

    /// <summary>
    /// Atomically creates a conversation from the final turn snapshot and completes its journaled turn.
    /// </summary>
    Task<JournaledConversationCommitResult> IJournaledConversationCommitStore.CommitCreateAsync(
        JournaledConversationCreate request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Conversation);
        ConversationPath.Validate(request.Conversation.Path);
        return this.CommitJournaledAsync(request.Conversation.Id, request.Conversation.Messages, 0,
            request.Identity, request.ExpectedJournalVersion, request.FinalSnapshot, request.Conversation, cancellationToken);
    }

    /// <summary>
    /// Atomically appends the final turn messages and completes the journal when concurrency checks succeed.
    /// </summary>
    Task<JournaledConversationCommitResult> IJournaledConversationCommitStore.CommitAppendAsync(
        JournaledConversationAppend request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return this.CommitJournaledAsync(request.ConversationId, request.NewMessages, request.ExpectedNextOrderIndex,
            request.Identity, request.ExpectedJournalVersion, request.FinalSnapshot, null, cancellationToken);
    }

    /// <summary>
    /// Validates final transcript and invocation evidence, then atomically commits messages and journal completion.
    /// </summary>
    private async Task<JournaledConversationCommitResult> CommitJournaledAsync(Guid conversationId,
        IReadOnlyList<ChatMessage> messages, int baseCount, JournaledTurnIdentity identity, long expectedVersion,
        TurnTranscriptSnapshot finalSnapshot, ConversationData? creation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(messages);
        ArgumentNullException.ThrowIfNull(finalSnapshot);
        ArgumentOutOfRangeException.ThrowIfNegative(baseCount);
        if (conversationId == Guid.Empty || identity.ConversationId != conversationId)
        {
            throw new ArgumentException("Commit conversation identity does not match.");
        }

        // Detach and serialize before taking the write lock. History uses the same safe evidence.
        JournalCapture<TurnTranscriptSnapshot> captured = JournalCodec.CaptureTranscript(finalSnapshot);
        if (!captured.Captured)
        {
            throw CaptureFailure(identity, null, "CommitConversation", captured.Errors[0]);
        }

        TurnTranscriptSnapshot final = captured.Value!;
        JournalCapture<TurnTranscriptSnapshot> supplied = JournalCodec.CaptureTranscript(finalSnapshot with { Messages = messages });
        if (!supplied.Captured)
        {
            throw CaptureFailure(identity, null, "CommitConversation", supplied.Errors[0]);
        }

        if (JournalCodec.Serialize(final.Messages) != JournalCodec.Serialize(supplied.Value!.Messages))
        {
            throw new ArgumentException("Committed messages must match the final current-turn snapshot.");
        }

        Guid[] ids = final.Messages.Select(m => Guid.TryParse(m.MessageId, out Guid id) && id != Guid.Empty
            ? id
            : throw new ArgumentException("Commit messages require stable GUID IDs.")).ToArray();
        if (ids.Distinct().Count() != ids.Length)
        {
            throw new ArgumentException("Commit message IDs must be distinct.");
        }

        MessageEntity[] rows = final.Messages.Select((m, i) => MessageMapper.ToEntity(m, conversationId,
            checked(baseCount + i), final.CapturedAt)).ToArray();

        await using ConversationDbContext db = await this.CreateContextAsync(cancellationToken).ConfigureAwait(false);
        await using SqliteTransaction tx = await BeginWriteTransactionAsync(db, cancellationToken).ConfigureAwait(false);
        ExecutionTurnEntity journal = await LoadJournalAsync(db, identity.TurnId, cancellationToken).ConfigureAwait(false);
        ExecutionTurnRecord turn = JournalMapper.ToRecord(journal);
        ToolExecutionRecord[] attempts = journal.Attempts.Select(a => JournalMapper.ToRecord(a, turn.Identity)).ToArray();
        ExecutionJournalInvariants.ValidateAtomicCompletion(turn, identity, expectedVersion, final, final.CapturedAt, true, attempts);
        Dictionary<(string CallId, string Name), int> calls = final.Messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>()
            .GroupBy(c => (c.CallId, c.Name)).ToDictionary(g => g.Key, g => g.Count());
        Dictionary<(string? CallId, string ToolName), int> observations = attempts.GroupBy(a => a.Position).Select(g => g.First())
            .GroupBy(a => (a.CallId, a.ToolName)).ToDictionary(g => g.Key, g => g.Count());
        if (calls.Count != observations.Count || calls.Any(c => observations.GetValueOrDefault(c.Key) != c.Value))
        {
            throw new JournalInvalidTransitionException(identity.TurnId, "Every committed call occurrence requires durable invocation evidence.");
        }

        if (turn.BaseMessageCount != baseCount)
        {
            throw new ArgumentException("Commit base message count does not match the turn.");
        }

        ConversationEntity? conversation = await db.Conversations.SingleOrDefaultAsync(c => c.Id == conversationId, cancellationToken).ConfigureAwait(false);
        if (creation is not null)
        {
            if (conversation is not null)
            {
                throw new ConcurrencyConflictException(conversationId, "conversation already exists");
            }

            await EnsureFoldersAsync(db, creation.Path, cancellationToken).ConfigureAwait(false);
            conversation = new ConversationEntity
            {
                Id = conversationId, Name = creation.Name, Path = creation.Path,
                CreatedAt = creation.CreatedAt, UpdatedAt = final.CapturedAt,
                IsFavorite = creation.IsFavorite, IsArchived = creation.IsArchived
            };
            db.Conversations.Add(conversation);
        }
        else
        {
            if (conversation is null)
            {
                throw new KeyNotFoundException($"Conversation {conversationId} not found.");
            }

            int currentCount = await db.Messages.CountAsync(m => m.ConversationId == conversationId, cancellationToken).ConfigureAwait(false);
            if (currentCount != baseCount)
            {
                throw new ConcurrencyConflictException(conversationId, "append order index mismatch");
            }

            conversation.UpdatedAt = this.NextToken(conversation.UpdatedAt);
        }

        db.Messages.AddRange(rows);
        journal.TranscriptSnapshotsJson = JournalCodec.SerializeSnapshots(turn.Snapshots.Append(final).ToArray(), JournalCodec.PayloadVersion);
        journal.LatestSnapshotSequence = final.Sequence;
        journal.TranscriptPayloadVersion = JournalCodec.PayloadVersion;
        journal.Status = ExecutionTurnStatus.Completed;
        journal.CompletedAt = final.CapturedAt;
        journal.UpdatedAt = final.CapturedAt;
        journal.Version = checked(journal.Version + 1);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new JournaledConversationCommitResult(JournalMapper.ToRecord(journal), identity.TurnId, conversationId,
            checked(baseCount + rows.Length), conversation.UpdatedAt);
    }
}