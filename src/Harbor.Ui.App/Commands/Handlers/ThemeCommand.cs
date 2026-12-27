using Harbor.Abstractions.Extensions;

namespace Harbor.Ui.App.Commands.Handlers;

/// <summary>Cycles the terminal theme (Ctrl+P palette action).</summary>
public sealed class ThemeCommand : IHarborCommand
{
    public Task ExecuteAsync(CommandContext ctx, CancellationToken ct)
    {
        Ensure.NotNull(ctx);
        if (!ctx.Ports.CycleTheme())
        {
            ctx.Writer("! theme unavailable in this host");
            ctx.Ports.WakeUp();
        }

        return Task.CompletedTask;
    }
}
