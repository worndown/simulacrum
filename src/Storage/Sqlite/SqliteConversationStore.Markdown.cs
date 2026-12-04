using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Storage.Sqlite.Entities;
using Simulacrum.AI.Storage.Sqlite.Mapping;

namespace Simulacrum.AI.Storage.Sqlite;

public sealed partial class SqliteConversationStore
{
    private const int ExportBatchSize = 100;

    /// <inheritdoc />
    public async Task ExportStoreAsync(
        string destinationPath,
        bool includeArchived,
        bool overwrite,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        string destination = Path.GetFullPath(destinationPath);
        string staging = Path.Combine(destination, $".simulacrum-export-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(staging);
            List<StagedExport> files = [];
            List<string> folders = [];
            Dictionary<string, string> directories;

            await using (ConversationDbContext db = await this.CreateContextAsync(cancellationToken).ConfigureAwait(false))
            await using (SqliteTransaction transaction = await BeginExportReadTransactionAsync(db, cancellationToken).ConfigureAwait(false))
            {
                // The first folder read establishes the WAL snapshot. Every subsequent page and
                // split message/content query stays in this transaction, including empty folders.
                for (int offset = 0; ; offset += ExportBatchSize)
                {
                    List<string> batch = await db.Folders.AsNoTracking().OrderBy(f => f.Path)
                        .Skip(offset).Take(ExportBatchSize).Select(f => f.Path)
                        .ToListAsync(cancellationToken).ConfigureAwait(false);
                    folders.AddRange(batch);
                    if (batch.Count < ExportBatchSize)
                    {
                        break;
                    }
                }
                folders.Sort(StringComparer.Ordinal);
                directories = MarkdownExportPaths.MapFolders(folders);

                IQueryable<ConversationEntity> conversations = db.Conversations.AsNoTracking()
                    .Where(c => includeArchived || !c.IsArchived);
                for (int offset = 0; ; offset += ExportBatchSize)
                {
                    List<ConversationEntity> batch = await conversations.OrderBy(c => c.Path).ThenBy(c => c.Id)
                        .Skip(offset).Take(ExportBatchSize)
                        .Include(c => c.Messages).ThenInclude(m => m.Contents).AsSplitQuery()
                        .ToListAsync(cancellationToken).ConfigureAwait(false);
                    foreach (ConversationEntity entity in batch)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        string name = MarkdownExportPaths.ConversationFilename(entity.Name, entity.Id);
                        string directory = directories[entity.Path];
                        string relativeFilename = directory.Length == 0 ? name : directory + "/" + name;
                        string stagedFilename = Path.Combine(staging, $"{entity.Id:N}.tmp");
                        byte[] bytes = Encoding.UTF8.GetBytes(ConversationMarkdownCodec.Encode(ToExportData(entity)));
                        await File.WriteAllBytesAsync(stagedFilename, bytes, cancellationToken).ConfigureAwait(false);
                        files.Add(new StagedExport(stagedFilename, relativeFilename,
                            new StoreMarkdownIndex.ConversationEntry(entity.Id, relativeFilename, Checksum(bytes))));
                    }
                    if (batch.Count < ExportBatchSize)
                    {
                        break;
                    }
                }
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            }

            // Detect all generated file/directory conflicts and existing targets before publishing
            // anything. File.Move still enforces no-overwrite atomically if a target races preflight.
            MarkdownExportPaths.ValidateTargets(directories.Values, files.Select(f => f.RelativeFilename));
            foreach (string directory in directories.Values)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (File.Exists(Path.Combine(destination, directory)))
                {
                    throw new IOException($"Export directory '{directory}' conflicts with an existing file.");
                }
            }
            PreflightExportFile(Path.Combine(destination, StoreMarkdownIndex.Filename), overwrite);
            foreach (StagedExport file in files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                PreflightExportFile(Path.Combine(destination, file.RelativeFilename), overwrite);
            }

