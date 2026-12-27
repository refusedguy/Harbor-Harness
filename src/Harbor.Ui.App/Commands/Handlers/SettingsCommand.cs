using Harbor.Abstractions.Extensions;

namespace Harbor.Ui.App.Commands.Handlers;

/// <summary>Opens the interactive settings window (<c>/settings</c> / Ctrl+,).</summary>
public sealed class SettingsCommand : IHarborCommand
{
    public Task ExecuteAsync(CommandContext ctx, CancellationToken ct)
    {
        Ensure.NotNull(ctx);
        ctx.Ports.HidePalette();
        if (ctx.Ports.HasSettingsOverlay)
        {
            ctx.Ports.OpenSettings();
        }
        else
        {
            ctx.Writer("! settings unavailable in this host");
            ctx.Ports.WakeUp();
        }

        return Task.CompletedTask;
    }
}
