using Microsoft.Extensions.AI;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Chat.Querying;

namespace AI.Tests.Chat
{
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

        public bool ThrowKeyNotFound { get; init; }

        public int MetadataReads { get; private set; }

        public int MutateCalls { get; private set; }

        public string? LastName { get; private set; }

        public bool? LastIsFavorite { get; private set; }

        public bool? LastIsArchived { get; private set; }

        public Task<ConversationMetadata?> GetConversationMetadataAsync(Guid id, CancellationToken cancellationToken = default)
        {
            this.MetadataReads++;
            this.MetadataIds.Add(id);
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

        private Task Mutate()
        {
            var call = ++this.MutateCalls;
            if (this.ThrowKeyNotFound)
            {
                throw new KeyNotFoundException();
            }

            if (call <= this.ConflictsBeforeSuccess)
            {
                this.metadata = this.MetadataAfterConflict ?? this.metadata;
                throw new ConcurrencyConflictException(Guid.Empty, "conflict");
            }

            return Task.CompletedTask;
        }

        // Members the convenience helpers never touch.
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

        public Task RecordUsageAsync(UsageRecord usage, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<IReadOnlyList<UsageRecord>> GetUsageAsync(UsageQuery filter, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();
    }
}