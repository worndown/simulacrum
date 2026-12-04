using System.Data.Common;
using System.Linq.Expressions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Chat.Querying;
using Simulacrum.AI.Execution;
using Simulacrum.AI.Storage.Sqlite.Entities;
using Simulacrum.AI.Storage.Sqlite.Mapping;

namespace Simulacrum.AI.Storage.Sqlite;

/// <summary>
/// SQLite + EF Core implementation of <see cref="IConversationStore"/>.
/// A fresh, short-lived <see cref="ConversationDbContext"/> is created per operation from the injected
/// pooled factory, so the store is safe to use both per-request and from background scopes (e.g. auto-naming).
/// The schema is migrated lazily on first use.
/// </summary>
public sealed partial class SqliteConversationStore : IConversationStore, IDisposable, IToolExecutionJournalStore, IJournalOrphanMaintenanceStore
{
    private static readonly Expression<Func<ConversationEntity, ConversationMetadata>> ToMetadata =
        c => new ConversationMetadata(c.Id, c.Name, c.Path, c.CreatedAt, c.UpdatedAt, c.IsFavorite, c.IsArchived);

    private readonly IDbContextFactory<ConversationDbContext> contextFactory;
    private readonly SemaphoreSlim initLock = new(1, 1);
    private readonly TimeProvider timeProvider;
    private volatile bool initialized;

    /// <summary>
    /// Creates the store over a pooled context factory and a time source. Internal: construct the store
    /// through <c>AddSqliteConversations</c> or <see cref="SqliteConversationStoreFactory"/>.
    /// </summary>
    internal SqliteConversationStore(IDbContextFactory<ConversationDbContext> contextFactory, TimeProvider timeProvider)
    {
        this.contextFactory = contextFactory;
        this.timeProvider = timeProvider;
        this.Journal = new ToolExecutionJournal(this, timeProvider);
    }

    /// <summary>
    /// Review and explicitly maintain invocation evidence in this store's database.
    /// </summary>
    public ToolExecutionJournal Journal { get; }

    /// <summary>
    /// Lists conversation metadata using the requested filters, ordering, and paging.
    /// </summary>
    public async Task<IReadOnlyList<ConversationMetadata>> GetConversationsAsync(
        ConversationQuery query,
        CancellationToken cancellationToken = default)
    {
        ValidateQuery(query);
        await using ConversationDbContext db = await this.CreateContextAsync(cancellationToken).ConfigureAwait(false);

        IQueryable<ConversationEntity> q = ApplyPaging(
            ApplySort(ApplyFolderFilter(ApplyFilter(db.Conversations.AsNoTracking(), query.Filter), query), query.SortBy, query.Direction),
            query);

        return await q.Select(ToMetadata).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Loads a conversation and its ordered messages, or returns <c>null</c> if it does not exist.
    /// </summary>
    public async Task<ConversationData?> GetConversationAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using ConversationDbContext db = await this.CreateContextAsync(cancellationToken).ConfigureAwait(false);

        ConversationEntity? entity = await db.Conversations
            .AsNoTracking()
            .Include(c => c.Messages)
            .ThenInclude(m => m.Contents)
            .FirstOrDefaultAsync(c => c.Id == id, cancellationToken)
            .ConfigureAwait(false);

        if (entity is null)
        {
            return null;
        }

        List<ChatMessage> messages = entity.Messages
            .OrderBy(m => m.OrderIndex)
            .Select(MessageMapper.ToChatMessage)
            .ToList();

        return new ConversationData(
            entity.Id, entity.Name, entity.Path, entity.CreatedAt, entity.UpdatedAt, entity.IsFavorite, entity.IsArchived, messages);
    }

    /// <summary>
    /// Loads conversation metadata, including its concurrency token, or returns <c>null</c> if absent.
    /// </summary>
    public async Task<ConversationMetadata?> GetConversationMetadataAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using ConversationDbContext db = await this.CreateContextAsync(cancellationToken).ConfigureAwait(false);

