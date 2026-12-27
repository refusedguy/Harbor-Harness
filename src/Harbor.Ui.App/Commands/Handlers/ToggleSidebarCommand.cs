using Harbor.Abstractions.Extensions;

namespace Harbor.Ui.App.Commands.Handlers;

/// <summary>Shows or hides the sidebar (Ctrl+P palette action).</summary>
public sealed class ToggleSidebarCommand : IHarborCommand
{
    public Task ExecuteAsync(CommandContext ctx, CancellationToken ct)
    {
        Ensure.NotNull(ctx);
        if (!ctx.Ports.ToggleSidebar())
        {
            ctx.Writer("! sidebar toggle unavailable in this host");
            ctx.Ports.WakeUp();
        }

        return Task.CompletedTask;
    }
}
