using Harbor.Abstractions.Extensions;

namespace Harbor.App.Cli.Repl.Commands;

/// <summary><c>/collapse-all</c> — collapse every eligible collapsible feed block.</summary>
internal sealed class CollapseAllCommand : IReplCommand
{
    public string Id => "collapse-all";
    public IReadOnlyList<string> Aliases => ["collapse"];
    public string Title => "Collapse all";
    public string Description => "collapse all collapsible blocks in the feed";
    public string Group => "Runtime";

    public Task ExecuteAsync(ReplCommandContext ctx, CancellationToken ct)
    {
        Ensure.NotNull(ctx);
        _ = ctx.Host.Bridge.CollapseAllBlocks();
        ctx.Host.WakeUp();
        return Task.CompletedTask;
    }
}
