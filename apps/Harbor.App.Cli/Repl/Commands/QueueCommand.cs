using Harbor.Abstractions.Extensions;

namespace Harbor.App.Cli.Repl.Commands;

/// <summary>Opens the queued-prompt dock (edit / cancel / inject waiting prompts).</summary>
internal sealed class QueueCommand : IReplCommand
{
    public string Id => "queue";
    public IReadOnlyList<string> Aliases => ["prompts"];
    public string Title => "Queued Prompts";
    public string Description => "edit, cancel or inject prompts queued while the agent runs";
    public string Group => "Runtime";
    public string? Shortcut => "Ctrl+X q";

    public Task ExecuteAsync(ReplCommandContext ctx, CancellationToken ct)
    {
        Ensure.NotNull(ctx);
        if (ctx.Host is CellForgeReplRunner runner)
        {
            runner.Overlays.QueuedDock.Open();
            return Task.CompletedTask;
        }

        ctx.Host.Bridge.AppendSystemLine("queue dock is available in the interactive CellForge REPL");
        ctx.Host.WakeUp();
        return Task.CompletedTask;
    }
}
