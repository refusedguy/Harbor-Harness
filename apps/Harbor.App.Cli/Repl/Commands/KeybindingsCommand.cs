using Harbor.Abstractions.Extensions;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.Panels;

namespace Harbor.App.Cli.Repl.Commands;

/// <summary>Read-only keybinding reference (Ctrl+P palette action).</summary>
internal sealed class KeybindingsCommand : IReplCommand
{
    private static readonly (string Key, string Description)[] ShellRows =
    [
        ("Ctrl+P", "open workspace/app command palette"),
        ("Ctrl+B", "collapse / expand sidebar to icon rail"),
        ("Ctrl+Shift+B", "collapse / expand right context sidebar to compact rail"),
        ("Ctrl+N", "new session"),
        ("Ctrl+Shift+D", "open / close the active panel"),
        ("Ctrl+,", "open settings"),
        ("Ctrl+M", "open model picker"),
        ("Ctrl+S", "open sessions picker"),
        ("Tab / Esc", "cycle focus / return to composer"),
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
        var items = new List<CommandItem>(ShellRows.Length + HelpKeymap.Rows.Count);
        foreach ((string key, string description) in ShellRows)
        {
            items.Add(new CommandItem(key, description, key, string.Empty, "Keybindings"));
        }

        foreach (HelpKeymap.Entry row in HelpKeymap.Rows)
        {
            items.Add(new CommandItem(row.Key, row.Description, row.Key, string.Empty, "Keybindings"));
        }

        host.Palette.PushFrame(new PaletteFrame(
            "Keybindings", "keybindings", items,
            OnCommitAsync: (_, _) =>
            {
                host.Palette.Hide();
                host.WakeUp();
                return Task.CompletedTask;
            }));
        host.WakeUp();
        return Task.CompletedTask;
    }
}
