using Simulacrum.AI.Chat;

namespace Simulacrum.AI.Storage.Sqlite.Entities;

/// <summary>
/// A persistent folder addressed by its absolute, case-sensitive path.
/// </summary>
internal sealed class FolderEntity
{
    public string Path { get; set; } = ConversationPath.Root;

    public string? ParentPath { get; set; }
}
