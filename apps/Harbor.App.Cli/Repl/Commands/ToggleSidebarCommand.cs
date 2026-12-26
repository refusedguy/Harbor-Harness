using Harbor.Abstractions.Extensions;

namespace Harbor.App.Cli.Repl.Commands;

/// <summary>Shows or hides the sidebar (Ctrl+P palette action).</summary>
internal sealed class ToggleSidebarCommand : IReplCommand
{
    public string Id => "toggle-sidebar";
    public IReadOnlyList<string> Aliases => [];
    public string Title => "Toggle sidebar";
    public string Description => "show or hide the sidebar";
    public string Group => "Workspace";
    public string? Shortcut => "Ctrl+B";

    public Task ExecuteAsync(ReplCommandContext ctx, CancellationToken ct)
    {
        Ensure.NotNull(ctx);
        if (ctx.Host is CellForgeReplRunner runner)
        {
            runner.Shell.ToggleSidebar();
        }
        else
        {
            ctx.Host.Bridge.AppendSystemLine("! sidebar toggle unavailable in this host");
            ctx.Host.WakeUp();
        }

        return Task.CompletedTask;
    }
}
