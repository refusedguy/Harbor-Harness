using Harbor.Abstractions.Extensions;

using Harbor.Tui.CellForge.Host;

namespace Harbor.Tui.CellForge.Host.Commands;

/// <summary><c>/expand-all</c> — expand every eligible collapsible feed block.</summary>
internal sealed class ExpandAllCommand : ITuiCommand
{

    public Task ExecuteAsync(TuiCommandContext ctx, CancellationToken ct)
    {
        Ensure.NotNull(ctx);
        _ = ctx.Host.Bridge.ExpandAllBlocks();
        ctx.Host.WakeUp();
        return Task.CompletedTask;
    }
}
