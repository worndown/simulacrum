using Simulacrum.AI.Chat;

namespace Simulacrum.AI.Storage.Sqlite.Entities;

/// <summary>
/// A persistent folder addressed by its absolute, case-sensitive path.
/// </summary>
internal sealed class FolderEntity
{
    /// <summary>
    /// Absolute, case-sensitive folder path (primary key).
    /// </summary>
    public string Path { get; set; } = ConversationPath.Root;

    /// <summary>
    /// Parent folder path (foreign key), or <c>null</c> for the root folder.
    /// </summary>
    public string? ParentPath { get; set; }
}
