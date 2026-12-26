using Harbor.Abstractions.Extensions;
using Harbor.Tui.CellForge.Widgets;

namespace Harbor.App.Cli.Repl.Commands;

/// <summary>Read-only grouped keybinding reference (Ctrl+P palette action).</summary>
internal sealed class KeybindingsCommand : IReplCommand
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

    public string Id => "keybindings";
    public IReadOnlyList<string> Aliases => [];
    public string Title => "Keybindings";
    public string Description => "show keyboard shortcuts";
    public string Group => "App";

    public Task ExecuteAsync(ReplCommandContext ctx, CancellationToken ct)
    {
        Ensure.NotNull(ctx);
        var host = ctx.Host;
        var items = new List<CommandItem>(Rows.Length);
        foreach ((string group, string key, string action) in Rows)
        {
            items.Add(new CommandItem(
                $"{group}:{key}",
                key,
                action,
                string.Empty,
                group));
        }

        host.Palette.PushFrame(new PaletteFrame(
            "Keybindings", "keybindings", items,
            OnCommitAsync: (_, _) =>
            {
                host.Palette.Hide();
                host.WakeUp();
                return Task.CompletedTask;
            },
            PreserveOrder: true));
        host.WakeUp();
        return Task.CompletedTask;
    }
}
