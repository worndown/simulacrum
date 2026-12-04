using System.Text.Json;
using Microsoft.Extensions.AI;

namespace Simulacrum.AI.Storage.Sqlite;

/// <summary>The authoritative inventory for a directory backup; filenames use forward slashes.</summary>
internal sealed record StoreMarkdownIndex(int Version, IReadOnlyList<string> Folders, IReadOnlyList<StoreMarkdownIndex.ConversationEntry> Conversations)
{
    internal const int SchemaVersion = 1;
    internal const string Filename = "_simulacrum-store.md";
    internal const string FooterPrefix = "<!-- simulacrum-store:";

    public string Encode()
    {
        string payload = Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(this, AIJsonUtilities.DefaultOptions));
        return "# Simulacrum conversation backup\n\n" +
               "This backup contains readable conversation Markdown and the original folder hierarchy, including empty folders.\n\n" +
               "The encoded inventory records the files and their SHA-256 checksums. Usage history and execution journals are excluded.\n\n" +
               FooterPrefix + payload + " -->\n";
    }

    internal sealed record ConversationEntry(Guid Id, string Filename, string Checksum);
}
