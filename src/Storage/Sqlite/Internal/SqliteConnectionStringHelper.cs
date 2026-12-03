using Microsoft.Data.Sqlite;

namespace Simulacrum.AI.Storage.Sqlite.Internal;

/// <summary>
/// Builds the SQLite connection string used by the store (foreign keys enforced).
/// </summary>
internal static class SqliteConnectionStringHelper
{
    /// <summary>
    /// Returns the explicit connection string, or one derived from the database path.
    /// </summary>
    public static string Build(SqliteConversationStoreOptions options)
    {
        if (!string.IsNullOrWhiteSpace(options.ConnectionString))
        {
            return options.ConnectionString;
        }

        if (string.IsNullOrWhiteSpace(options.DatabasePath))
        {
            throw new ArgumentException("A database path or connection string must be provided.", nameof(options));
        }

        return BuildFromPath(options.DatabasePath);
    }

    /// <summary>
    /// Builds a connection string for a database file path with foreign keys enabled.
    /// </summary>
    public static string BuildFromPath(string databasePath)
        => new SqliteConnectionStringBuilder { DataSource = databasePath, ForeignKeys = true }.ToString();
}
