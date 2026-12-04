namespace Simulacrum.AI.Storage.Sqlite;

internal static class MarkdownImportPaths
{
    // Inventory filenames are portable relative paths with forward slashes. Reject aliases
    // (including Windows alternate data streams) before asking the filesystem to resolve them.
    internal static string ResolveFile(string root, string relativeFilename)
    {
        string[] segments = relativeFilename.Split('/');
        if (Path.IsPathRooted(relativeFilename) || segments.Any(segment =>
                segment.Length == 0 || segment is "." or ".." || segment.EndsWith(' ') || segment.EndsWith('.') ||
                segment.Any(ch => char.IsControl(ch) || "<>:\"\\|?*".Contains(ch))))
        {
            throw new FormatException($"Inventory filename '{relativeFilename}' is not a safe relative path.");
        }

        return ResolveEnumeratedFile(root, relativeFilename);
    }

    internal static string ResolveEnumeratedFile(string root, string relativeFilename)
    {
        string[] segments = relativeFilename.Split('/');
        string filename = Path.GetFullPath(Path.Combine(root, Path.Combine(segments)));
        StringComparison comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        string prefix = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
        if (!filename.StartsWith(prefix, comparison))
        {
            throw new FormatException($"Inventory filename '{relativeFilename}' escapes the import directory.");
        }

        string current = root;
        foreach (string segment in segments)
        {
            current = Path.Combine(current, segment);
            RejectLink(current, File.GetAttributes(current));
        }

        return filename;
    }

    internal static IReadOnlyList<string> EnumerateConversations(string root, CancellationToken cancellationToken)
    {
        List<string> files = [];
        Stack<string> directories = new();
        directories.Push(root);
        while (directories.TryPop(out string? directory))
        {
            foreach (FileSystemInfo entry in new DirectoryInfo(directory).EnumerateFileSystemInfos())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if ((entry.Attributes & FileAttributes.Directory) != 0)
                {
                    RejectLink(entry.FullName, entry.Attributes);
                    directories.Push(entry.FullName);
                }
                else if (entry.Extension.Equals(".md", StringComparison.OrdinalIgnoreCase))
                {
                    RejectLink(entry.FullName, entry.Attributes);
                    files.Add(Path.GetRelativePath(root, entry.FullName).Replace(Path.DirectorySeparatorChar, '/'));
                }
            }
        }

        files.Sort(StringComparer.Ordinal);
        return files;
    }

    internal static void RejectLink(string path, FileAttributes attributes)
    {
        if ((attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new FormatException($"Import path '{path}' traverses a symbolic link or junction.");
        }
    }
}
