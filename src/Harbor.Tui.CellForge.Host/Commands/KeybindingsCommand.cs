using Harbor.Abstractions.Extensions;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.App.Palette;

using Harbor.Tui.CellForge.Host;

namespace Harbor.Tui.CellForge.Host.Commands;

/// <summary>Read-only grouped keybinding reference (Ctrl+P palette action).</summary>
internal sealed class KeybindingsCommand : ITuiCommand
{

    public Task ExecuteAsync(TuiCommandContext ctx, CancellationToken ct)
    {
        Ensure.NotNull(ctx);
        var host = ctx.Host;
        host.Palette.PushFrame(new PaletteFrame(
            "Keybindings",
            "keybindings",
            KeybindingsCatalog.BuildItems(),
            PreserveOrder: true),
            onCommitAsync: (_, _) =>
            {
                host.Palette.Hide();
                host.WakeUp();
                return Task.CompletedTask;
            });
        host.WakeUp();
        return Task.CompletedTask;
    }
}
