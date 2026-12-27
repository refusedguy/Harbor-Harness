using Harbor.Abstractions.Extensions;

namespace Harbor.Ui.App.Commands.Handlers;

/// <summary>Opens the queued-prompt dock (edit / cancel / inject waiting prompts).</summary>
public sealed class QueueCommand : IHarborCommand
{
    public Task ExecuteAsync(CommandContext ctx, CancellationToken ct)
    {
        Ensure.NotNull(ctx);
        if (!ctx.Ports.OpenQueueDock())
        {
            ctx.Writer("queue dock is available in the interactive CellForge REPL");
            ctx.Ports.WakeUp();
        }

        return Task.CompletedTask;
    }
}
