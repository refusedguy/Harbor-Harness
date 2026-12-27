using Harbor.Tui.CellForge.Widgets;

using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.DesignSystem;
using Harbor.Tui.CellForge.Brand;
using Harbor.Tui.CellForge.Generic.Widgets;
using Harbor.Tui.CellForge.Input;
using Harbor.Tui.CellForge.Mascot;
using Harbor.Tui.CellForge.Panels;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Raster;
using Harbor.Tui.CellForge.Raster.Welcome;
using Harbor.Tui.CellForge.Streaming;
using Harbor.Tui.CellForge.Welcome;
using Harbor.Ui.Framework.Panels;
using Harbor.Ui.Framework.Rendering;
using Harbor.Ui.Framework.Rendering.Input;
using Harbor.Ui.Framework.Rendering.Widgets;
using Harbor.Ui.Framework.Services;
using Harbor.Ui.Framework.State;
using EngineCells = Harbor.Tui.CellForge.Rendering;
namespace Harbor.Tui.CellForge.UiDebug;

/// <summary>Grouped keyboard reference shared by the Ctrl+P command and UI debug gallery.</summary>
public static class UiDebugKeybindings
{
    private static readonly (string Group, string Key, string Action)[] Rows =
    [
        ("Navigation", "Ctrl+P", "Open command palette"),
        ("Navigation", "Tab / Esc", "Cycle focus / close layer; quit when idle"),
        ("Navigation", "F2", "Toggle input/chat focus"),
        ("Navigation", "Ctrl+Alt+K", "Toggle which-key bindings"),
        ("Panels", "Ctrl+Shift+D", "Toggle active panel"),
        ("Panels", "Alt+1..9", "Toggle panel slot"),
        ("Panels", "Alt+T / Ctrl+`", "Toggle Tools / Terminal panels"),
        ("Panels", "Ctrl+Tab", "Cycle panel focus"),
        ("Panels", "F12", "Toggle logs panel"),
        ("Panels", "q / Esc", "Close focused panel; return focus to chat"),
        ("Panels", "Drag border", "Resize panel dock or sidebar; double-click sidebar border toggles rail"),
        ("Sessions", "Ctrl+N", "New session"),
        ("Sessions", "Ctrl+S", "Open sessions picker"),
        ("Sessions", "Ctrl+T / Ctrl+W", "Open / close tab"),
        ("Sessions", "Tab × / right-click", "Close a tab or open Close / Close others / Close all"),
        ("Models & Auth", "Ctrl+M", "Open model picker"),
        ("Models & Auth", "/providers", "Browse providers & set API keys"),
        ("Settings & App", "Ctrl+,", "Open settings"),
        ("Settings & App", "Ctrl+B / Ctrl+Shift+B", "Toggle left / right sidebar"),
        ("Settings & App", "?", "Toggle help panel"),
        ("Settings & App", "Ctrl+L", "Clear transcript"),
        ("Settings & App", "Ctrl+C", "Abort turn; twice idle quits"),
    ];

    /// <summary>Builds palette rows in keybinding reference order.</summary>
    public static IReadOnlyList<CommandItem> BuildItems()
    {
        var items = new List<CommandItem>(Rows.Length);
        foreach ((string group, string key, string action) in Rows)
        {
            items.Add(new CommandItem(group + ":" + key, key, action, string.Empty, group));
        }

        return items;
    }
}
