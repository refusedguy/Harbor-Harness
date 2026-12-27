using Harbor.Ui.App.Overlays;
using Harbor.Ui.App.Settings;

namespace Harbor.Ui.App.Shell;

/// <summary>
///     Pure reducer for <see cref="ShellUiState" /> (ADR-088 S9). All shell
///     chrome semantic transitions live here; the TUI adapter only dispatches
///     messages and performs host I/O (rename/delete persistence, pickers).
/// </summary>
public static class ShellReducer
{
    /// <summary>Hint shown while the sidebar moves keyboard focus.</summary>
    public const string SidebarHint =
        "Sidebar: ↑↓ move · Enter open · p pin · r rename · d delete · / search · Esc back";

    /// <summary>Hint shown while sidebar search is active.</summary>
    public const string SearchHint = "Search sessions: type to filter · Esc clear";

    /// <summary>Hint shown while inline rename is active.</summary>
    public const string RenameHint = "Rename session: type · Enter save · Esc cancel";

    /// <summary>Maximum sidebar query length.</summary>
    public const int MaxQueryLength = 128;

    /// <summary>Fold one shell message into the shell state.</summary>
    public static ShellUiState Reduce(ShellUiState state, ShellMsg msg)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(msg);

        return msg switch
        {
            ShellMsg.ApplySettings m => ApplySettings(state, m.Config, m.Startup),
            ShellMsg.SyncConfig m => SyncConfig(state, m.Config),
            ShellMsg.SetViewport m => SetViewport(state, m.Cols, m.Rows, m.ClockBucket),
            ShellMsg.SetPreviewWidths m => SetPreviewWidths(state, m.Sidebar, m.Context, m.Panel),
            ShellMsg.SetCollapsed m => state.Collapsed == m.Collapsed ? state : state with { Collapsed = m.Collapsed },
            ShellMsg.SetHint m => string.Equals(state.Hint, m.Hint, StringComparison.Ordinal)
                ? state
                : state with { Hint = m.Hint },
            ShellMsg.SetActiveIcon m => string.Equals(state.ActiveIcon, m.Icon, StringComparison.Ordinal)
                ? state
                : state with { ActiveIcon = m.Icon },
            ShellMsg.FocusSidebar => state with
            {
                SidebarFocused = true,
                SearchFocused = false,
                Hint = SidebarHint,
            },
            ShellMsg.BeginSearch => state with
            {
                SidebarFocused = true,
                SearchFocused = true,
                RenameSessionId = string.Empty,
                RenameDraft = string.Empty,
                DeleteArmedSessionId = string.Empty,
                ActiveIcon = "search",
                Hint = SearchHint,
            },
            ShellMsg.ExitFocus => state with
            {
                SidebarFocused = false,
                SearchFocused = false,
                Query = string.Empty,
                SelectedIndex = -1,
                RenameSessionId = string.Empty,
                RenameDraft = string.Empty,
                DeleteArmedSessionId = string.Empty,
                Hint = string.Empty,
                ActiveIcon = "sessions",
            },
            ShellMsg.ClearSidebarFocus => state.SidebarFocused || state.SearchFocused
                ? state with { SidebarFocused = false, SearchFocused = false }
                : state,
            ShellMsg.ClearSidebarFilter => state.SelectedIndex == -1 && state.Query.Length == 0
                ? state
                : state with { SelectedIndex = -1, Query = string.Empty },
            ShellMsg.AppendQuery m => AppendQuery(state, m.Character),
            ShellMsg.BackspaceQuery => BackspaceQuery(state),
            ShellMsg.SetSelection m => SetSelection(state, m.NavIndex, m.Count),
            ShellMsg.MoveSelection m => MoveSelection(state, m.Delta, m.Count),
            ShellMsg.SetSelectedIndex m => state.SelectedIndex == m.Index ? state : state with { SelectedIndex = m.Index },
            ShellMsg.CancelSessionInteraction => state with
            {
                RenameSessionId = string.Empty,
                RenameDraft = string.Empty,
                DeleteArmedSessionId = string.Empty,
                Hint = SidebarHint,
            },
            ShellMsg.BeginRename m => state with
            {
                RenameSessionId = m.Id,
                RenameDraft = m.Title,
                DeleteArmedSessionId = string.Empty,
                Hint = RenameHint,
            },
            ShellMsg.RenameAppend m => RenameAppend(state, m.Character),
            ShellMsg.RenameBackspace => RenameBackspace(state),
            ShellMsg.EndRename m => state with
            {
                RenameSessionId = string.Empty,
                RenameDraft = string.Empty,
                Hint = m.Hint,
            },
            ShellMsg.ArmDelete m => state with
            {
                DeleteArmedSessionId = m.Id,
                RenameSessionId = string.Empty,
                RenameDraft = string.Empty,
                Hint = m.Hint,
            },
            ShellMsg.DisarmDelete m => state.DeleteArmedSessionId.Length == 0
                ? state
                : state with { DeleteArmedSessionId = string.Empty, Hint = m.Hint },
            ShellMsg.ClearDeleteArm => state.DeleteArmedSessionId.Length == 0
                ? state
                : state with { DeleteArmedSessionId = string.Empty },
            _ => state,
        };
    }

    private static ShellUiState ApplySettings(ShellUiState state, ShellChromeConfig config, bool startup)
    {
        if (startup)
        {
            return state with
            {
                Config = config,
                LastMode = config.Mode,
                Collapsed = config.Mode == SidebarMode.Rail,
            };
        }

        if (state.LastMode != config.Mode)
        {
            return state with
            {
                Config = config,
                LastMode = config.Mode,
                Collapsed = config.Mode == SidebarMode.Rail,
            };
        }

        return state.Config == config ? state : state with { Config = config };
    }

    private static ShellUiState SyncConfig(ShellUiState state, ShellChromeConfig config)
    {
        if (state.LastMode != config.Mode)
        {
            return state with
            {
                Config = config,
                LastMode = config.Mode,
                Collapsed = config.Mode == SidebarMode.Rail,
            };
        }

        return state.Config == config ? state : state with { Config = config };
    }

    private static ShellUiState SetViewport(ShellUiState state, int cols, int rows, long clockBucket) =>
        state.Cols == cols && state.Rows == rows && state.ClockBucket == clockBucket
            ? state
            : state with { Cols = cols, Rows = rows, ClockBucket = clockBucket };

    private static ShellUiState SetPreviewWidths(ShellUiState state, int sidebar, int context, int panel) =>
        state.SidebarWidthPreview == sidebar
        && state.ContextWidthPreview == context
        && state.PanelWidthPreview == panel
            ? state
            : state with
            {
                SidebarWidthPreview = sidebar,
                ContextWidthPreview = context,
                PanelWidthPreview = panel,
            };

    private static ShellUiState AppendQuery(ShellUiState state, char character)
    {
        if (state.Query.Length >= MaxQueryLength)
        {
            return state;
        }

        return state with { Query = state.Query + character, SelectedIndex = 2 };
    }

    private static ShellUiState BackspaceQuery(ShellUiState state)
    {
        string query = state.Query.Length > 0 ? state.Query[..^1] : state.Query;
        return state.Query.Length == 0 && state.SelectedIndex == 0
            ? state
            : state with { Query = query, SelectedIndex = 0 };
    }

    private static ShellUiState SetSelection(ShellUiState state, int navIndex, int count)
    {
        int next = navIndex >= 0 && navIndex < count ? navIndex : -1;
        return state.SelectedIndex == next ? state : state with { SelectedIndex = next };
    }

    private static ShellUiState MoveSelection(ShellUiState state, int delta, int count)
    {
        int next;
        if (count <= 0)
        {
            next = -1;
        }
        else
        {
            int current = state.SelectedIndex < 0 ? (delta > 0 ? -1 : 0) : state.SelectedIndex;
            next = ((current + delta) % count + count) % count;
        }

        return state.SelectedIndex == next ? state : state with { SelectedIndex = next };
    }

    private static ShellUiState RenameAppend(ShellUiState state, char character)
    {
        if (state.RenameSessionId.Length == 0 || state.RenameDraft.Length >= SessionListSearchModel.MaxTitleLength)
        {
            return state;
        }

        return state with { RenameDraft = state.RenameDraft + character };
    }

    private static ShellUiState RenameBackspace(ShellUiState state)
    {
        if (state.RenameSessionId.Length == 0 || state.RenameDraft.Length == 0)
        {
            return state;
        }

        return state with { RenameDraft = state.RenameDraft[..^1] };
    }
}
