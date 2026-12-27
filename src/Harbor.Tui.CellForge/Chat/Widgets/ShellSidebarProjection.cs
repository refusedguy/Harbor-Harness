using Harbor.Abstractions.Models;
using Harbor.Ui.App.SessionPicker;

namespace Harbor.Tui.CellForge.Widgets;

/// <summary>Projects stored sessions into compact shell sidebar rows.</summary>
internal static class ShellSidebarProjection
{
    /// <summary>Builds the compact shell sidebar row for a stored session.</summary>
    internal static ShellSessionRow CreateShellRow(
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
            SessionRowProjection.FormatCompactAge(session.UpdatedAt, now),
            string.Empty,
            isActive,
            isPinned,
            session.GitIsDirty,
            status,
            isOpenTab);
    }
}
