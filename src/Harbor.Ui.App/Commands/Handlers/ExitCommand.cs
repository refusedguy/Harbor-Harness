using Harbor.Abstractions.Extensions;

namespace Harbor.Ui.App.Commands.Handlers;

/// <summary>Quits Harbor from the Ctrl+P palette.</summary>
public sealed class ExitCommand : IHarborCommand
{
    public Task ExecuteAsync(CommandContext ctx, CancellationToken ct)
    {
        Ensure.NotNull(ctx);
        ctx.Ports.HidePalette();
        ctx.Ports.RequestQuit(0);
        ctx.Ports.WakeUp();
        return Task.CompletedTask;
    }
}
