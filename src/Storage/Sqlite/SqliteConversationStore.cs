using System.Data.Common;
using System.Linq.Expressions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Chat.Querying;
using Simulacrum.AI.Storage.Sqlite.Entities;
using Simulacrum.AI.Storage.Sqlite.Mapping;

namespace Simulacrum.AI.Storage.Sqlite;

/// <summary>
/// SQLite + EF Core implementation of <see cref="IConversationStore"/>. A fresh, short-lived
/// <see cref="ConversationDbContext"/> is created per operation from the injected pooled factory, so the
/// store is safe to use both per-request and from background scopes (e.g. auto-naming). The schema is
/// migrated lazily on first use.
/// </summary>
/// <remarks>
/// Folder persistence is not yet implemented. Existing conversations are exposed at root, and
/// non-root creation, folder filters, and folder operations throw <see cref="NotSupportedException"/>.
/// </remarks>
public sealed class SqliteConversationStore : IConversationStore, IDisposable
{
    private const string FolderStorageNotSupported = "SQLite folder persistence is not implemented yet.";

    private static readonly Expression<Func<ConversationEntity, ConversationMetadata>> ToMetadata =
        c => new ConversationMetadata(c.Id, c.Name, ConversationPath.Root, c.CreatedAt, c.UpdatedAt, c.IsFavorite, c.IsArchived);

    private readonly IDbContextFactory<ConversationDbContext> contextFactory;
    private readonly TimeProvider timeProvider;
    private readonly SemaphoreSlim initLock = new(1, 1);
    private volatile bool initialized;

    /// <summary>
    /// Creates the store over a pooled context factory and a time source. Internal: construct the store
    /// through <c>AddSqliteConversations</c> or <see cref="SqliteConversationStoreFactory"/>.
    /// </summary>
    internal SqliteConversationStore(IDbContextFactory<ConversationDbContext> contextFactory, TimeProvider timeProvider)
    {
        this.contextFactory = contextFactory;
        this.timeProvider = timeProvider;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ConversationMetadata>> GetConversationsAsync(
        ConversationQuery query,
        CancellationToken cancellationToken = default)
    {
        ValidateSupportedQuery(query);
        await using ConversationDbContext db = await this.CreateContextAsync(cancellationToken).ConfigureAwait(false);

        IQueryable<ConversationEntity> q = ApplyPaging(
            ApplySort(ApplyFilter(db.Conversations.AsNoTracking(), query.Filter), query.SortBy, query.Direction),
            query);

        return await q.Select(ToMetadata).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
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
            entity.Id, entity.Name, ConversationPath.Root, entity.CreatedAt, entity.UpdatedAt, entity.IsFavorite, entity.IsArchived, messages);
    }

    /// <inheritdoc />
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

