using Harbor.Abstractions.Extensions;
using Harbor.Ui.App.State;

namespace Harbor.Ui.App.Commands.Handlers;

/// <summary>Close every open tab except the active one.</summary>
public sealed class CloseOtherTabsCommand : IHarborCommand
{
    public async Task ExecuteAsync(CommandContext ctx, CancellationToken ct)
    {
        Ensure.NotNull(ctx);
        int before = ctx.Store.State.Chat.TabStrip.Tabs.Length;
        if (ctx.Store.State.Chat.TabStrip.ActiveTabId is not { } active)
        {
            ctx.Writer("No active tab.");
            ctx.Ports.WakeUp();
            return;
        }

        HarborEffect effect = ctx.Store.Dispatch(new HarborAppMsg.CloseOtherTabs(active));
        int closed = before - ctx.Store.State.Chat.TabStrip.Tabs.Length;
        if (effect is HarborEffect.ActivateSession activate)
        {
            await ctx.Ports.SwitchToSessionAsync(activate.SessionId.Value, ct).ConfigureAwait(false);
        }

        ctx.Writer(closed > 0
            ? $"✓ closed {closed} other tab(s)"
            : "No other tabs to close.");
        ctx.Ports.WakeUp();
    }
}
