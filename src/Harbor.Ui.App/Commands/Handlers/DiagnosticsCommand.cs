using Harbor.Abstractions.Extensions;
using Harbor.Ui.App.State;
using Harbor.Ui.Framework.Panels;

namespace Harbor.Ui.App.Commands.Handlers;

/// <summary>Opens or focuses the diagnostics panel (Ctrl+P palette action).</summary>
public sealed class DiagnosticsCommand : IHarborCommand
{
    public Task ExecuteAsync(CommandContext ctx, CancellationToken ct)
    {
        Ensure.NotNull(ctx);
        if (!ctx.Ports.HasPanel("diagnostics"))
        {
            ctx.Writer("! diagnostics panel unavailable in this host");
            ctx.Ports.HidePalette();
            ctx.Ports.WakeUp();
            return Task.CompletedTask;
        }

        if (!ctx.Ports.IsPanelEnabled("diagnostics"))
        {
            ctx.Writer("! diagnostics panel is disabled (enable it in Settings → Panels)");
            ctx.Ports.HidePalette();
            ctx.Ports.WakeUp();
            return Task.CompletedTask;
        }

        bool wasHidden = !ctx.Store.State.Ui.PanelStates.TryGetValue("diagnostics", out TuiPanelState state)
            || state == TuiPanelState.Hidden;
        if (wasHidden)
        {
            _ = ctx.Store.Dispatch(new HarborAppMsg.TogglePanel("diagnostics"));
        }

        _ = ctx.Store.Dispatch(new HarborAppMsg.FocusPanel("diagnostics"));
        ctx.Ports.HidePalette();
        ctx.Ports.WakeUp();
        return Task.CompletedTask;
    }
}
