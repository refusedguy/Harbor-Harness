using Harbor.Abstractions.Extensions;

namespace Harbor.Ui.App.Commands.Handlers;

/// <summary>Local (non-slash) command: toggles the vim editing layer.</summary>
public sealed class VimCommand : IHarborCommand
{
    public Task ExecuteAsync(CommandContext ctx, CancellationToken ct)
    {
        Ensure.NotNull(ctx);
        ctx.Ports.ToggleVimMode();
        ctx.Ports.WakeUp();
        return Task.CompletedTask;
    }
}
