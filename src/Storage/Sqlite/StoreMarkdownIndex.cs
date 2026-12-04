using System.Text.Json;
using Microsoft.Extensions.AI;

namespace Simulacrum.AI.Storage.Sqlite;

/// <summary>
/// The authoritative inventory for a directory backup; filenames use forward slashes.
/// </summary>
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

    internal static StoreMarkdownIndex Decode(string markdown)
    {
        string document = markdown.TrimEnd();
        int footer = document.LastIndexOf(FooterPrefix, StringComparison.Ordinal);
        if (footer < 0 || (footer > 0 && document[footer - 1] != '\n') || !document.EndsWith(" -->", StringComparison.Ordinal))
        {
            throw new FormatException("The document has no valid trailing Simulacrum store inventory.");
        }

        string payload = document[(footer + FooterPrefix.Length)..^4];
        if (payload.Length == 0 || payload.Any(ch => !char.IsAsciiLetterOrDigit(ch) && ch is not ('+' or '/' or '=')))
        {
            throw new FormatException("The store inventory is not valid Base64.");
        }

        try
        {
            byte[] bytes = Convert.FromBase64String(payload);
            using JsonDocument json = JsonDocument.Parse(bytes);
            JsonElement root = json.RootElement;
            int version = root.GetProperty(JsonName(nameof(Version))).GetInt32();
            if (version != SchemaVersion)
            {
                throw new NotSupportedException($"Unsupported store Markdown schema version: {version}.");
            }

            // Required fields must be present; deserialization alone accepts omitted record members.
            foreach (JsonElement folder in root.GetProperty(JsonName(nameof(Folders))).EnumerateArray())
            {
                if (folder.GetString() is null)
                {
                    throw new FormatException("The store inventory contains a null folder path.");
                }
            }

            foreach (JsonElement entry in root.GetProperty(JsonName(nameof(Conversations))).EnumerateArray())
            {
                if (!Guid.TryParse(entry.GetProperty(JsonName(nameof(ConversationEntry.Id))).GetString(), out _) ||
                    string.IsNullOrWhiteSpace(entry.GetProperty(JsonName(nameof(ConversationEntry.Filename))).GetString()) ||
                    entry.GetProperty(JsonName(nameof(ConversationEntry.Checksum))).GetString() is not { Length: 64 } checksum ||
                    checksum.Any(ch => !char.IsAsciiHexDigit(ch)))
                {
                    throw new FormatException("The store inventory contains an invalid conversation entry.");
                }
            }

            return JsonSerializer.Deserialize<StoreMarkdownIndex>(bytes, AIJsonUtilities.DefaultOptions)
                   ?? throw new FormatException("The store inventory is empty.");
        }
        catch (Exception exception) when (exception is JsonException or ArgumentException or
                                              InvalidOperationException or KeyNotFoundException)
        {
            throw new FormatException("The store Markdown inventory is malformed.", exception);
        }
    }

    private static string JsonName(string name) => AIJsonUtilities.DefaultOptions.PropertyNamingPolicy?.ConvertName(name) ?? name;

    internal sealed record ConversationEntry(Guid Id, string Filename, string Checksum);
}