using Harbor.Abstractions.Extensions;

namespace Harbor.App.Cli.Repl.Commands;

/// <summary><c>/expand-all</c> — expand every eligible collapsible feed block.</summary>
internal sealed class ExpandAllCommand : IReplCommand
{
    public string Id => "expand-all";
    public IReadOnlyList<string> Aliases => ["expand"];
    public string Title => "Expand all";
    public string Description => "expand all collapsible blocks in the feed";
    public string Group => "Runtime";

    public Task ExecuteAsync(ReplCommandContext ctx, CancellationToken ct)
    {
        Ensure.NotNull(ctx);
        _ = ctx.Host.Bridge.ExpandAllBlocks();
        ctx.Host.WakeUp();
        return Task.CompletedTask;
    }
}
