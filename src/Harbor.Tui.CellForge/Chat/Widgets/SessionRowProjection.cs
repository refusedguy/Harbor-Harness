using System.Globalization;
using Harbor.Abstractions.Models;

namespace Harbor.Tui.CellForge.Widgets;

/// <summary>
///     Shared projection from stored sessions to the large picker rows and the
///     compact shell sidebar rows. Status, relative time, pin and dirty markers
///     are derived here so both surfaces stay on the same session data.
/// </summary>
public static class SessionRowProjection
{
    /// <summary>Formats a timestamp as a relative age for the picker preview.</summary>
    public static string FormatAge(DateTimeOffset at, DateTimeOffset now)
    {
        TimeSpan delta = now - at;
        if (delta < TimeSpan.Zero)
        {
            delta = TimeSpan.Zero;
        }

        if (delta.TotalMinutes < 1)
        {
            return "just now";
        }

        if (delta.TotalHours < 1)
        {
            return $"{(int)delta.TotalMinutes}m ago";
        }

        if (delta.TotalDays < 1)
        {
            return $"{(int)delta.TotalHours}h ago";
        }

        if (delta.TotalDays < 30)
        {
            return $"{(int)delta.TotalDays}d ago";
        }

        return at.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    /// <summary>Formats a timestamp as a compact age for one-line session rows.</summary>
    public static string FormatCompactAge(DateTimeOffset at, DateTimeOffset now)
    {
        if (at == default)
        {
            return string.Empty;
        }

        TimeSpan delta = now - at;
        if (delta < TimeSpan.Zero || delta.TotalMinutes < 1)
        {
            return "now";
        }

        if (delta.TotalHours < 1)
        {
            return $"{(int)delta.TotalMinutes}m";
        }

        if (delta.TotalDays < 1)
        {
            return $"{(int)delta.TotalHours}h";
        }

        return delta.TotalDays < 30
            ? $"{(int)delta.TotalDays}d"
            : at.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    /// <summary>One-cell status gutter glyph for a session row.</summary>
    public static char StatusGlyphChar(SessionPickerStatus status) => status switch
    {
        SessionPickerStatus.Running => '◐',
        SessionPickerStatus.Permission => '!',
        SessionPickerStatus.Unread => '•',
        _ => ' ',
    };

    /// <summary>Short status label shown at the end of a picker row.</summary>
    public static string StatusLabel(SessionPickerStatus status) => status switch
    {
        SessionPickerStatus.Running => "run",
        SessionPickerStatus.Permission => "!",
        SessionPickerStatus.Unread => "unread",
        _ => string.Empty,
    };

    /// <summary>Resolves the gutter status from stored and live session state.</summary>
    public static SessionPickerStatus ResolveStatus(
        SessionStatus storedStatus,
        bool isActive,
        bool agentRunning,
        bool awaitingApproval,
        bool hasUnread)
    {
        if (isActive && awaitingApproval)
        {
            return SessionPickerStatus.Permission;
        }

        if ((isActive && agentRunning) || storedStatus == SessionStatus.Working)
        {
            return SessionPickerStatus.Running;
        }

        return hasUnread ? SessionPickerStatus.Unread : SessionPickerStatus.None;
    }

    /// <summary>Resolves the gutter status directly from a stored session.</summary>
    public static SessionPickerStatus ResolveStatus(
        Session session,
        bool isActive,
        bool agentRunning,
        bool awaitingApproval,
        bool hasUnread) =>
        ResolveStatus(session.Status, isActive, agentRunning, awaitingApproval, hasUnread);

    /// <summary>True when the row's title or metadata matches the search query.</summary>
    public static bool MatchesQuery(
        string? title,
        string? sessionId,
        string? directory,
        string? model,
        string? detail,
        string? agent,
        string? branch,
        string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return true;
        }

        string q = query.Trim();
        return Contains(title, q)
            || Contains(sessionId, q)
            || Contains(directory, q)
            || Contains(model, q)
            || Contains(detail, q)
            || Contains(agent, q)
            || Contains(branch, q);
    }

    /// <summary>Builds the picker row for a stored session.</summary>
    public static SessionPickerEntry CreatePickerEntry(
        Session session,
        bool isActive,
        bool isBusy,
        SessionPickerStatus status,
        bool isPinned)
    {
        string title = string.IsNullOrWhiteSpace(session.Title) ? "(untitled)" : session.Title.Trim();
        int tokens = session.Metadata.TokensInput + session.Metadata.TokensOutput;
        return new SessionPickerEntry(
            session.Id,
            title,
            session.Directory,
            session.Id[..Math.Min(8, session.Id.Length)],
            isActive,
            session.UpdatedAt,
            session.Metadata.MessageCount,
            $"{session.ProviderId}/{session.Model}",
            isPinned,
            isBusy,
            status,
            session.Agent,
            session.GitIsDirty,
            session.GitBranch ?? string.Empty,
            string.Empty,
            tokens);
    }

    /// <summary>Builds the compact shell sidebar row for a stored session.</summary>
    public static ShellSessionRow CreateShellRow(
        Session session,
        bool isActive,
        bool isPinned,
        SessionPickerStatus status,
        DateTimeOffset now,
        bool isOpenTab = false)
    {
        string title = string.IsNullOrWhiteSpace(session.Title) ? "(untitled)" : session.Title.Trim();
        return new ShellSessionRow(
            session.Id,
            title,
            FormatCompactAge(session.UpdatedAt, now),
            string.Empty,
            isActive,
            isPinned,
            session.GitIsDirty,
            status,
            isOpenTab);
    }

    private static bool Contains(string? value, string query) =>
        !string.IsNullOrEmpty(value)
        && value.Contains(query, StringComparison.OrdinalIgnoreCase);
}