    /// <inheritdoc />
    public Task<IReadOnlyList<ConversationMetadata>> SearchAsync(
        string searchText,
        ConversationQuery query,
        CancellationToken cancellationToken = default)
    {
        ValidateSupportedQuery(query);
        if (string.IsNullOrWhiteSpace(searchText))
        {
            return Task.FromResult<IReadOnlyList<ConversationMetadata>>([]);
        }

        return this.SearchCoreAsync(ToFtsPhrase(searchText), query, raw: false, cancellationToken);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<ConversationMetadata>> SearchRawAsync(
        string ftsExpression,
        ConversationQuery query,
        CancellationToken cancellationToken = default)
    {
        ValidateSupportedQuery(query);
        ArgumentNullException.ThrowIfNull(ftsExpression);
        return this.SearchCoreAsync(ftsExpression, query, raw: true, cancellationToken);
    }

    /// <inheritdoc />
    public async Task CreateAsync(Conversation conversation, CancellationToken cancellationToken = default)
    {
        if (conversation.Path != ConversationPath.Root)
        {
            throw new NotSupportedException(FolderStorageNotSupported);
        }

        await using ConversationDbContext db = await this.CreateContextAsync(cancellationToken).ConfigureAwait(false);

        ConversationEntity entity = new()
        {
            Id = conversation.Id,
            Name = conversation.Name,
            CreatedAt = conversation.CreatedAt,
            UpdatedAt = conversation.UpdatedAt,
            IsFavorite = conversation.IsFavorite,
            IsArchived = conversation.IsArchived,
        };

        int index = 0;
        foreach (ChatMessage message in conversation.Messages)
        {
            entity.Messages.Add(MessageMapper.ToEntity(message, conversation.Id, index++, this.timeProvider.GetUtcNow()));
        }

        db.Conversations.Add(entity);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task UpdatePathAsync(Guid id, string path, DateTimeOffset expectedUpdatedAt, CancellationToken cancellationToken = default)
    {
        ConversationPath.Validate(path);
        throw new NotSupportedException(FolderStorageNotSupported);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<string>> GetFoldersAsync(string path = ConversationPath.Root, bool recursive = false, CancellationToken cancellationToken = default)
    {
        ConversationPath.Validate(path);
        throw new NotSupportedException(FolderStorageNotSupported);
    }

    /// <inheritdoc />
    public Task CreateFolderAsync(string path, CancellationToken cancellationToken = default)
    {
        ConversationPath.Validate(path);
        throw new NotSupportedException(FolderStorageNotSupported);
    }

    /// <inheritdoc />
    public Task MoveFolderAsync(string sourcePath, string destinationPath, CancellationToken cancellationToken = default)
    {
        ConversationPath.Validate(sourcePath);
        ConversationPath.Validate(destinationPath);
        throw new NotSupportedException(FolderStorageNotSupported);
    }

    /// <inheritdoc />
    public Task DeleteFolderAsync(string path, bool recursive = false, CancellationToken cancellationToken = default)
    {
        ConversationPath.Validate(path);
        throw new NotSupportedException(FolderStorageNotSupported);
    }

    /// <inheritdoc />
    public async Task AppendMessagesAsync(
        Guid id,
        IReadOnlyList<ChatMessage> newMessages,
        int expectedNextOrderIndex,
        CancellationToken cancellationToken = default)
    {
        await using ConversationDbContext db = await this.CreateContextAsync(cancellationToken).ConfigureAwait(false);
        await using IDbContextTransaction tx = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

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

    /// <inheritdoc />
    public async Task UpdateNameAsync(
        Guid id,
        string name,
        DateTimeOffset expectedUpdatedAt,
        CancellationToken cancellationToken = default)
    {
        await using ConversationDbContext db = await this.CreateContextAsync(cancellationToken).ConfigureAwait(false);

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
    }

    /// <inheritdoc />
    public async Task UpdateFlagsAsync(
        Guid id,
        bool? isFavorite,
        bool? isArchived,
        DateTimeOffset expectedUpdatedAt,
        CancellationToken cancellationToken = default)
    {
        await using ConversationDbContext db = await this.CreateContextAsync(cancellationToken).ConfigureAwait(false);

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
    }

    /// <inheritdoc />
    public async Task DeleteAsync(Guid id, DateTimeOffset expectedUpdatedAt, CancellationToken cancellationToken = default)
    {
        await using ConversationDbContext db = await this.CreateContextAsync(cancellationToken).ConfigureAwait(false);

        int affected = await db.Conversations
            .Where(c => c.Id == id && c.UpdatedAt == expectedUpdatedAt)
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);

        if (affected == 0)
        {
            await ThrowConflictOrNotFoundAsync(db, id, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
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

    /// <inheritdoc />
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
            ReasoningTokens = usage.ReasoningTokens,
        });

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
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
                ReasoningTokens = u.ReasoningTokens,
            })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    /// <inheritdoc />
    public void Dispose() => this.initLock.Dispose();

    /// <summary>Eagerly migrates the schema and enables WAL, so the store is ready before first use.</summary>
    internal Task InitializeAsync(CancellationToken cancellationToken = default)
        => this.EnsureInitializedAsync(cancellationToken);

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
                ApplyFilter(db.Conversations.AsNoTracking().Where(c => matchedIds.Contains(c.Id)), query.Filter),
                query.SortBy,
                query.Direction),
            query);

        return await q.Select(ToMetadata).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Rejects folder filters that require the future folder schema.</summary>
    private static void ValidateSupportedQuery(ConversationQuery query)
    {
        if (query.Path is { } path)
        {
            ConversationPath.Validate(path);
            if (path != ConversationPath.Root)
            {
                throw new NotSupportedException(FolderStorageNotSupported);
            }
        }
    }

    /// <summary>Applies the flag-based <see cref="ConversationFilter"/>.</summary>
    private static IQueryable<ConversationEntity> ApplyFilter(IQueryable<ConversationEntity> q, ConversationFilter filter)
        => filter switch
        {
            ConversationFilter.Active => q.Where(c => !c.IsArchived),
            ConversationFilter.Favorites => q.Where(c => c.IsFavorite),
            ConversationFilter.Archived => q.Where(c => c.IsArchived),
            _ => q,
        };

    /// <summary>Orders by the requested field/direction with a stable <c>Id</c> tiebreaker.</summary>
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
            _ => asc ? q.OrderBy(c => c.UpdatedAt) : q.OrderByDescending(c => c.UpdatedAt),
        };

        return ordered.ThenBy(c => c.Id);
    }

    private static IQueryable<ConversationEntity> ApplyPaging(IQueryable<ConversationEntity> q, ConversationQuery query)
        => q.Skip(query.Offset).Take(query.Limit);

    /// <summary>Wraps the input as a single quoted FTS5 phrase so callers cannot inject FTS5 operators.</summary>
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
    /// Computes the next optimistic-concurrency token: strictly greater than <paramref name="current"/>
    /// even when the clock is frozen or low-resolution, so a token is valid for exactly one write.
    /// </summary>
    private DateTimeOffset NextToken(DateTimeOffset current)
    {
        DateTimeOffset now = this.timeProvider.GetUtcNow();
        return now > current ? now : current.AddTicks(1);
    }

    /// <summary>Creates a context, migrating the schema (and enabling WAL) on first use.</summary>
    private async Task<ConversationDbContext> CreateContextAsync(CancellationToken cancellationToken)
    {
        await this.EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        return await this.contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Applies migrations and sets WAL journaling once, guarded for concurrent callers.</summary>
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
