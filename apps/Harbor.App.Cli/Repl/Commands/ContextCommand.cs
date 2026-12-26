using Harbor.Abstractions.Extensions;

namespace Harbor.App.Cli.Repl.Commands;

/// <summary>Opens the context-window breakdown modal.</summary>
internal sealed class ContextCommand : IReplCommand
{
    public string Id => "context";
    public IReadOnlyList<string> Aliases => ["ctx"];
    public string Title => "Context";
    public string Description => "show the context-window breakdown";
    public string Group => "Runtime";

    public Task ExecuteAsync(ReplCommandContext ctx, CancellationToken ct)
    {
        Ensure.NotNull(ctx);
        if (ctx.Host is CellForgeReplRunner runner)
        {
            runner.Overlays.ContextBreakdown.Open();
            return Task.CompletedTask;
        }

        ctx.Host.Bridge.AppendSystemLine("context breakdown is available in the interactive CellForge REPL");
        ctx.Host.WakeUp();
        return Task.CompletedTask;
    }
}
