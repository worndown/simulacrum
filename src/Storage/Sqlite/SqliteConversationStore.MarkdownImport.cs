using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Storage.Sqlite.Entities;

namespace Simulacrum.AI.Storage.Sqlite;

public sealed partial class SqliteConversationStore
{
    private const int ImportBatchSize = 100;

    /// <inheritdoc />
    public async Task ImportStoreAsync(string path, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string root = Path.GetFullPath(path);

        // Enumerating also preserves the standard exception for a missing/inaccessible root.
        string[] entries = Directory.GetFileSystemEntries(root);
        string indexFilename = Path.Combine(root, StoreMarkdownIndex.Filename);
        StringComparer comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        List<ImportedConversation> conversations = [];
        IReadOnlyList<string> folders = [];
        if (entries.Contains(indexFilename, comparer))
        {
            MarkdownImportPaths.RejectLink(indexFilename, File.GetAttributes(indexFilename));
            StoreMarkdownIndex index = StoreMarkdownIndex.Decode(
                await File.ReadAllTextAsync(indexFilename, cancellationToken).ConfigureAwait(false));
            folders = index.Folders;
            HashSet<Guid> ids = [];
            HashSet<string> filenames = new(StringComparer.OrdinalIgnoreCase);
            foreach (StoreMarkdownIndex.ConversationEntry entry in index.Conversations)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!ids.Add(entry.Id))
                {
                    throw new InvalidOperationException($"Duplicate conversation ID {entry.Id} in inventory '{indexFilename}' ({entry.Filename}).");
                }

                if (!filenames.Add(entry.Filename))
                {
                    throw new FormatException($"Duplicate inventory filename '{entry.Filename}' in '{indexFilename}'.");
                }

                string filename = MarkdownImportPaths.ResolveFile(root, entry.Filename);
                byte[] bytes = await File.ReadAllBytesAsync(filename, cancellationToken).ConfigureAwait(false);
                if (!Checksum(bytes).Equals(entry.Checksum, StringComparison.OrdinalIgnoreCase))
                {
                    throw new FormatException($"Checksum mismatch for conversation {entry.Id} in '{entry.Filename}'.");
                }

                ConversationData data = ConversationMarkdownCodec.Decode(Encoding.UTF8.GetString(bytes));
                if (data.Id != entry.Id)
                {
                    throw new FormatException($"Inventory conversation ID {entry.Id} does not match payload ID {data.Id} in '{entry.Filename}'.");
                }

                conversations.Add(new ImportedConversation(filename, data));
            }
        }
        else
        {
            foreach (string relativeFilename in MarkdownImportPaths.EnumerateConversations(root, cancellationToken))
            {
                string filename = MarkdownImportPaths.ResolveEnumeratedFile(root, relativeFilename);
                conversations.Add(await ReadImportedConversationAsync(filename, cancellationToken).ConfigureAwait(false));
            }
        }

        await this.ImportValidatedAsync(conversations, folders, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<Guid> ImportConversationAsync(string filename, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(filename);
        ImportedConversation conversation = await ReadImportedConversationAsync(Path.GetFullPath(filename), cancellationToken).ConfigureAwait(false);
        await this.ImportValidatedAsync([conversation], [], cancellationToken).ConfigureAwait(false);
        return conversation.Data.Id;
    }

    private static async Task<ImportedConversation> ReadImportedConversationAsync(string filename, CancellationToken cancellationToken)
        => new(filename, ConversationMarkdownCodec.Decode(await File.ReadAllTextAsync(filename, cancellationToken).ConfigureAwait(false)));

    private static void ValidateImportedPath(string path, string source)
    {
        try
        {
            ConversationPath.Validate(path);
        }
        catch (ArgumentException exception)
        {
            throw new FormatException($"Invalid canonical store path '{path}' in '{source}'.", exception);
        }
    }

    private async Task ImportValidatedAsync(IReadOnlyList<ImportedConversation> conversations, IReadOnlyList<string> folders, CancellationToken cancellationToken)
    {
        Dictionary<Guid, ImportedConversation> conversationIds = [];
        Dictionary<Guid, ImportedConversation> messageIds = [];
        foreach (string folder in folders)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ValidateImportedPath(folder, "store inventory");
        }

        foreach (ImportedConversation conversation in conversations)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ValidateImportedPath(conversation.Data.Path, conversation.Filename);
            if (!conversationIds.TryAdd(conversation.Data.Id, conversation))
            {
                throw new InvalidOperationException($"Duplicate conversation ID {conversation.Data.Id} in '{conversation.Filename}' and '{conversationIds[conversation.Data.Id].Filename}'.");
            }

            foreach (ChatMessage message in conversation.Data.Messages)
            {
                if (!Guid.TryParse(message.MessageId, out Guid id))
                {
                    throw new FormatException($"Message ID '{message.MessageId}' in conversation {conversation.Data.Id} ('{conversation.Filename}') is not a GUID.");
                }

                if (!messageIds.TryAdd(id, conversation))
                {
                    throw new InvalidOperationException($"Duplicate message ID {id} in conversation {conversation.Data.Id} ('{conversation.Filename}') and conversation {messageIds[id].Data.Id} ('{messageIds[id].Filename}').");
                }
            }
        }

        // Serialize every content part before any writes. Import never generates replacement
        // message identities and uses the same durable mapping as normal conversation creation.
        List<ConversationEntity> entities = [];
        foreach (ImportedConversation conversation in conversations)
        {
            cancellationToken.ThrowIfCancellationRequested();
            entities.Add(CreateConversationEntity(conversation.Data, this.timeProvider.GetUtcNow()));
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (entities.Count == 0 && folders.Count == 0)
        {
            return;
        }

        await using ConversationDbContext db = await this.CreateContextAsync(cancellationToken).ConfigureAwait(false);
        await using SqliteTransaction transaction = await BeginWriteTransactionAsync(db, cancellationToken).ConfigureAwait(false);

        // Check destination identities under the write lock, before even creating folders.
        foreach (Guid[] batch in conversationIds.Keys.Chunk(ImportBatchSize))
        {
            Guid? existing = await db.Conversations.Where(c => batch.Contains(c.Id)).OrderBy(c => c.Id)
                .Select(c => (Guid?)c.Id).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            if (existing is { } id)
            {
                throw new InvalidOperationException($"Conversation ID {id} from '{conversationIds[id].Filename}' already exists in the destination store.");
            }
        }

        foreach (Guid[] batch in messageIds.Keys.Chunk(ImportBatchSize))
        {
            MessageEntity? existing = await db.Messages.AsNoTracking().Where(m => batch.Contains(m.Id)).OrderBy(m => m.Id)
                .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            if (existing is not null)
            {
                ImportedConversation source = messageIds[existing.Id];
                throw new InvalidOperationException($"Message ID {existing.Id} from conversation {source.Data.Id} ('{source.Filename}') already exists in destination conversation {existing.ConversationId}.");
            }
        }

        foreach (string folder in folders.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            await EnsureFoldersAsync(db, folder, cancellationToken).ConfigureAwait(false);
        }

        foreach (ConversationEntity entity in entities)
        {
            await InsertConversationAsync(db, entity, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            db.ChangeTracker.Clear();
        }

        cancellationToken.ThrowIfCancellationRequested();
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    private sealed record ImportedConversation(string Filename, ConversationData Data);
}