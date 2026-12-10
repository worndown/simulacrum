using Microsoft.Extensions.AI;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Chat.Querying;

namespace Simulacrum.AI.Tests.Chat;

/// <summary>
/// Thread-safe in-memory <see cref="IConversationStore"/> for <see cref="ConversationService"/>
/// tests. Implements read / append / rename / move / usage — including
/// the optimistic-concurrency token contract — and throws on everything else so an accidental
/// dependency surfaces loudly. Background auto-naming and the calling test share one instance, so a
/// name written off-thread is observable through <see cref="GetConversationMetadataAsync"/>.
/// </summary>
internal sealed class InMemoryConversationStore : IConversationStore
{
    private readonly Dictionary<Guid, Entry> conversations = new();
    private readonly object gate = new();
    private readonly TimeProvider time;
    private readonly List<UsageRecord> usageLog = new();

    public InMemoryConversationStore(TimeProvider time) => this.time = time;

    public Task ExportStoreAsync(string destinationPath, bool includeArchived, bool overwrite, CancellationToken cancellationToken = default)
        => throw new NotImplementedException();

    public Task ImportStoreAsync(string path, CancellationToken cancellationToken = default)
        => throw new NotImplementedException();

    public Task ExportConversationAsync(Guid id, string filename, bool overwrite = false, CancellationToken cancellationToken = default)
        => throw new NotImplementedException();

    public Task<Guid> ImportConversationAsync(string filename, CancellationToken cancellationToken = default)
        => throw new NotImplementedException();

    public int CreateCalls { get; private set; }
    public Action<UsageRecord>? BeforeRecordUsage { get; set; }

    /// <summary>
    /// All usage rows recorded so far (turn usage and auto-naming usage), in write order.
    /// </summary>
    public IReadOnlyList<UsageRecord> UsageRecords
    {
        get
        {
            lock (this.gate)
            {
                return this.usageLog.ToArray();
            }
        }
    }

    public Task<ConversationData?> GetConversationAsync(Guid id, CancellationToken cancellationToken = default)
    {
        lock (this.gate)
        {
            if (!this.conversations.TryGetValue(id, out Entry? e))
            {
                return Task.FromResult<ConversationData?>(null);
            }

            // Snapshot the messages so the caller's later Skip()/append math sees a stable list.
            ConversationData data = new(
                e.Id, e.Name, e.Path, e.CreatedAt, e.UpdatedAt, e.IsFavorite, e.IsArchived, e.Messages.ToArray());
            return Task.FromResult<ConversationData?>(data);
        }
    }

    public Task<ConversationMetadata?> GetConversationMetadataAsync(Guid id, CancellationToken cancellationToken = default)
    {
        lock (this.gate)
        {
            if (!this.conversations.TryGetValue(id, out Entry? e))
            {
                return Task.FromResult<ConversationMetadata?>(null);
            }

            ConversationMetadata meta = new(e.Id, e.Name, e.Path, e.CreatedAt, e.UpdatedAt, e.IsFavorite, e.IsArchived);
            return Task.FromResult<ConversationMetadata?>(meta);
        }
    }

    public Task CreateAsync(Conversation conversation, CancellationToken cancellationToken = default)
    {
        Entry entry = new()
        {
            Id = conversation.Id,
            Name = conversation.Name,
            Path = conversation.Path,
            CreatedAt = conversation.CreatedAt,
            UpdatedAt = conversation.UpdatedAt,
            IsFavorite = conversation.IsFavorite,
            IsArchived = conversation.IsArchived
        };
        entry.Messages.AddRange(conversation.Messages);

        lock (this.gate)
        {
            this.conversations[conversation.Id] = entry;
            this.CreateCalls++;
        }

        return Task.CompletedTask;
    }

    public Task AppendMessagesAsync(Guid id, IReadOnlyList<ChatMessage> newMessages, int expectedNextOrderIndex, CancellationToken cancellationToken = default)
    {
        lock (this.gate)
        {
            Entry e = this.Require(id);
            if (e.Messages.Count != expectedNextOrderIndex)
            {
                throw new ConcurrencyConflictException(id, "append order index mismatch");
            }

            e.Messages.AddRange(newMessages);
            Touch(e);
        }

        return Task.CompletedTask;
    }

    public Task UpdateNameAsync(Guid id, string name, DateTimeOffset expectedUpdatedAt, CancellationToken cancellationToken = default)
    {
        lock (this.gate)
        {
            Entry e = this.Require(id);
            if (e.UpdatedAt != expectedUpdatedAt)
            {
                throw new ConcurrencyConflictException(id, "stale rename token");
            }

            e.Name = name;
            Touch(e);
        }

        return Task.CompletedTask;
    }

