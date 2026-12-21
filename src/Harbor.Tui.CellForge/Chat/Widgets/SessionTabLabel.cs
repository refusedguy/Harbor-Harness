namespace Harbor.Tui.CellForge.Widgets;

/// <summary>
/// Unique tab title for a session: the short session id always, plus the
/// working-directory folder when the session has one. Two sessions with the
/// same title or directory still get distinct labels because the id prefix is
/// never dropped.
/// </summary>
public static class SessionTabLabel
{
    private const int ShortIdLength = 8;

    /// <summary>Builds the display label for one session tab.</summary>
    public static string Format(string? sessionId, string? directory = null)
    {
        string id = (sessionId ?? string.Empty).Trim();
        string shortId = id.Length <= ShortIdLength ? id : id[..ShortIdLength];
        string folder = FolderName(directory);
        return folder.Length == 0 ? shortId : $"{shortId} · {folder}";
    }

    /// <summary>Last path segment of <paramref name="directory" />; empty for root/blank paths.</summary>
    public static string FolderName(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory))
        {
            return string.Empty;
        }

        string trimmed = directory.Trim();
        int end = trimmed.Length;
        while (end > 0 && (trimmed[end - 1] == '/' || trimmed[end - 1] == '\\'))
        {
            end--;
        }

        if (end == 0)
        {
            return string.Empty;
        }

        int slash = trimmed.LastIndexOfAny(['/', '\\'], end - 1);
        string name = slash >= 0 ? trimmed[(slash + 1)..end] : trimmed[..end];
        return name.Trim();
    }
}
