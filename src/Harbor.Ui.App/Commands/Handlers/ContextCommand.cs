using Harbor.Abstractions.Extensions;

namespace Harbor.Ui.App.Commands.Handlers;

/// <summary>Opens the context-window breakdown modal.</summary>
public sealed class ContextCommand : IHarborCommand
{
    public Task ExecuteAsync(CommandContext ctx, CancellationToken ct)
    {
        Ensure.NotNull(ctx);
        if (!ctx.Ports.OpenContextBreakdown())
        {
            ctx.Writer("context breakdown is available in the interactive CellForge REPL");
            ctx.Ports.WakeUp();
        }

        return Task.CompletedTask;
    }
}
