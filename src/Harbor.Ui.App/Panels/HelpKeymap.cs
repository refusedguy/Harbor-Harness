using Harbor.Ui.App.State;
namespace Harbor.Ui.App.Panels;

/// <summary>
///     Single source of truth for the builtin help-panel hotkey table. Both the
///     Spectre (<c>contrib/tui/Harbor.Tui.SpectreTui/Panels/Builtin/HelpPanel</c>)
///     and CellForge (<c>CellForgeHelpPanel</c>) help panels render these rows —
///     each in its own widget style (markup vs plain cells) — so the keymap text
///     can no longer drift between renderers. Mirrors the
///     <see cref="Harbor.Ui.App.State.ChatKeyMap"/> default bindings.
///     Pinned pair (#1112): rows are curated display strings, so equality with
///     the resolve table is enforced by <c>HelpKeymapPinTests</c>, not by
///     derivation — update both together when a binding changes.
/// </summary>
public static class HelpKeymap
{
    /// <summary>One hotkey row: the key gesture plus what it does.</summary>
    public sealed record Entry(string Gesture, string Description);

    /// <summary>Hotkey rows in display order.</summary>
    public static IReadOnlyList<Entry> Rows { get; } =
    [
        new("Alt+1..9", "toggle the matching panel (remap in Settings → Panels)"),
        new("Ctrl+Shift+B", "collapse / expand right context sidebar"),
        new("Ctrl+Tab", "cycle panel focus"),
        new("q / Esc", "close focused panel and return focus to chat"),
        new("?", "toggle this help panel"),
        new("Ctrl+Alt+K", "toggle which-key bindings"),
        new("F2", "toggle input/chat focus"),
        new("F12", "toggle logs panel (live ILogger output)"),
        new("Ctrl+L", "clear transcript"),
        new("Ctrl+C", "abort running agent"),
        new("Esc", "quit when no panel or modal owns the key"),
    ];
}