        return await db.Conversations
            .AsNoTracking()
            .Where(c => c.Id == id)
            .Select(ToMetadata)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Searches conversation titles and message text for a literal phrase using the requested query options.
    /// </summary>
    public Task<IReadOnlyList<ConversationMetadata>> SearchAsync(
        string searchText,
        ConversationQuery query,
        CancellationToken cancellationToken = default)
    {
        ValidateQuery(query);
        if (string.IsNullOrWhiteSpace(searchText))
        {
            return Task.FromResult<IReadOnlyList<ConversationMetadata>>([]);
        }

        return this.SearchCoreAsync(ToFtsPhrase(searchText), query, raw: false, cancellationToken);
    }

    /// <summary>
    /// Searches conversation titles and message text using a raw FTS5 expression and the requested query options.
    /// </summary>
    public Task<IReadOnlyList<ConversationMetadata>> SearchRawAsync(
        string ftsExpression,
        ConversationQuery query,
        CancellationToken cancellationToken = default)
    {
        ValidateQuery(query);
        ArgumentNullException.ThrowIfNull(ftsExpression);
        return this.SearchCoreAsync(ftsExpression, query, raw: true, cancellationToken);
    }

    /// <summary>
    /// Atomically persists a new conversation, its initial messages, and any missing containing folders.
    /// </summary>
    public async Task CreateAsync(Conversation conversation, CancellationToken cancellationToken = default)
    {
        ConversationPath.Validate(conversation.Path);
        ConversationEntity entity = CreateConversationEntity(new ConversationData(conversation.Id, conversation.Name,
            conversation.Path, conversation.CreatedAt, conversation.UpdatedAt, conversation.IsFavorite,
            conversation.IsArchived, conversation.Messages), this.timeProvider.GetUtcNow());
        await using ConversationDbContext db = await this.CreateContextAsync(cancellationToken).ConfigureAwait(false);
        await using SqliteTransaction tx = await BeginWriteTransactionAsync(db, cancellationToken).ConfigureAwait(false);
        await InsertConversationAsync(db, entity, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Creates a conversation entity from conversation data.
    /// </summary>
    private static ConversationEntity CreateConversationEntity(ConversationData conversation, DateTimeOffset messageCreatedAt)
    {
        ConversationEntity entity = new()
        {
            Id = conversation.Id,
            Name = conversation.Name,
            Path = conversation.Path,
            CreatedAt = conversation.CreatedAt,
            UpdatedAt = conversation.UpdatedAt,
            IsFavorite = conversation.IsFavorite,
            IsArchived = conversation.IsArchived
        };

        int index = 0;
        foreach (ChatMessage message in conversation.Messages)
        {
            entity.Messages.Add(MessageMapper.ToEntity(message, conversation.Id, index++, messageCreatedAt));
        }

        return entity;
    }

    /// <summary>
    /// The caller owns the write transaction. Folders and the content/FTS trigger writes
    /// participate in it, whether inserting one conversation or restoring a complete backup.
    /// </summary>
    private static async Task InsertConversationAsync(ConversationDbContext db, ConversationEntity entity, CancellationToken cancellationToken)
    {
        await EnsureFoldersAsync(db, entity.Path, cancellationToken).ConfigureAwait(false);
        db.Conversations.Add(entity);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Atomically moves a conversation to a folder when its concurrency token matches, creating missing folders.
    /// </summary>
    public async Task UpdatePathAsync(Guid id, string path, DateTimeOffset expectedUpdatedAt, CancellationToken cancellationToken = default)
    {
        ConversationPath.Validate(path);
        await using ConversationDbContext db = await this.CreateContextAsync(cancellationToken).ConfigureAwait(false);
        await using SqliteTransaction tx = await BeginWriteTransactionAsync(db, cancellationToken).ConfigureAwait(false);

        ConversationEntity conversation = await db.Conversations.FirstOrDefaultAsync(c => c.Id == id, cancellationToken).ConfigureAwait(false)
                                          ?? throw new KeyNotFoundException($"Conversation {id} not found.");
        if (conversation.UpdatedAt != expectedUpdatedAt)
        {
            throw new ConcurrencyConflictException(id, "UpdatedAt token mismatch");
        }

        await EnsureFoldersAsync(db, path, cancellationToken).ConfigureAwait(false);
        conversation.Path = path;
        conversation.UpdatedAt = this.NextToken(conversation.UpdatedAt);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Lists direct child folders or all descendants as absolute paths in ascending ordinal order.
    /// </summary>
    public async Task<IReadOnlyList<string>> GetFoldersAsync(string path = ConversationPath.Root, bool recursive = false, CancellationToken cancellationToken = default)
    {
        ConversationPath.Validate(path);
        await using ConversationDbContext db = await this.CreateContextAsync(cancellationToken).ConfigureAwait(false);
        string prefix = DescendantPrefix(path);
        IQueryable<FolderEntity> folders = db.Folders.AsNoTracking();
        folders = recursive
            ? folders.Where(f => f.Path != path && f.Path.IndexOf(prefix) == 0)
            : folders.Where(f => f.ParentPath == path);
        List<string> paths = await folders.Select(f => f.Path).ToListAsync(cancellationToken).ConfigureAwait(false);

        // Ordinal .NET ordering also covers supplementary Unicode characters consistently.
        paths.Sort(StringComparer.Ordinal);
        return paths;
    }

    /// <summary>
    /// Atomically creates a folder and its missing ancestors, leaving existing folders intact.
    /// </summary>
    public async Task CreateFolderAsync(string path, CancellationToken cancellationToken = default)
    {
        ConversationPath.Validate(path);
        await using ConversationDbContext db = await this.CreateContextAsync(cancellationToken).ConfigureAwait(false);
        await using SqliteTransaction tx = await BeginWriteTransactionAsync(db, cancellationToken).ConfigureAwait(false);
        await EnsureFoldersAsync(db, path, cancellationToken).ConfigureAwait(false);
        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Atomically moves a folder subtree and its conversations, creating missing destination ancestors.
    /// </summary>
    public async Task MoveFolderAsync(string sourcePath, string destinationPath, CancellationToken cancellationToken = default)
    {
        ConversationPath.Validate(sourcePath);
        ConversationPath.Validate(destinationPath);
        RejectRootMutation(sourcePath);
        await using ConversationDbContext db = await this.CreateContextAsync(cancellationToken).ConfigureAwait(false);
        await using SqliteTransaction tx = await BeginWriteTransactionAsync(db, cancellationToken).ConfigureAwait(false);
        await RequireFolderAsync(db, sourcePath, cancellationToken).ConfigureAwait(false);
        if (sourcePath == destinationPath)
        {
            return;
        }

        if (destinationPath.StartsWith(DescendantPrefix(sourcePath), StringComparison.Ordinal))
        {
            throw new InvalidOperationException("A folder cannot be moved inside its own subtree.");
        }

        if (await db.Folders.AnyAsync(f => f.Path == destinationPath, cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidOperationException($"Destination folder '{destinationPath}' already exists.");
        }

        string prefix = DescendantPrefix(sourcePath);
        List<string> sourceFolders = await db.Folders.AsNoTracking()
            .Where(f => f.Path == sourcePath || f.Path.IndexOf(prefix) == 0)
            .Select(f => f.Path).ToListAsync(cancellationToken).ConfigureAwait(false);
        await EnsureFoldersAsync(db, destinationPath, cancellationToken).ConfigureAwait(false);
        foreach (string source in sourceFolders.Where(p => p != sourcePath).OrderBy(p => p.Length))
        {
            string destination = destinationPath + source[sourcePath.Length..];
            db.Folders.Add(new FolderEntity { Path = destination, ParentPath = ParentPath(destination) });
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        List<ConversationEntity> conversations = await db.Conversations
            .Where(c => c.Path == sourcePath || c.Path.IndexOf(prefix) == 0)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (ConversationEntity conversation in conversations)
        {
            conversation.Path = destinationPath + conversation.Path[sourcePath.Length..];
            conversation.UpdatedAt = this.NextToken(conversation.UpdatedAt);
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await DeleteFoldersAsync(db, sourceFolders, cancellationToken).ConfigureAwait(false);
        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Deletes an empty folder, or atomically deletes its subtree and conversations when recursive deletion is requested.
    /// </summary>
    public async Task DeleteFolderAsync(string path, bool recursive = false, CancellationToken cancellationToken = default)
    {
        ConversationPath.Validate(path);
        RejectRootMutation(path);
        await using ConversationDbContext db = await this.CreateContextAsync(cancellationToken).ConfigureAwait(false);
        await using SqliteTransaction tx = await BeginWriteTransactionAsync(db, cancellationToken).ConfigureAwait(false);
        await RequireFolderAsync(db, path, cancellationToken).ConfigureAwait(false);
        if (!recursive)
        {
            if (await db.Folders.AnyAsync(f => f.ParentPath == path, cancellationToken).ConfigureAwait(false)
                || await db.Conversations.AnyAsync(c => c.Path == path, cancellationToken).ConfigureAwait(false))
            {
                throw new InvalidOperationException($"Folder '{path}' is not empty.");
            }

            await db.Folders.Where(f => f.Path == path).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        }
        else
        {
            string prefix = DescendantPrefix(path);
            List<string> folders = await db.Folders.AsNoTracking()
                .Where(f => f.Path == path || f.Path.IndexOf(prefix) == 0)
                .Select(f => f.Path).ToListAsync(cancellationToken).ConfigureAwait(false);
            await db.Conversations.Where(c => c.Path == path || c.Path.IndexOf(prefix) == 0)
                .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await DeleteFoldersAsync(db, folders, cancellationToken).ConfigureAwait(false);
        }

        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Atomically appends messages when the expected next message index matches the stored message count.
    /// </summary>
    public async Task AppendMessagesAsync(
        Guid id,
        IReadOnlyList<ChatMessage> newMessages,
        int expectedNextOrderIndex,
        CancellationToken cancellationToken = default)
    {
        await using ConversationDbContext db = await this.CreateContextAsync(cancellationToken).ConfigureAwait(false);
        await using SqliteTransaction tx = await BeginWriteTransactionAsync(db, cancellationToken).ConfigureAwait(false);

        ConversationEntity conversation = await db.Conversations
                                              .FirstOrDefaultAsync(c => c.Id == id, cancellationToken)
                                              .ConfigureAwait(false)
                                          ?? throw new KeyNotFoundException($"Conversation {id} not found.");

        int currentCount = await db.Messages
            .CountAsync(m => m.ConversationId == id, cancellationToken)
            .ConfigureAwait(false);

        if (currentCount != expectedNextOrderIndex)
        {
            throw new ConcurrencyConflictException(id, "append order index mismatch");
        }

        int index = expectedNextOrderIndex;
        foreach (ChatMessage message in newMessages)
        {
            db.Messages.Add(MessageMapper.ToEntity(message, id, index++, this.timeProvider.GetUtcNow()));
        }

        conversation.UpdatedAt = this.NextToken(conversation.UpdatedAt);

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Updates a conversation's title and advances its concurrency token when the expected token matches.
    /// </summary>
    public async Task UpdateNameAsync(
        Guid id,
        string name,
        DateTimeOffset expectedUpdatedAt,
        CancellationToken cancellationToken = default)
    {
        await using ConversationDbContext db = await this.CreateContextAsync(cancellationToken).ConfigureAwait(false);
        await using SqliteTransaction tx = await BeginWriteTransactionAsync(db, cancellationToken).ConfigureAwait(false);

        DateTimeOffset newUpdatedAt = this.NextToken(expectedUpdatedAt);
        int affected = await db.Conversations
            .Where(c => c.Id == id && c.UpdatedAt == expectedUpdatedAt)
            .ExecuteUpdateAsync(
                s => s.SetProperty(c => c.Name, name).SetProperty(c => c.UpdatedAt, newUpdatedAt),
                cancellationToken)
            .ConfigureAwait(false);

        if (affected == 0)
        {
            await ThrowConflictOrNotFoundAsync(db, id, cancellationToken).ConfigureAwait(false);
        }

        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Updates the supplied favorite and archive flags and advances the concurrency token when the expected token matches.
    /// </summary>
    public async Task UpdateFlagsAsync(
        Guid id,
        bool? isFavorite,
        bool? isArchived,
        DateTimeOffset expectedUpdatedAt,
        CancellationToken cancellationToken = default)
    {
        await using ConversationDbContext db = await this.CreateContextAsync(cancellationToken).ConfigureAwait(false);
        await using SqliteTransaction tx = await BeginWriteTransactionAsync(db, cancellationToken).ConfigureAwait(false);

        DateTimeOffset newUpdatedAt = this.NextToken(expectedUpdatedAt);
        int affected = await db.Conversations
            .Where(c => c.Id == id && c.UpdatedAt == expectedUpdatedAt)
            .ExecuteUpdateAsync(
                s => s
                    .SetProperty(c => c.IsFavorite, c => isFavorite ?? c.IsFavorite)
                    .SetProperty(c => c.IsArchived, c => isArchived ?? c.IsArchived)
                    .SetProperty(c => c.UpdatedAt, newUpdatedAt),
                cancellationToken)
            .ConfigureAwait(false);

        if (affected == 0)
        {
            await ThrowConflictOrNotFoundAsync(db, id, cancellationToken).ConfigureAwait(false);
        }

        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Deletes a conversation and its messages when the expected concurrency token matches, preserving usage and journal rows.
    /// </summary>
    public async Task DeleteAsync(Guid id, DateTimeOffset expectedUpdatedAt, CancellationToken cancellationToken = default)
    {
        await using ConversationDbContext db = await this.CreateContextAsync(cancellationToken).ConfigureAwait(false);
        await using SqliteTransaction tx = await BeginWriteTransactionAsync(db, cancellationToken).ConfigureAwait(false);

        int affected = await db.Conversations
            .Where(c => c.Id == id && c.UpdatedAt == expectedUpdatedAt)
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);

        if (affected == 0)
        {
            await ThrowConflictOrNotFoundAsync(db, id, cancellationToken).ConfigureAwait(false);
        }

        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Deletes the specified conversations and their messages without checking concurrency tokens.
    /// </summary>
    public async Task DeleteMultipleAsync(IReadOnlyList<Guid> ids, CancellationToken cancellationToken = default)
    {
        if (ids.Count == 0)
        {
            return;
        }

        await using ConversationDbContext db = await this.CreateContextAsync(cancellationToken).ConfigureAwait(false);
        await db.Conversations
            .Where(c => ids.Contains(c.Id))
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Rebuilds the database with <c>VACUUM</c> to reclaim unused pages without changing persisted data.
    /// </summary>
    /// <remarks>
    /// Runs outside a transaction on a fresh context. Schedule during a quiet period: compaction
    /// blocks other writers and may require free disk space up to twice the database size.
    /// WAL space is reclaimed separately by checkpointing. Microsoft.Data.Sqlite executes commands
    /// synchronously, so cancellation cannot interrupt a <c>VACUUM</c> already in progress.
    /// </remarks>
    public async Task CompactAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await using ConversationDbContext db = await this.CreateContextAsync(cancellationToken).ConfigureAwait(false);
        await db.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

        using DbCommand command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = "VACUUM;";
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Appends a model-call usage record, supplying an identifier and timestamp when omitted.
    /// </summary>
    public async Task RecordUsageAsync(UsageRecord usage, CancellationToken cancellationToken = default)
    {
        await using ConversationDbContext db = await this.CreateContextAsync(cancellationToken).ConfigureAwait(false);

        db.UsageRecords.Add(new UsageRecordEntity
        {
            Id = usage.Id == Guid.Empty ? Guid.NewGuid() : usage.Id,
            ConversationId = usage.ConversationId,
            TurnId = usage.TurnId,
            MessageId = usage.MessageId,
            Provider = usage.Provider,
            Publisher = usage.Publisher,
            ModelId = usage.ModelId,
            ModelName = usage.ModelName,
            Timestamp = usage.Timestamp == default ? this.timeProvider.GetUtcNow() : usage.Timestamp,
            InputTokens = usage.InputTokens,
            OutputTokens = usage.OutputTokens,
            CachedInputTokens = usage.CachedInputTokens,
            ReasoningTokens = usage.ReasoningTokens
        });

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Queries usage records with optional filters, ordered by descending timestamp and then identifier.
    /// </summary>
    public async Task<IReadOnlyList<UsageRecord>> GetUsageAsync(UsageQuery filter, CancellationToken cancellationToken = default)
    {
        await using ConversationDbContext db = await this.CreateContextAsync(cancellationToken).ConfigureAwait(false);

        IQueryable<UsageRecordEntity> q = db.UsageRecords.AsNoTracking();

        if (filter.From is { } from)
        {
            q = q.Where(u => u.Timestamp >= from);
        }

        if (filter.To is { } to)
        {
            q = q.Where(u => u.Timestamp <= to);
        }

        if (filter.Provider is { } provider)
        {
            q = q.Where(u => u.Provider == provider);
        }

        if (filter.ModelId is { } modelId)
        {
            q = q.Where(u => u.ModelId == modelId);
        }

        if (filter.Publisher is { } publisher)
        {
            q = q.Where(u => u.Publisher == publisher);
        }

        if (filter.ConversationId is { } conversationId)
        {
            q = q.Where(u => u.ConversationId == conversationId);
        }

        if (filter.TurnId is { } turnId)
        {
            q = q.Where(u => u.TurnId == turnId);
        }

        return await q
            .OrderByDescending(u => u.Timestamp)
            .ThenBy(u => u.Id)
            .Select(u => new UsageRecord
            {
                Id = u.Id,
                ConversationId = u.ConversationId,
                TurnId = u.TurnId,
                MessageId = u.MessageId,
                Provider = u.Provider,
                Publisher = u.Publisher,
                ModelId = u.ModelId,
                ModelName = u.ModelName,
                Timestamp = u.Timestamp,
                InputTokens = u.InputTokens,
                OutputTokens = u.OutputTokens,
                CachedInputTokens = u.CachedInputTokens,
                ReasoningTokens = u.ReasoningTokens
            })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Releases the synchronization resource used for lazy database initialization.
    /// </summary>
    public void Dispose() => this.initLock.Dispose();

    /// <summary>
    /// Eagerly migrates the schema and enables WAL, so the store is ready before first use.
    /// </summary>
    internal Task InitializeAsync(CancellationToken cancellationToken = default)
        => this.EnsureInitializedAsync(cancellationToken);

    /// <summary>Validates folder filters before opening the database, including empty searches.</summary>
    private static void ValidateQuery(ConversationQuery query)
    {
        if (query.Path is { } path)
        {
            ConversationPath.Validate(path);
        }
    }

    /// <summary>
    /// Returns the slash-terminated prefix used to match descendants of a canonical folder path.
    /// </summary>
    private static string DescendantPrefix(string path) => path == ConversationPath.Root ? path : path + "/";

    /// <summary>
    /// Returns the containing folder of a canonical path, using root for a top-level folder.
    /// </summary>
    private static string ParentPath(string path)
    {
        int separator = path.LastIndexOf('/');
        return separator > 0 ? path[..separator] : ConversationPath.Root;
    }

    /// <summary>
    /// Rejects attempts to move or delete the root folder.
    /// </summary>
    private static void RejectRootMutation(string path)
    {
        if (path == ConversationPath.Root)
        {
            throw new ArgumentException("The root folder cannot be moved or deleted.", nameof(path));
        }
    }

    /// <summary>
    /// Verifies that a folder exists, throwing <see cref="KeyNotFoundException"/> when absent.
    /// </summary>
    private static async Task RequireFolderAsync(ConversationDbContext db, string path, CancellationToken cancellationToken)
    {
        if (!await db.Folders.AnyAsync(f => f.Path == path, cancellationToken).ConfigureAwait(false))
        {
            throw new KeyNotFoundException($"Folder '{path}' not found.");
        }
    }

    /// <summary>
    /// Inserts missing folder ancestors in parent-first order within the caller's write transaction.
    /// </summary>
    private static async Task EnsureFoldersAsync(ConversationDbContext db, string path, CancellationToken cancellationToken)
    {
        if (path == ConversationPath.Root)
        {
            return;
        }

        string parent = ConversationPath.Root;
        foreach (string segment in path[1..].Split('/'))
        {
            string current = parent == ConversationPath.Root ? parent + segment : parent + "/" + segment;

            // Each insert runs parent-first under the same write lock and transaction.
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"INSERT INTO Folders (Path, ParentPath) VALUES ({current}, {parent}) ON CONFLICT(Path) DO NOTHING",
                cancellationToken).ConfigureAwait(false);
            parent = current;
        }
    }

    /// <summary>
    /// Deletes the supplied folders in child-first order to satisfy parent foreign-key constraints.
    /// </summary>
    private static async Task DeleteFoldersAsync(ConversationDbContext db, IEnumerable<string> paths, CancellationToken cancellationToken)
    {
        foreach (string path in paths.OrderByDescending(p => p.Length))
        {
            await db.Folders.Where(f => f.Path == path).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Acquires the SQLite write lock before reading mutable state and enlists EF in it.
    /// </summary>
    private static async Task<SqliteTransaction> BeginWriteTransactionAsync(ConversationDbContext db, CancellationToken cancellationToken)
    {
        await db.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        SqliteTransaction transaction = ((SqliteConnection)db.Database.GetDbConnection()).BeginTransaction(deferred: false);
        try
        {
            await db.Database.UseTransactionAsync(transaction, cancellationToken).ConfigureAwait(false);
            return transaction;
        }
        catch
        {
            await transaction.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// Filters conversations to the requested folder and, optionally, its descendants.
    /// </summary>
    private static IQueryable<ConversationEntity> ApplyFolderFilter(IQueryable<ConversationEntity> q, ConversationQuery query)
    {
        if (query.Path is not { } path)
        {
            return q;
        }

        string prefix = DescendantPrefix(path);

        // IndexOf translates to SQLite instr: case-sensitive, literal, and Unicode-safe. Unlike
        // LIKE/GLOB it gives '%'/'_'/'*'/'[' no special meaning and matches only a bounded prefix.
        return query.IncludeDescendants
            ? q.Where(c => c.Path == path || c.Path.IndexOf(prefix) == 0)
            : q.Where(c => c.Path == path);
    }

    /// <summary>
    /// Applies the flag-based <see cref="ConversationFilter"/>.
    /// </summary>
    private static IQueryable<ConversationEntity> ApplyFilter(IQueryable<ConversationEntity> q, ConversationFilter filter)
        => filter switch
        {
            ConversationFilter.Active => q.Where(c => !c.IsArchived),
            ConversationFilter.Favorites => q.Where(c => c.IsFavorite),
            ConversationFilter.Archived => q.Where(c => c.IsArchived),
            _ => q
        };

    /// <summary>
    /// Orders by the requested field/direction with a stable <c>Id</c> tiebreaker.
    /// </summary>
    private static IQueryable<ConversationEntity> ApplySort(
        IQueryable<ConversationEntity> q,
        ConversationSortField sortBy,
        SortDirection direction)
    {
        bool asc = direction == SortDirection.Ascending;
        IOrderedQueryable<ConversationEntity> ordered = sortBy switch
        {
            ConversationSortField.CreatedAt => asc ? q.OrderBy(c => c.CreatedAt) : q.OrderByDescending(c => c.CreatedAt),
            ConversationSortField.Name => asc ? q.OrderBy(c => c.Name) : q.OrderByDescending(c => c.Name),
            _ => asc ? q.OrderBy(c => c.UpdatedAt) : q.OrderByDescending(c => c.UpdatedAt)
        };

        return ordered.ThenBy(c => c.Id);
    }

    /// <summary>
    /// Applies the requested result offset and limit to the conversation query.
    /// </summary>
    private static IQueryable<ConversationEntity> ApplyPaging(IQueryable<ConversationEntity> q, ConversationQuery query)
        => q.Skip(query.Offset).Take(query.Limit);

    /// <summary>
    /// Wraps the input as a single quoted FTS5 phrase so callers cannot inject FTS5 operators.
    /// </summary>
    private static string ToFtsPhrase(string text) => "\"" + text.Replace("\"", "\"\"") + "\"";

    /// <summary>
    /// Disambiguates a zero-row conditional mutation: an existing conversation means the token was stale
    /// (<see cref="ConcurrencyConflictException"/>); otherwise it is gone (<see cref="KeyNotFoundException"/>).
    /// </summary>
    private static async Task ThrowConflictOrNotFoundAsync(ConversationDbContext db, Guid id, CancellationToken cancellationToken)
    {
        bool exists = await db.Conversations.AsNoTracking()
            .AnyAsync(c => c.Id == id, cancellationToken)
            .ConfigureAwait(false);

        if (exists)
        {
            throw new ConcurrencyConflictException(id, "stale concurrency token");
        }

        throw new KeyNotFoundException($"Conversation {id} not found.");
    }

    /// <summary>
    /// Runs a full-text query, intersects the matched conversation ids with the listing
    /// filter/sort/paging, and returns metadata. Malformed raw FTS5 expressions surface as
    /// <see cref="ArgumentException"/>.
    /// </summary>
    private async Task<IReadOnlyList<ConversationMetadata>> SearchCoreAsync(
        string matchExpression,
        ConversationQuery query,
        bool raw,
        CancellationToken cancellationToken)
    {
        await using ConversationDbContext db = await this.CreateContextAsync(cancellationToken).ConfigureAwait(false);

        List<Guid> matchedIds;
        try
        {
            string sql = $"SELECT DISTINCT conversationId AS Value FROM {ConversationDbContext.FtsTableName} " +
                         $"WHERE {ConversationDbContext.FtsTableName} MATCH {{0}}";
            matchedIds = await db.Database
                .SqlQueryRaw<Guid>(sql, matchExpression)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
        }
        catch (SqliteException ex) when (raw)
        {
            throw new ArgumentException("Invalid FTS5 expression.", nameof(matchExpression), ex);
        }

        if (matchedIds.Count == 0)
        {
            return [];
        }

        IQueryable<ConversationEntity> q = ApplyPaging(
            ApplySort(
                ApplyFolderFilter(ApplyFilter(db.Conversations.AsNoTracking().Where(c => matchedIds.Contains(c.Id)), query.Filter), query),
                query.SortBy,
                query.Direction),
            query);

        return await q.Select(ToMetadata).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Computes the next optimistic-concurrency token: strictly greater than <paramref name="current"/>
    /// even when the clock is frozen or low-resolution, so a token is valid for exactly one write.
    /// </summary>
    private DateTimeOffset NextToken(DateTimeOffset current)
    {
        DateTimeOffset now = this.timeProvider.GetUtcNow();
        return now > current ? now : current.AddTicks(1);
    }

    /// <summary>
    /// Creates a context, migrating the schema (and enabling WAL) on first use.
    /// </summary>
    private async Task<ConversationDbContext> CreateContextAsync(CancellationToken cancellationToken)
    {
        await this.EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        return await this.contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Applies migrations and sets WAL journaling once, guarded for concurrent callers.
    /// </summary>
    private async Task EnsureInitializedAsync(CancellationToken cancellationToken)
    {
        if (this.initialized)
        {
            return;
        }

        await this.initLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (this.initialized)
            {
                return;
            }

            await using ConversationDbContext db = await this.contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            await db.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);

            // WAL improves read/write concurrency and persists as a property of the database file.
            await db.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            using (DbCommand command = db.Database.GetDbConnection().CreateCommand())
            {
                command.CommandText = "PRAGMA journal_mode=WAL;";
                await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await db.Database.CloseConnectionAsync().ConfigureAwait(false);
            this.initialized = true;
        }
        finally
        {
            this.initLock.Release();
        }
    }
}
