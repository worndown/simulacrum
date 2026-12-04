using Microsoft.Extensions.AI;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Chat.Querying;

namespace Simulacrum.AI.Storage.Sqlite.Tests;

// A consumer implementing only the public port, without bundled internal capabilities.
internal sealed class PublicHistoryStore(IConversationStore inner) : IConversationStore
{
    public Task ExportStoreAsync(string destinationPath, bool includeArchived, bool overwrite, CancellationToken cancellationToken = default) => inner.ExportStoreAsync(destinationPath, includeArchived, overwrite, cancellationToken);
    public Task ImportStoreAsync(string path, CancellationToken cancellationToken = default) => inner.ImportStoreAsync(path, cancellationToken);
    public Task ExportConversationAsync(Guid id, string filename, bool overwrite = false, CancellationToken cancellationToken = default) => inner.ExportConversationAsync(id, filename, overwrite, cancellationToken);
    public Task<Guid> ImportConversationAsync(string filename, CancellationToken cancellationToken = default) => inner.ImportConversationAsync(filename, cancellationToken);
    public Task RecordUsageAsync(UsageRecord usage, CancellationToken cancellationToken = default) => inner.RecordUsageAsync(usage, cancellationToken);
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
}
