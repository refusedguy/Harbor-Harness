using System.Collections.Generic;
using Harbor.Ui.App.Panels;
using Harbor.Ui.App.SessionPicker;
using Harbor.Ui.Framework.Panels;

namespace Harbor.Tui.CellForge.Widgets;

/// <summary>Hit-test result for the shell sidebar/rail/header.</summary>
public enum ShellSidebarZone : byte
{
    None = 0,
    NewSession = 1,
    Search = 2,
    Session = 3,
    Panel = 4,
    SessionsPicker = 5,
    Panels = 6,
    Settings = 7,
    Brand = 8,
    Overflow = 9,
    Update = 10,
    SessionClose = 11,
}

/// <summary>One clickable shell chrome target.</summary>
public readonly record struct ShellSidebarHit(
    ShellSidebarZone Zone,
    int Index = -1,
    string Id = "",
    int NavIndex = -1);

/// <summary>A session row rendered by the shell sidebar/strip.</summary>
public sealed record ShellSessionRow(
    string Id,
    string Title,
    string RelativeTime = "",
    string Status = "",
    bool IsActive = false,
    bool IsPinned = false,
    bool IsDirty = false,
    SessionPickerStatus StatusKind = SessionPickerStatus.None,
    bool IsOpenTab = false);

/// <summary>A panel row rendered by the shell sidebar.</summary>
public sealed record ShellPanelRow(
    string Id,
    string Title,
    bool IsOpen,
    bool IsFocused = false,
    TuiPanelPlacement Placement = TuiPanelPlacement.Bottom);

/// <summary>Immutable snapshot painted by the shell sidebar and activity rail.</summary>
public sealed record ShellSidebarState(
    string Query = "",
    IReadOnlyList<ShellSessionRow> Sessions = null!,
    IReadOnlyList<ShellPanelRow> Panels = null!,
    int SelectedIndex = -1,
    bool IsFocused = false,
    bool SearchFocused = false,
    string ActiveIcon = "sessions",
    string Hint = "",
    string? UpdateVersion = null)
{
    /// <summary>Static empty snapshot.</summary>
    public static readonly ShellSidebarState Empty = new(
        Sessions: Array.Empty<ShellSessionRow>(),
        Panels: Array.Empty<ShellPanelRow>());

    /// <summary>Session rows.</summary>
    public IReadOnlyList<ShellSessionRow> SessionRows =>
        Sessions ?? Array.Empty<ShellSessionRow>();

    /// <summary>Session id whose inline rename is open; empty when no rename is open.</summary>
    public string RenamingSessionId { get; init; } = string.Empty;

    /// <summary>Current inline rename draft while <see cref="RenamingSessionId" /> is set.</summary>
    public string RenameDraft { get; init; } = string.Empty;

    /// <summary>Session id whose delete confirmation is armed; empty when disarmed.</summary>
    public string DeleteArmedSessionId { get; init; } = string.Empty;

    /// <summary>Panel rows.</summary>
    public IReadOnlyList<ShellPanelRow> PanelRows =>
        Panels ?? Array.Empty<ShellPanelRow>();

    /// <summary>True when a newer release with a matching asset is waiting (indicator visible).</summary>
    public bool HasUpdate => !string.IsNullOrWhiteSpace(UpdateVersion);
}

/// <summary>Immutable snapshot painted by the top strip/header.</summary>
public sealed record ShellHeaderState(
    SidebarMode Mode = SidebarMode.Always,
    string Title = "",
    IReadOnlyList<ShellSessionRow> Tabs = null!,
    bool IsCompact = false,
    string Hint = "")
{
    /// <summary>Static empty snapshot.</summary>
    public static readonly ShellHeaderState Empty = new(
        Tabs: Array.Empty<ShellSessionRow>());

    /// <summary>Open tabs.</summary>
    public IReadOnlyList<ShellSessionRow> TabRows =>
        Tabs ?? Array.Empty<ShellSessionRow>();
}

/// <summary>Draw mode for the reusable sidebar panel leaf.</summary>
public enum ShellSidebarDisplayMode : byte
{
    Context = 0,
    Expanded = 1,
    Rail = 2,
    Header = 3,
    ContextRail = 4,
}
