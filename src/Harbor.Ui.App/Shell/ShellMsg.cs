using Harbor.Ui.App.Settings;

namespace Harbor.Ui.App.Shell;

/// <summary>
///     Renderer-neutral shell chrome messages (ADR-088 S9), folded into
///     <see cref="HarborUiState.Shell" /> by <see cref="ShellReducer" />. The
///     TUI adapter dispatches these instead of mutating coordinator fields.
/// </summary>
public abstract record ShellMsg
{
    /// <summary>Apply the settings-derived shell config at startup or after a settings edit.</summary>
    public sealed record ApplySettings(ShellChromeConfig Config, bool Startup) : ShellMsg;

    /// <summary>Refresh the applied config from settings on a frame sync.</summary>
    public sealed record SyncConfig(ShellChromeConfig Config) : ShellMsg;

    /// <summary>Report viewport geometry and the current clock bucket.</summary>
    public sealed record SetViewport(int Cols, int Rows, long ClockBucket) : ShellMsg;

    /// <summary>Report live border-resize preview widths (0 clears a preview).</summary>
    public sealed record SetPreviewWidths(int Sidebar, int Context, int Panel) : ShellMsg;

    /// <summary>Set whether the expanded sidebar is collapsed to its icon rail.</summary>
    public sealed record SetCollapsed(bool Collapsed) : ShellMsg;

    /// <summary>Set the shell status hint.</summary>
    public sealed record SetHint(string Hint) : ShellMsg;

    /// <summary>Set the active activity-rail icon.</summary>
    public sealed record SetActiveIcon(string Icon) : ShellMsg;

    /// <summary>Focus the shell sidebar.</summary>
    public sealed record FocusSidebar : ShellMsg;

    /// <summary>Focus the shell sidebar and open its search box.</summary>
    public sealed record BeginSearch : ShellMsg;

    /// <summary>Clear sidebar focus, filter, selection and inline rename/delete state.</summary>
    public sealed record ExitFocus : ShellMsg;

    /// <summary>Drop keyboard focus from the sidebar without clearing its filter.</summary>
    public sealed record ClearSidebarFocus : ShellMsg;

    /// <summary>Clear the sidebar selection and filter query.</summary>
    public sealed record ClearSidebarFilter : ShellMsg;

    /// <summary>Append one typed character to the sidebar search query.</summary>
    public sealed record AppendQuery(char Character) : ShellMsg;

    /// <summary>Remove the last query character.</summary>
    public sealed record BackspaceQuery : ShellMsg;

    /// <summary>Set the clamped sidebar navigation selection.</summary>
    public sealed record SetSelection(int NavIndex, int Count) : ShellMsg;

    /// <summary>Move the sidebar navigation selection by a delta with wraparound.</summary>
    public sealed record MoveSelection(int Delta, int Count) : ShellMsg;

    /// <summary>Set the selected sidebar navigation index directly.</summary>
    public sealed record SetSelectedIndex(int Index) : ShellMsg;

    /// <summary>Cancel inline rename and armed delete, restoring the sidebar hint.</summary>
    public sealed record CancelSessionInteraction : ShellMsg;

    /// <summary>Begin inline rename for a session row.</summary>
    public sealed record BeginRename(string Id, string Title) : ShellMsg;

    /// <summary>Append one typed character to the inline rename draft.</summary>
    public sealed record RenameAppend(char Character) : ShellMsg;

    /// <summary>Remove the last inline rename character.</summary>
    public sealed record RenameBackspace : ShellMsg;

    /// <summary>Close the inline rename and publish a hint.</summary>
    public sealed record EndRename(string Hint) : ShellMsg;

    /// <summary>Arm the delete confirmation for a session row.</summary>
    public sealed record ArmDelete(string Id, string Hint) : ShellMsg;

    /// <summary>Clear an armed delete and publish a hint.</summary>
    public sealed record DisarmDelete(string Hint) : ShellMsg;

    /// <summary>Clear an armed delete without changing the hint.</summary>
    public sealed record ClearDeleteArm : ShellMsg;
}
