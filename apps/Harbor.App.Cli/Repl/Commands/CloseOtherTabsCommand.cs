using Harbor.Abstractions.Extensions;
using Harbor.Abstractions.Tools;
using Harbor.Ui.App.State;
namespace Harbor.App.Cli.Repl.Commands;

/// <summary>Close every open tab except the active one.</summary>
internal sealed class CloseOtherTabsCommand : IReplCommand
{
    public string Id => "close-other-tabs";
    public IReadOnlyList<string> Aliases => ["close-others"];
    public string Title => "Close Other Tabs";
    public string Description => "close every tab except the active one";
    public string Group => "Sessions";
    public string? Shortcut => "Ctrl+X o";

    public async Task ExecuteAsync(ReplCommandContext ctx, CancellationToken ct)
    {
        Ensure.NotNull(ctx);
        var host = ctx.Host;
        int before = host.Store.State.Chat.TabStrip.Tabs.Length;
        if (host.Store.State.Chat.TabStrip.ActiveTabId is not { } active)
        {
            host.Bridge.AppendSystemLine("No active tab.");
            host.WakeUp();
            return;
        }
        HarborEffect effect = host.Store.Dispatch(new HarborAppMsg.CloseOtherTabs(active));
        int closed = before - host.Store.State.Chat.TabStrip.Tabs.Length;
        if (effect is HarborEffect.ActivateSession activate)
        {
            await host.SwitchToSessionAsync(activate.SessionId.Value, ct).ConfigureAwait(false);
        }

        host.Bridge.AppendSystemLine(closed > 0
            ? $"✓ closed {closed} other tab(s)"
            : "No other tabs to close.");
        host.WakeUp();
    }
}
