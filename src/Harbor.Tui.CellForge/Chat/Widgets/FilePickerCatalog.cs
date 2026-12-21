namespace Harbor.Tui.CellForge.Widgets;

/// <summary>Converts <c>rg --files</c> output into picker rows.</summary>
public static class FilePickerCatalog
{
    /// <summary>Parses one-path-per-line output, relativizing paths under <paramref name="rootDirectory" />.</summary>
    public static IReadOnlyList<FilePickerItem> ParseRgFiles(string? output, string? rootDirectory = null)
    {
        if (string.IsNullOrWhiteSpace(output))
        {
            return [];
        }

        string root = (rootDirectory ?? string.Empty).Replace('\\', '/').TrimEnd('/');
        var items = new List<FilePickerItem>();
        ReadOnlySpan<char> rest = output.AsSpan();
        while (!rest.IsEmpty)
        {
            int nl = rest.IndexOf('\n');
            ReadOnlySpan<char> raw = nl < 0 ? rest : rest[..nl];
            rest = nl < 0 ? default : rest[(nl + 1)..];
            if (!raw.IsEmpty && raw[^1] == '\r')
            {
                raw = raw[..^1];
            }

            string line = raw.ToString().Trim();
            if (line.Length == 0)
            {
                continue;
            }

            line = line.Replace('\\', '/');
            if (root.Length > 0)
            {
                if (line.StartsWith(root + "/", StringComparison.Ordinal))
                {
                    line = line[(root.Length + 1)..];
                }
                else if (string.Equals(line, root, StringComparison.Ordinal))
                {
                    continue;
                }
            }

            items.Add(new FilePickerItem(line));
        }

        return items;
    }
}