    public Task RecordUsageAsync(UsageRecord usage, CancellationToken cancellationToken = default)
    {
        this.BeforeRecordUsage?.Invoke(usage);
        lock (this.gate)
        {
            this.usageLog.Add(usage);
        }

        return Task.CompletedTask;
    }

    public Task UpdatePathAsync(Guid id, string path, DateTimeOffset expectedUpdatedAt, CancellationToken cancellationToken = default)
    {
        ConversationPath.Validate(path);
        cancellationToken.ThrowIfCancellationRequested();
        lock (this.gate)
        {
            Entry e = this.Require(id);
            if (e.UpdatedAt != expectedUpdatedAt)
            {
                throw new ConcurrencyConflictException(id, "stale move token");
            }

            e.Path = path;
            Touch(e);
        }

        return Task.CompletedTask;
    }

    // Members ConversationService never touches in these tests.
    public Task<IReadOnlyList<string>> GetFoldersAsync(string path = ConversationPath.Root, bool recursive = false, CancellationToken cancellationToken = default)
        => throw new NotImplementedException();

    public Task CreateFolderAsync(string path, CancellationToken cancellationToken = default)
        => throw new NotImplementedException();

    public Task MoveFolderAsync(string sourcePath, string destinationPath, CancellationToken cancellationToken = default)
        => throw new NotImplementedException();

    public Task DeleteFolderAsync(string path, bool recursive = false, CancellationToken cancellationToken = default)
        => throw new NotImplementedException();

    public Task<IReadOnlyList<ConversationMetadata>> GetConversationsAsync(ConversationQuery query, CancellationToken cancellationToken = default)
        => throw new NotImplementedException();

    public Task<IReadOnlyList<ConversationMetadata>> SearchAsync(string searchText, ConversationQuery query, CancellationToken cancellationToken = default)
        => throw new NotImplementedException();

    public Task<IReadOnlyList<ConversationMetadata>> SearchRawAsync(string ftsExpression, ConversationQuery query, CancellationToken cancellationToken = default)
        => throw new NotImplementedException();

    public Task UpdateFlagsAsync(Guid id, bool? isFavorite, bool? isArchived, DateTimeOffset expectedUpdatedAt, CancellationToken cancellationToken = default)
        => throw new NotImplementedException();

    public Task DeleteAsync(Guid id, DateTimeOffset expectedUpdatedAt, CancellationToken cancellationToken = default)
        => throw new NotImplementedException();

    public Task DeleteMultipleAsync(IReadOnlyList<Guid> ids, CancellationToken cancellationToken = default)
        => throw new NotImplementedException();

    public Task CompactAsync(CancellationToken cancellationToken = default)
        => throw new NotImplementedException();

    public Task<IReadOnlyList<UsageRecord>> GetUsageAsync(UsageQuery filter, CancellationToken cancellationToken = default)
        => throw new NotImplementedException();

    /// <summary>
    /// Inserts a conversation directly and returns its id, bypassing the completion flow — the
    /// starting point for "given an existing conversation…" tests.
    /// </summary>
    public Guid Seed(string? name = null, IEnumerable<ChatMessage>? messages = null, string path = ConversationPath.Root)
    {
        ConversationPath.Validate(path);
        Guid id = Guid.NewGuid();
        DateTimeOffset now = this.time.GetUtcNow();
        Entry entry = new() { Id = id, Name = name, Path = path, CreatedAt = now, UpdatedAt = now };
        if (messages is not null)
        {
            entry.Messages.AddRange(messages);
        }

        lock (this.gate)
        {
            this.conversations[id] = entry;
        }

        return id;
    }

    // Strictly advances the optimistic-concurrency token, matching the store contract, without
    // depending on the (test-frozen) clock.
    private static void Touch(Entry e) => e.UpdatedAt = e.UpdatedAt.AddTicks(1);

    private Entry Require(Guid id)
        => this.conversations.TryGetValue(id, out Entry? e)
            ? e
            : throw new KeyNotFoundException($"Conversation {id} not found.");

    private sealed class Entry
    {
        public required Guid Id { get; init; }

        public string? Name { get; set; }

        public required string Path { get; set; }

        public required DateTimeOffset CreatedAt { get; init; }

        public required DateTimeOffset UpdatedAt { get; set; }

        public bool IsFavorite { get; init; }

        public bool IsArchived { get; init; }

        public List<ChatMessage> Messages { get; } = [];
    }
}
