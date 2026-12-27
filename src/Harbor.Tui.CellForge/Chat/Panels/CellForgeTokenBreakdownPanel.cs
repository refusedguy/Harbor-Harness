using Harbor.Ui.App.Panels;
using Ensure = Harbor.Abstractions.Extensions.Ensure;
using Harbor.Ui.App.Projection;
using Harbor.Ui.App.State;
using Harbor.Ui.Framework.Panels;
namespace Harbor.Tui.CellForge.Panels;

/// <summary>
///     Cell-native token-breakdown panel: cumulative <see cref="HarborUiState.Chat.Cost"/>
///     totals with bars, cache hit rate, and the session cost cell.
/// </summary>
public sealed class CellForgeTokenBreakdownPanel : CellForgePanelBase
{
    /// <inheritdoc />
    public override string Id => "token-breakdown";

    /// <inheritdoc />
    public override string Title => "Token Breakdown";

    /// <inheritdoc />
    public override TuiPanelPlacement DefaultPlacement => TuiPanelPlacement.Bottom;

    /// <inheritdoc />
    public override int DefaultSize => 10;

    private protected override IReadOnlyList<PanelLine> Render(PanelContext ctx)
    {
        Ensure.NotNull(ctx);
        CostSnapshot cost = ctx.State.Chat.Cost;
        long input = cost.TokensIn;
        long output = cost.TokensOut;
        long scale = Math.Max(input, Math.Max(output, 1));
        int barWidth = Math.Max(0, ctx.Width - 24);

        string money = cost.IsCostUnpriced
            ? StatusBarText.UnknownCostCell
            : StatusBarText.CostToUsd(cost.CostUsd);

        var rows = new List<PanelLine>(9)
        {
            PanelView.Section("Token Breakdown"),
            PanelView.Label("cumulative session totals"),
            PanelView.Rule(ctx.Width),
            PanelView.Value($"in    {PanelText.FormatCount(input).PadLeft(12)}  {PanelText.Bar(input, barWidth, scale)}".TrimEnd()),
            PanelView.Value($"out   {PanelText.FormatCount(output).PadLeft(12)}  {PanelText.Bar(output, barWidth, scale)}".TrimEnd()),
        };

        long cacheRead = cost.TokensCacheRead;
        long cacheWrite = cost.TokensCacheWrite;
        int hitPercent = (int)Math.Round(cost.CacheHitRate * 100, MidpointRounding.AwayFromZero);
        rows.Add(cacheRead + cacheWrite > 0
            ? PanelView.Label($"cache read {PanelText.FormatCount(cacheRead)} · write {PanelText.FormatCount(cacheWrite)} · hit {hitPercent}%")
            : PanelView.Label("cache none recorded this session"));

        PanelLine total = cost.IsCostUnpriced
            ? PanelView.Warning($"total {PanelText.FormatCount(input + output).PadLeft(12)}  {money}  (unpriced)")
            : PanelView.Success($"total {PanelText.FormatCount(input + output).PadLeft(12)}  {money}");
        rows.Add(PanelView.Rule(ctx.Width));
        rows.Add(total);

        if (cost.ContextTokens > 0)
        {
            rows.Add(PanelView.Value($"context {PanelText.FormatCount(cost.ContextTokens)} tokens"));
        }

        return rows;
    }
}
