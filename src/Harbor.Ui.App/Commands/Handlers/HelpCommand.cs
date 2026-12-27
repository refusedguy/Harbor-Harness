using Harbor.Abstractions.Extensions;

namespace Harbor.Ui.App.Commands.Handlers;

/// <summary>Palette slash reference — opens the full slash-command palette.</summary>
public sealed class HelpCommand : IHarborCommand
{
    public Task ExecuteAsync(CommandContext ctx, CancellationToken ct)
    {
        Ensure.NotNull(ctx);
        ctx.Ports.OpenSlashPalette();
        ctx.Ports.WakeUp();
        return Task.CompletedTask;
    }
}
