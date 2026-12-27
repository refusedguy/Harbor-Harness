using System.Collections.Generic;
using System.Collections.Immutable;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Ui.App.SessionPicker;
using Harbor.Ui.App.Settings;
using Harbor.Ui.App.State;

namespace Harbor.Ui.App.Shell;

/// <summary>Clock bucketing helper for cached shell row projections.</summary>
public static class ShellClock
{
    /// <summary>Width of one projection clock bucket in seconds.</summary>
    public const long BucketSeconds = 15;

    /// <summary>Bucket key for a timestamp.</summary>
    public static long BucketOf(DateTimeOffset now) => now.ToUnixTimeSeconds() / BucketSeconds;
}

/// <summary>All inputs that shape the projected shell sidebar/header rows.</summary>
public sealed record ShellProjectionInputs(
    long Revision,
    int Cols,
    int Rows,
    ShellChromeConfig Config,
    long ClockBucket,
    DateTimeOffset Now,
    IReadOnlyList<Session>? ListedSessions = null,
    ImmutableArray<SessionInfo> StoreSessions = default,
    IReadOnlyList<SessionInfo>? SidebarSessions = null,
    SessionId? ActiveSessionId = null,
    string? SidebarSessionId = null,
    string? SidebarSessionTitle = null,
    string? FallbackSessionId = null,
    string? FallbackSessionTitle = null,
    TabStripState? TabStrip = null,
    bool AgentRunning = false,
    bool AwaitingApproval = false,
    SessionPickerUiState? SessionPicker = null,
    string? UpdateVersion = null,
    bool IncludeFallbackRow = true,
    bool SortPinnedFirst = true,
    bool UnreadFromStoredStatus = false,
    bool TrimStoredTitles = false);

/// <summary>Projected shell sidebar and header snapshots for one frame.</summary>
public sealed record ShellProjection(ShellSidebarState Sidebar, ShellHeaderState Header);

/// <summary>
///     Pure projection of <see cref="HarborUiState" /> session/tab data and
///     <see cref="ShellUiState" /> chrome semantics into the sidebar and header
///     row snapshots. Callers cache results through
///     <see cref="ShellProjectionCache" />.
/// </summary>
public static class ShellRowProjection
{
    /// <summary>Projects both the sidebar and header snapshots.</summary>
    public static ShellProjection Project(ShellUiState shell, ShellProjectionInputs inputs)
    {
        ArgumentNullException.ThrowIfNull(shell);
        ArgumentNullException.ThrowIfNull(inputs);
        return new ShellProjection(ProjectSidebar(shell, inputs), ProjectHeader(shell, inputs));
    }

