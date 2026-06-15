namespace Simulacrum.AI.Storage.Sqlite;

/// <summary>
/// Configuration for the SQLite conversation store. Supply a <see cref="DatabasePath"/> (the common case)
/// or a full <see cref="ConnectionString"/> for advanced scenarios.
/// </summary>
public sealed class SqliteConversationStoreOptions
{
    /// <summary>
    /// Filesystem path to the SQLite database file. Created if it does not exist. Ignored when
    /// <see cref="ConnectionString"/> is set.
    /// </summary>
    public string DatabasePath { get; set; } = string.Empty;

    /// <summary>
    /// Full SQLite connection string. When set, it is used verbatim and <see cref="DatabasePath"/> is
    /// ignored. The caller is responsible for enabling foreign keys (<c>Foreign Keys=True</c>).
    /// </summary>
    public string? ConnectionString { get; set; }
}
