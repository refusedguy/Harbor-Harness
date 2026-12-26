using Harbor.Abstractions.Extensions;

namespace Harbor.App.Cli.Repl.Commands;

/// <summary>Cycles the terminal theme (Ctrl+P palette action).</summary>
internal sealed class ThemeCommand : IReplCommand
{
    public string Id => "theme";
    public IReadOnlyList<string> Aliases => [];
    public string Title => "Theme";
    public string Description => "cycle the terminal theme";
    public string Group => "App";

    public Task ExecuteAsync(ReplCommandContext ctx, CancellationToken ct)
    {
        Ensure.NotNull(ctx);
        if (ctx.Host is CellForgeReplRunner runner)
        {
            runner.SettingsFlow.CycleTheme();
        }
        else
        {
            ctx.Host.Bridge.AppendSystemLine("! theme unavailable in this host");
            ctx.Host.WakeUp();
        }

        return Task.CompletedTask;
    }
}
