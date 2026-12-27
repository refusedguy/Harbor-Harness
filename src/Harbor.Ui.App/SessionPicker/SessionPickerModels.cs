namespace Harbor.Ui.App.SessionPicker;

/// <summary>Status gutter for a session row.</summary>
public enum SessionPickerStatus : byte
{
    None = 0,
    Running = 1,
    Permission = 2,
    Unread = 3,
}

/// <summary>One session row supplied to the sessions picker overlay.</summary>
/// <param name="SessionId">Stable session identifier.</param>
/// <param name="Title">Human-readable title.</param>
/// <param name="ProjectDirectory">Project root / cwd used for scope and metadata search.</param>
/// <param name="Detail">Optional secondary text (id, branch, short detail).</param>
/// <param name="IsActive">True for the session currently open.</param>
/// <param name="LastActivityAt">Ordering key and relative-time source.</param>
/// <param name="MessageCount">Stored message count shown in the preview.</param>
/// <param name="Model">Provider/model label shown in the preview.</param>
/// <param name="IsPinned">True when the session belongs to the Pinned group.</param>
/// <param name="IsBusy">True when the session cannot be deleted or renamed.</param>
/// <param name="Status">Gutter status (running, permission, unread).</param>
/// <param name="Agent">Agent label shown in the preview.</param>
/// <param name="IsDirty">True when the session working tree has changes.</param>
/// <param name="Branch">Git branch shown in the preview.</param>
/// <param name="RecentPrompt">Recent user prompt shown in the preview.</param>
/// <param name="Tokens">Total token count shown in the preview.</param>
public sealed record SessionPickerEntry(
    string SessionId,
    string Title,
    string ProjectDirectory = "",
    string Detail = "",
    bool IsActive = false,
    DateTimeOffset LastActivityAt = default,
    int MessageCount = 0,
    string Model = "",
    bool IsPinned = false,
    bool IsBusy = false,
    SessionPickerStatus Status = SessionPickerStatus.None,
    string Agent = "",
    bool IsDirty = false,
    string Branch = "",
    string RecentPrompt = "",
    int Tokens = 0)
{
    /// <summary>True while the agent is running in this session.</summary>
    public bool IsRunning => Status == SessionPickerStatus.Running;
}

/// <summary>One displayed list row: a group header or a session entry.</summary>
public sealed record SessionPickerRow(string? Group, SessionPickerEntry? Entry, int GroupCount = 0);

/// <summary>Row and preview label formatting shared by the picker and its tests.</summary>
public static class SessionPickerFormat
{
    /// <summary>Formats the compact age and status suffix for one picker row.</summary>
    public static string RowMeta(SessionPickerEntry entry, DateTimeOffset now)
    {
        var parts = new List<string>(2);
        if (entry.LastActivityAt != default)
        {
            string age = SessionRowProjection.FormatCompactAge(entry.LastActivityAt, now);
            if (age.Length > 0)
            {
                parts.Add(age);
            }
        }

        string status = SessionRowProjection.StatusLabel(entry.Status);
        if (status.Length > 0)
        {
            parts.Add(status);
        }

        return string.Join(" ", parts);
    }

    /// <summary>Formats the preview pane's status label for an entry.</summary>
    public static string PreviewStatus(SessionPickerEntry entry) => entry.Status switch
    {
        SessionPickerStatus.Running => "running",
        SessionPickerStatus.Permission => "awaiting permission",
        SessionPickerStatus.Unread => "unread",
        _ => entry.IsActive ? "active" : "idle",
    };
}
