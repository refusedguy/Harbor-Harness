using Harbor.Abstractions.Extensions;
using Harbor.Ui.App.Panels;
using Harbor.Ui.App.State;
using Harbor.Ui.Framework.Panels;
namespace Harbor.App.Cli.Repl.Commands;

/// <summary>Opens or focuses the diagnostics panel (Ctrl+P palette action).</summary>
internal sealed class DiagnosticsCommand : IReplCommand
{
    public string Id => "diagnostics";
    public IReadOnlyList<string> Aliases => ["diagnostics-view"];
    public string Title => "Diagnostics view";
    public string Description => "open the diagnostics panel";
    public string Group => "Workspace";

    public Task ExecuteAsync(ReplCommandContext ctx, CancellationToken ct)
    {
        Ensure.NotNull(ctx);
        var host = ctx.Host;
        IPanelRegistry? registry = host.PanelRegistry;
        if (registry is null || registry.Get("diagnostics") is null)
        {
            host.Bridge.AppendSystemLine("! diagnostics panel unavailable in this host");
            host.Palette.Model.Hide();
            host.WakeUp();
            return Task.CompletedTask;
        }

        if (host is CellForgeReplRunner runner && !runner.Panels.IsPanelEnabled("diagnostics"))
        {
            host.Bridge.AppendSystemLine("! diagnostics panel is disabled (enable it in Settings → Panels)");
            host.Palette.Model.Hide();
            host.WakeUp();
            return Task.CompletedTask;
        }

        bool wasHidden = !host.Store.State.Workspace.PanelStates.TryGetValue("diagnostics", out TuiPanelState state)
            || state == TuiPanelState.Hidden;
        if (wasHidden)
        {
            host.Store.Dispatch(new HarborAppMsg.TogglePanel("diagnostics"));
        }

        host.Store.Dispatch(new HarborAppMsg.FocusPanel("diagnostics"));
        host.Palette.Model.Hide();
        host.WakeUp();
        return Task.CompletedTask;
    }
}
