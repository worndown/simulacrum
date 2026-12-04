using System.Security.Cryptography;
using System.Text;
using Simulacrum.AI.Chat;

namespace Simulacrum.AI.Storage.Sqlite;

internal static class MarkdownExportPaths
{
    private const int FolderSegmentLimit = 120;
    private const int CollisionSuffixLength = 14; // "--" and 12 hexadecimal characters

    internal static string ConversationFilename(string? title, Guid id)
        => $"{NormalizeSegment(title ?? "", "conversation", 100)}--{id:D}.md";

    internal static Dictionary<string, string> MapFolders(IReadOnlyList<string> folders)
    {
        Dictionary<string, string> result = new(StringComparer.Ordinal) { [ConversationPath.Root] = "" };
        // Parent paths sort before their descendants. Each sibling group is mapped together so
        // every member of a case-insensitive collision receives a stable, path-derived suffix.
        foreach (IGrouping<string, string> siblings in folders.Where(p => p != ConversationPath.Root)
                     .GroupBy(Parent).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            Dictionary<string, string> segments = siblings.ToDictionary(p => p,
                p => NormalizeSegment(p[(p.LastIndexOf('/') + 1)..], "folder", FolderSegmentLimit), StringComparer.Ordinal);
            foreach (IGrouping<string, KeyValuePair<string, string>> collision in segments.GroupBy(p => p.Value, StringComparer.OrdinalIgnoreCase)
                         .Where(g => g.Count() > 1).ToList())
            {
                foreach (KeyValuePair<string, string> item in collision)
                {
                    string suffix = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(item.Key)))[..12];
                    segments[item.Key] = NormalizeSegment(item.Value, "folder", FolderSegmentLimit - CollisionSuffixLength) + "--" + suffix;
                }
            }

            HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
            foreach ((string original, string segment) in segments.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                if (!names.Add(segment))
                {
                    throw new IOException($"Folder '{original}' still collides after filesystem normalization.");
                }

                string parent = result[siblings.Key];
                result.Add(original, parent.Length == 0 ? segment : parent + "/" + segment);
            }
        }

        return result;
    }

    internal static void ValidateTargets(IEnumerable<string> directories, IEnumerable<string> filenames)
    {
        HashSet<string> targets = new(directories, StringComparer.OrdinalIgnoreCase);
        foreach (string filename in filenames.Prepend(StoreMarkdownIndex.Filename))
        {
            if (!targets.Add(filename))
            {
                throw new IOException($"Export target '{filename}' collides with another generated file or folder.");
            }
        }
    }

    private static string Parent(string path)
    {
        int separator = path.LastIndexOf('/');
        return separator == 0 ? ConversationPath.Root : path[..separator];
    }

    private static string NormalizeSegment(string value, string fallback, int limit)
    {
        StringBuilder normalized = new(value.Length);
        foreach (char ch in value)
        {
            normalized.Append(ch < ' ' || "<>:\"/\\|?*".Contains(ch) ? '_' : ch);
        }
        
        string segment = Truncate(normalized.ToString().TrimEnd(' ', '.'), limit).TrimEnd(' ', '.');
        if (segment.Length == 0)
        {
            return fallback;
        }

        string stem = segment.Split('.')[0].TrimEnd(' ');
        if (stem.Equals("CON", StringComparison.OrdinalIgnoreCase) ||
            stem.Equals("PRN", StringComparison.OrdinalIgnoreCase) ||
            stem.Equals("AUX", StringComparison.OrdinalIgnoreCase) ||
            stem.Equals("NUL", StringComparison.OrdinalIgnoreCase) ||
            stem.Equals("CONIN$", StringComparison.OrdinalIgnoreCase) ||
            stem.Equals("CONOUT$", StringComparison.OrdinalIgnoreCase) ||
            (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.OrdinalIgnoreCase) ||
                                  stem.StartsWith("LPT", StringComparison.OrdinalIgnoreCase)) &&
             "123456789¹²³".Contains(stem[3])))
        {
            segment = "_" + Truncate(segment, limit - 1).TrimEnd(' ', '.');
        }
        return segment;
    }

    private static string Truncate(string value, int limit)
    {
        if (value.Length <= limit)
        {
            return value;
        }
        // Avoid splitting a supplementary Unicode character at the length boundary.
        return value[..(char.IsHighSurrogate(value[limit - 1]) ? limit - 1 : limit)];
    }
}
