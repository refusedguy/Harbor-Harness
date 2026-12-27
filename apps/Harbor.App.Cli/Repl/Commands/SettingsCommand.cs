using Harbor.Abstractions.Extensions;
using Harbor.Tui.CellForge.Widgets;

namespace Harbor.App.Cli.Repl.Commands;

/// <summary>Opens the interactive settings window (<c>/settings</c> / Ctrl+,).</summary>
internal sealed class SettingsCommand : ITuiCommand
{

    public Task ExecuteAsync(TuiCommandContext ctx, CancellationToken ct)
    {
        Ensure.NotNull(ctx);
        var host = ctx.Host;
        host.Palette.Model.Hide();
        if (host.HasSettingsOverlay)
        {
            host.OpenSettings();
        }
        else
        {
            host.Bridge.AppendSystemLine("! settings unavailable in this host");
            host.WakeUp();
        }

        return Task.CompletedTask;
    }
}