            string stagedIndex = Path.Combine(staging, "index.tmp");
            StoreMarkdownIndex index = new(StoreMarkdownIndex.SchemaVersion, folders, files.Select(f => f.Entry).ToList());
            await File.WriteAllTextAsync(stagedIndex, index.Encode(), new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
            foreach (string directory in directories.Values.Order(StringComparer.Ordinal))
            {
                cancellationToken.ThrowIfCancellationRequested();
                Directory.CreateDirectory(Path.Combine(destination, directory));
            }
            foreach (StagedExport file in files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                File.Move(file.StagedFilename, Path.Combine(destination, file.RelativeFilename), overwrite);
            }
            cancellationToken.ThrowIfCancellationRequested();
            // A published index only references complete files; checksums detect interrupted
            // replacement of an earlier backup. Unlisted stale files are deliberately retained.
            File.Move(stagedIndex, Path.Combine(destination, StoreMarkdownIndex.Filename), overwrite);
        }
        finally
        {
            if (Directory.Exists(staging))
            {
                Directory.Delete(staging, recursive: true);
            }
        }
    }

    /// <inheritdoc />
    /// <remarks>Not yet available; atomic import is planned for phase 3.</remarks>
    public Task ImportStoreAsync(string path, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        throw new NotSupportedException("Markdown store import is not yet implemented (phase 3).");
    }

    /// <inheritdoc />
    public async Task ExportConversationAsync(
        Guid id,
        string filename,
        bool overwrite = false,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(filename);
        string destination = Path.GetFullPath(filename);
        ConversationData data;
        await using (ConversationDbContext db = await this.CreateContextAsync(cancellationToken).ConfigureAwait(false))
        await using (SqliteTransaction transaction = await BeginExportReadTransactionAsync(db, cancellationToken).ConfigureAwait(false))
        {
            ConversationEntity entity = await db.Conversations.AsNoTracking()
                .Include(c => c.Messages).ThenInclude(m => m.Contents).AsSplitQuery()
                .FirstOrDefaultAsync(c => c.Id == id, cancellationToken).ConfigureAwait(false)
                ?? throw new KeyNotFoundException($"Conversation {id} not found.");
            data = ToExportData(entity);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        PreflightExportFile(destination, overwrite);
        string parent = Path.GetDirectoryName(destination)!;
        cancellationToken.ThrowIfCancellationRequested();
        Directory.CreateDirectory(parent);
        string stagedFilename = Path.Combine(parent, $".simulacrum-export-{Guid.NewGuid():N}.tmp");
        try
        {
            await File.WriteAllTextAsync(stagedFilename, ConversationMarkdownCodec.Encode(data),
                new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(stagedFilename, destination, overwrite);
        }
        finally
        {
            File.Delete(stagedFilename);
        }
    }

    /// <inheritdoc />
    /// <remarks>Not yet available; atomic import is planned for phase 3.</remarks>
    public Task<Guid> ImportConversationAsync(string filename, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        throw new NotSupportedException("Markdown conversation import is not yet implemented (phase 3).");
    }

    private static ConversationData ToExportData(ConversationEntity entity)
        => new(entity.Id, entity.Name, entity.Path, entity.CreatedAt, entity.UpdatedAt, entity.IsFavorite,
            entity.IsArchived, entity.Messages.OrderBy(m => m.OrderIndex).Select(MessageMapper.ToChatMessage).ToList());

    private static string Checksum(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static void PreflightExportFile(string filename, bool overwrite)
    {
        if (Directory.Exists(filename) || (!overwrite && File.Exists(filename)))
        {
            throw new IOException($"Export target '{filename}' already exists.");
        }
    }

    private static async Task<SqliteTransaction> BeginExportReadTransactionAsync(ConversationDbContext db, CancellationToken cancellationToken)
    {
        await db.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        SqliteTransaction transaction = ((SqliteConnection)db.Database.GetDbConnection()).BeginTransaction(deferred: true);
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

    private sealed record StagedExport(string StagedFilename, string RelativeFilename, StoreMarkdownIndex.ConversationEntry Entry);
}
