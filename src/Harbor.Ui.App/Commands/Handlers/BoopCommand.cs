using Harbor.Abstractions.Extensions;

namespace Harbor.Ui.App.Commands.Handlers;

/// <summary><c>/boop</c> — triggers the mascot boop reaction and a local quip.</summary>
public sealed class BoopCommand : IHarborCommand
{
    public Task ExecuteAsync(CommandContext ctx, CancellationToken ct)
    {
        Ensure.NotNull(ctx);
        if (!ctx.Ports.BoopMascot())
        {
            ctx.Writer("boop!");
            ctx.Ports.WakeUp();
        }

        return Task.CompletedTask;
    }
}
