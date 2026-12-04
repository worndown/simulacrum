namespace Simulacrum.AI.Storage.Sqlite;

public sealed partial class SqliteConversationStore
{
    // Phase 1 establishes the required API and provider-independent codec. Filesystem publication
    // and atomic database restore are implemented in phases 2 and 3 of the Markdown backup plan.

    /// <inheritdoc />
    /// <remarks>Not yet available; directory export is planned for phase 2.</remarks>
    public Task ExportStoreAsync(
        string destinationPath,
        bool includeArchived,
        bool overwrite,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        throw new NotSupportedException("Markdown store export is not yet implemented (phase 2).");
    }

    /// <inheritdoc />
    /// <remarks>Not yet available; atomic import is planned for phase 3.</remarks>
    public Task ImportStoreAsync(string path, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        throw new NotSupportedException("Markdown store import is not yet implemented (phase 3).");
    }

    /// <inheritdoc />
    /// <remarks>Not yet available; single-file export is planned for phase 2.</remarks>
    public Task ExportConversationAsync(
        Guid id,
        string filename,
        bool overwrite = false,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        throw new NotSupportedException("Markdown conversation export is not yet implemented (phase 2).");
    }

    /// <inheritdoc />
    /// <remarks>Not yet available; atomic import is planned for phase 3.</remarks>
    public Task<Guid> ImportConversationAsync(string filename, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        throw new NotSupportedException("Markdown conversation import is not yet implemented (phase 3).");
    }
}
