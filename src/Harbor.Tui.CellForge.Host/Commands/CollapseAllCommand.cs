using Harbor.Abstractions.Extensions;

using Harbor.Tui.CellForge.Host;

namespace Harbor.Tui.CellForge.Host.Commands;

/// <summary><c>/collapse-all</c> — collapse every eligible collapsible feed block.</summary>
internal sealed class CollapseAllCommand : ITuiCommand
{

    public Task ExecuteAsync(TuiCommandContext ctx, CancellationToken ct)
    {
        Ensure.NotNull(ctx);
        _ = ctx.Host.Bridge.CollapseAllBlocks();
        ctx.Host.WakeUp();
        return Task.CompletedTask;
    }
}
