using Microsoft.Extensions.AI;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Chat.Querying;

namespace Simulacrum.AI.Tests.Chat;

/// <summary>
/// Minimal in-memory <see cref="IConversationStore"/> exercising only the members the convenience
/// helpers touch; everything else throws so an accidental dependency would surface loudly.
/// </summary>
internal sealed class FakeStore : IConversationStore
{
    private ConversationMetadata? metadata;

    public FakeStore(ConversationMetadata? metadata) => this.metadata = metadata;

    public int ConflictsBeforeSuccess { get; init; }

    public ConversationMetadata? MetadataAfterConflict { get; init; }

    public List<Guid> MetadataIds { get; } = [];

    public List<(string Operation, Guid Id, DateTimeOffset Token)> Mutations { get; } = [];

    public List<CancellationToken> MetadataCancellationTokens { get; } = [];

    public List<CancellationToken> MutationCancellationTokens { get; } = [];

    public List<string> MovePaths { get; } = [];

    public bool ThrowKeyNotFound { get; init; }

    public bool DisappearAfterConflict { get; init; }

    public Exception? MutationException { get; init; }

    public int MetadataReads { get; private set; }

    public int MutateCalls { get; private set; }

    public string? LastName { get; private set; }

    public bool? LastIsFavorite { get; private set; }

    public bool? LastIsArchived { get; private set; }

    public Task<ConversationMetadata?> GetConversationMetadataAsync(Guid id, CancellationToken cancellationToken = default)
    {
        this.MetadataReads++;
        this.MetadataIds.Add(id);
        this.MetadataCancellationTokens.Add(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(this.metadata);
    }

    public Task UpdateNameAsync(Guid id, string name, DateTimeOffset expectedUpdatedAt, CancellationToken cancellationToken = default)
    {
        this.Mutations.Add(("rename", id, expectedUpdatedAt));
        this.LastName = name;
        return this.Mutate();
    }

    public Task UpdateFlagsAsync(Guid id, bool? isFavorite, bool? isArchived, DateTimeOffset expectedUpdatedAt, CancellationToken cancellationToken = default)
    {
        this.Mutations.Add(("flags", id, expectedUpdatedAt));
        this.LastIsFavorite = isFavorite;
        this.LastIsArchived = isArchived;
        return this.Mutate();
    }

    public Task DeleteAsync(Guid id, DateTimeOffset expectedUpdatedAt, CancellationToken cancellationToken = default)
    {
        this.Mutations.Add(("delete", id, expectedUpdatedAt));
        return this.Mutate();
    }

    public Task UpdatePathAsync(Guid id, string path, DateTimeOffset expectedUpdatedAt, CancellationToken cancellationToken = default)
    {
        this.Mutations.Add(("move", id, expectedUpdatedAt));
        this.MutationCancellationTokens.Add(cancellationToken);
        this.MovePaths.Add(path);
        cancellationToken.ThrowIfCancellationRequested();
        return this.Mutate();
    }

    // Members the convenience helpers never touch.
    public Task ExportStoreAsync(string destinationPath, bool includeArchived, bool overwrite, CancellationToken cancellationToken = default)
        => throw new NotImplementedException();

    public Task ImportStoreAsync(string path, CancellationToken cancellationToken = default)
        => throw new NotImplementedException();

    public Task ExportConversationAsync(Guid id, string filename, bool overwrite = false, CancellationToken cancellationToken = default)
        => throw new NotImplementedException();

    public Task<Guid> ImportConversationAsync(string filename, CancellationToken cancellationToken = default)
        => throw new NotImplementedException();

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

    public Task<ConversationData?> GetConversationAsync(Guid id, CancellationToken cancellationToken = default)
        => throw new NotImplementedException();

    public Task<IReadOnlyList<ConversationMetadata>> SearchAsync(string searchText, ConversationQuery query, CancellationToken cancellationToken = default)
        => throw new NotImplementedException();

    public Task<IReadOnlyList<ConversationMetadata>> SearchRawAsync(string ftsExpression, ConversationQuery query, CancellationToken cancellationToken = default)
        => throw new NotImplementedException();

    public Task CreateAsync(Conversation conversation, CancellationToken cancellationToken = default)
        => throw new NotImplementedException();

    public Task AppendMessagesAsync(Guid id, IReadOnlyList<ChatMessage> newMessages, int expectedNextOrderIndex, CancellationToken cancellationToken = default)
        => throw new NotImplementedException();

    public Task DeleteMultipleAsync(IReadOnlyList<Guid> ids, CancellationToken cancellationToken = default)
        => throw new NotImplementedException();

    public Task CompactAsync(CancellationToken cancellationToken = default)
        => throw new NotImplementedException();

    public Task RecordUsageAsync(UsageRecord usage, CancellationToken cancellationToken = default)
        => throw new NotImplementedException();

    public Task<IReadOnlyList<UsageRecord>> GetUsageAsync(UsageQuery filter, CancellationToken cancellationToken = default)
        => throw new NotImplementedException();

    private Task Mutate()
    {
        int call = ++this.MutateCalls;
        if (this.MutationException is { } exception)
        {
            throw exception;
        }

        if (this.ThrowKeyNotFound)
        {
            throw new KeyNotFoundException();
        }

        if (call <= this.ConflictsBeforeSuccess)
        {
            this.metadata = this.DisappearAfterConflict ? null : this.MetadataAfterConflict ?? this.metadata;
            throw new ConcurrencyConflictException(Guid.Empty, "conflict");
        }

        return Task.CompletedTask;
    }
}
