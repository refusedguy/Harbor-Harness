using Harbor.Abstractions.Extensions;

namespace Harbor.App.Cli.Repl.Commands;

/// <summary><c>/boop</c> — triggers the mascot boop reaction and a local quip.</summary>
internal sealed class BoopCommand : IReplCommand
{
    public string Id => "boop";
    public IReadOnlyList<string> Aliases => [];
    public string Title => "Boop";
    public string Description => "boop the mascot";
    public string Group => "Fun";

    public Task ExecuteAsync(ReplCommandContext ctx, CancellationToken ct)
    {
        Ensure.NotNull(ctx);
        if (ctx.Host is CellForgeReplRunner runner)
        {
            runner.BoopCommand();
        }
        else
        {
            ctx.Host.Bridge.AppendSystemLine("boop!");
            ctx.Host.WakeUp();
        }

        return Task.CompletedTask;
    }
}
