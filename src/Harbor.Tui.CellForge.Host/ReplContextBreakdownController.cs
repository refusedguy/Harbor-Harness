using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.App.Overlays;
using Harbor.Ui.App.State;
namespace Harbor.Tui.CellForge.Host;

/// <summary>
///     Owns the context-window breakdown modal: lazy overlay/layer creation and
///     the open/close damage + wake effects.
/// </summary>
internal sealed class ReplContextBreakdownController(CellForgeReplRunner host)
{
    private ContextBreakdownOverlay? _overlay;
    private ContextBreakdownLayer? _layer;

    /// <summary>Context-window breakdown modal (/context or click on ctx %).</summary>
    internal ContextBreakdownOverlay Overlay => _overlay ??= new ContextBreakdownOverlay(host._replStore);

    /// <summary>Overlay layer that paints and hit-tests the context breakdown.</summary>
    internal ContextBreakdownLayer Layer => _layer ??= new ContextBreakdownLayer(Overlay);

    /// <summary>True while the breakdown modal is open.</summary>
    internal bool Visible => Overlay.Visible;

    internal void Open()
    {
        host._palette.Controller.Hide();
        int used = host._status.TryGetContextTokens(out int usedTokens) ? usedTokens : 0;
        int window = host._status.ContextWindow > 0
            ? host._status.ContextWindow
            : host.Screen.Sidebar?.State.ContextWindow ?? 0;
        CostSnapshot cost = host._replStore.State.Chat.Cost;
        if (used <= 0 && host.Screen.Sidebar is { } sidebar && sidebar.State.ContextTokens > 0)
        {
            used = (int)Math.Min(sidebar.State.ContextTokens, int.MaxValue);
        }

        if (used <= 0 && cost.ContextTokens > 0)
        {
            used = (int)Math.Min(cost.ContextTokens, int.MaxValue);
        }

        Overlay.Show(new ContextBreakdownData(
            ContextTokensUsed: used,
            ContextWindow: window,
            TokensIn: cost.TokensIn,
            TokensOut: cost.TokensOut,
            CacheRead: cost.TokensCacheRead,
            CacheWrite: cost.TokensCacheWrite,
            CostUsd: cost.CostUsd,
            MessageCount: host._timeline.Count,
            IsCostUnpriced: cost.IsCostUnpriced));

        host._replStore.DamageAll();
        host._wake.Writer.TryWrite(null);
    }

    internal void Close()
    {
        if (Visible)
        {
            Overlay.Hide();
            host._replStore.DamageAll();
            host._wake.Writer.TryWrite(null);
        }
    }
}