    /// <summary>Projects the shell sidebar row snapshot.</summary>
    public static ShellSidebarState ProjectSidebar(ShellUiState shell, ShellProjectionInputs inputs)
    {
        ArgumentNullException.ThrowIfNull(shell);
        ArgumentNullException.ThrowIfNull(inputs);

        string activeId = inputs.ActiveSessionId?.Value
            ?? inputs.SidebarSessionId
            ?? inputs.FallbackSessionId
            ?? string.Empty;
        DateTimeOffset now = inputs.Now;
        TabStripState strip = inputs.TabStrip ?? TabStripState.Empty;
        bool running = inputs.AgentRunning;
        bool awaiting = inputs.AwaitingApproval;
        string query = shell.Query;
        var sessions = new List<ShellSessionRow>();

        IReadOnlyList<Session>? listed = inputs.ListedSessions;
        if (listed is { Count: > 0 })
        {
            for (int i = 0; i < listed.Count; i++)
            {
                Session session = listed[i];
                if (session.IsSubagent())
                {
                    continue;
                }

                bool active = string.Equals(session.Id, activeId, StringComparison.Ordinal);
                string model = $"{session.ProviderId}/{session.Model}";
                if (query.Length > 0
                    && !SessionRowProjection.MatchesQuery(
                        session.Title,
                        session.Id,
                        session.Directory,
                        model,
                        string.Empty,
                        session.Agent,
                        session.GitBranch ?? string.Empty,
                        query))
                {
                    continue;
                }

                SessionTab? openTab = strip.Find(SessionId.Create(session.Id));
                bool unread = openTab?.HasUnread == true;
                SessionPickerStatus status = SessionRowProjection.ResolveStatus(
                    session.Status,
                    active,
                    running,
                    awaiting,
                    unread);
                string title = string.IsNullOrWhiteSpace(session.Title) ? "(untitled)" : session.Title.Trim();
                sessions.Add(new ShellSessionRow(
                    session.Id,
                    title,
                    SessionRowProjection.FormatCompactAge(session.UpdatedAt, now),
                    string.Empty,
                    active,
                    inputs.SessionPicker?.IsPinned(session.Id) == true,
                    session.GitIsDirty,
                    status,
                    openTab is not null));
            }
        }
        else
        {
            ImmutableArray<SessionInfo> storeSessions = inputs.StoreSessions;
            IReadOnlyList<SessionInfo>? source = storeSessions.Length > 0
                ? storeSessions
                : inputs.SidebarSessions;
            if (source is { Count: > 0 })
            {
                for (int i = 0; i < source.Count; i++)
                {
                    SessionInfo session = source[i];
                    if (session.IsSubagent)
                    {
                        continue;
                    }

                    string title = string.IsNullOrWhiteSpace(session.Title)
                        ? "(untitled)"
                        : inputs.TrimStoredTitles ? session.Title.Trim() : session.Title;
                    if (query.Length > 0
                        && !SessionRowProjection.MatchesQuery(
                            title,
                            session.SessionId.Value,
                            string.Empty,
                            string.Empty,
                            string.Empty,
                            string.Empty,
                            string.Empty,
                            query))
                    {
                        continue;
                    }

                    bool active = string.Equals(session.SessionId.Value, activeId, StringComparison.Ordinal);
                    SessionTab? openTab = strip.Find(session.SessionId);
                    bool unread = inputs.UnreadFromStoredStatus
                        ? string.Equals(session.Status, "unread", StringComparison.OrdinalIgnoreCase)
                        : openTab?.HasUnread == true;
                    SessionPickerStatus status = active && awaiting
                        ? SessionPickerStatus.Permission
                        : active && running
                            ? SessionPickerStatus.Running
                            : unread
                                ? SessionPickerStatus.Unread
                                : SessionPickerStatus.None;
                    sessions.Add(new ShellSessionRow(
                        session.SessionId.Value,
                        title,
                        SessionRowProjection.FormatCompactAge(session.LastActivityAt, now),
                        string.Empty,
                        active,
                        inputs.SessionPicker?.IsPinned(session.SessionId.Value) == true,
                        false,
                        status,
                        openTab is not null));
                }
            }
        }

        if (sessions.Count == 0 && inputs.IncludeFallbackRow && activeId.Length > 0)
        {
            SessionPickerStatus activeStatus = awaiting
                ? SessionPickerStatus.Permission
                : running
                    ? SessionPickerStatus.Running
                    : SessionPickerStatus.None;
            string fallbackTitle = string.IsNullOrWhiteSpace(inputs.SidebarSessionTitle)
                ? inputs.FallbackSessionTitle ?? string.Empty
                : inputs.SidebarSessionTitle;
            sessions.Add(new ShellSessionRow(
                activeId,
                fallbackTitle,
                "now",
                string.Empty,
                IsActive: true,
                StatusKind: activeStatus,
                IsOpenTab: strip.Find(SessionId.Create(activeId)) is not null));
        }

        if (inputs.SortPinnedFirst && sessions.Count > 1)
        {
            bool anyPinned = false;
            for (int i = 0; i < sessions.Count; i++)
            {
                if (sessions[i].IsPinned)
                {
                    anyPinned = true;
                    break;
                }
            }

            if (anyPinned)
            {
                var ordered = new List<ShellSessionRow>(sessions.Count);
                for (int i = 0; i < sessions.Count; i++)
                {
                    if (sessions[i].IsPinned)
                    {
                        ordered.Add(sessions[i]);
                    }
                }

                for (int i = 0; i < sessions.Count; i++)
                {
                    if (!sessions[i].IsPinned)
                    {
                        ordered.Add(sessions[i]);
                    }
                }

                sessions = ordered;
            }
        }

        return new ShellSidebarState(
            Query: query,
            Sessions: sessions,
            Panels: Array.Empty<ShellPanelRow>(),
            SelectedIndex: shell.SidebarFocused ? shell.SelectedIndex : -1,
            IsFocused: shell.SidebarFocused,
            SearchFocused: shell.SearchFocused,
            ActiveIcon: shell.ActiveIcon,
            Hint: shell.Hint,
            UpdateVersion: inputs.UpdateVersion)
        {
            RenamingSessionId = shell.RenameSessionId,
            RenameDraft = shell.RenameSessionId.Length == 0 ? string.Empty : shell.RenameDraft,
            DeleteArmedSessionId = shell.DeleteArmedSessionId,
        };
    }

    /// <summary>Projects the shell top-strip/header row snapshot.</summary>
    public static ShellHeaderState ProjectHeader(ShellUiState shell, ShellProjectionInputs inputs)
    {
        ArgumentNullException.ThrowIfNull(shell);
        ArgumentNullException.ThrowIfNull(inputs);

        TabStripState strip = inputs.TabStrip ?? TabStripState.Empty;
        var tabs = new List<ShellSessionRow>(strip.Tabs.Length);
        string activeTab = strip.ActiveTabId?.Value ?? string.Empty;
        for (int i = 0; i < strip.Tabs.Length; i++)
        {
            SessionTab tab = strip.Tabs[i];
            bool active = string.Equals(tab.SessionId.Value, activeTab, StringComparison.Ordinal);
            tabs.Add(new ShellSessionRow(
                tab.SessionId.Value,
                tab.Title,
                Status: active ? "●" : string.Empty,
                IsActive: active));
        }

        string title = inputs.SidebarSessionTitle ?? inputs.FallbackSessionTitle ?? string.Empty;
        return new ShellHeaderState(
            Mode: inputs.Config.Mode,
            Title: title,
            Tabs: tabs,
            IsCompact: ShellChromeLayout.IsNarrow(inputs.Cols),
            Hint: shell.Hint);
    }
}
