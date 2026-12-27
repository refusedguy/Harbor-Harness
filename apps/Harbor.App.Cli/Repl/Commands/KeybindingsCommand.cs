using Harbor.Abstractions.Extensions;
using Harbor.Tui.CellForge.Widgets;

namespace Harbor.App.Cli.Repl.Commands;

/// <summary>Read-only grouped keybinding reference (Ctrl+P palette action).</summary>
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
        host.Palette.Model.PushFrame(new PaletteFrame(
            "Keybindings", "keybindings", Harbor.Tui.CellForge.UiDebug.UiDebugKeybindings.BuildItems(),
            OnCommitAsync: (_, _) =>
            {
                host.Palette.Model.Hide();
                host.WakeUp();
                return Task.CompletedTask;
            },
            PreserveOrder: true));
        host.WakeUp();
        return Task.CompletedTask;
    }
}
