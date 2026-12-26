using Harbor.Abstractions.Extensions;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.Panels;

namespace Harbor.App.Cli.Repl.Commands;

/// <summary>Read-only keybinding reference (Ctrl+P palette action).</summary>
internal sealed class KeybindingsCommand : IReplCommand
{
    public string Id => "keybindings";
    public IReadOnlyList<string> Aliases => [];
    public string Title => "Keybindings";
    public string Description => "show keyboard shortcuts";
    public string Group => "App";

    public Task ExecuteAsync(ReplCommandContext ctx, CancellationToken ct)
    {
        Ensure.NotNull(ctx);
        var host = ctx.Host;
        var items = new List<CommandItem>(HelpKeymap.Rows.Count);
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
