using Ensure = Harbor.Abstractions.Extensions.Ensure;
using Harbor.Ui.App.Projection;
using Harbor.Ui.App.State;
using Harbor.Ui.Framework.Panels;
namespace Harbor.Ui.App.Panels;

/// <summary>
///     Cell-native token-breakdown panel: cumulative <see cref="HarborUiState.Chat.Cost"/>
///     totals with bars, cache hit rate, and the session cost cell.
/// </summary>
public sealed class HarborTokenBreakdownPanel : PanelProviderBase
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
        long totalTokens = input + output;
        long scale = Math.Max(input, Math.Max(output, 1));
        int barWidth = Math.Max(0, ctx.Width - 28);

        string money = cost.IsCostUnpriced
            ? StatusBarText.UnknownCostCell
            : StatusBarText.CostToUsd(cost.CostUsd);

        var rows = new List<PanelLine>(10)
        {
            PanelView.Section("Token Breakdown"),
            PanelView.Label("cumulative session totals"),
            PanelView.Rule(ctx.Width),
            BarRow("in ", input, scale, barWidth, totalTokens, PanelLineKind.Accent),
            BarRow("out", output, scale, barWidth, totalTokens, PanelLineKind.Success),
        };

        long cacheRead = cost.TokensCacheRead;
        long cacheWrite = cost.TokensCacheWrite;
        int hitPercent = (int)Math.Round(cost.CacheHitRate * 100, MidpointRounding.AwayFromZero);
        if (cacheRead + cacheWrite > 0)
        {
            rows.Add(PanelView.Label($"cache read {PanelText.FormatCount(cacheRead)} · write {PanelText.FormatCount(cacheWrite)} · hit {hitPercent}%"));
            long cacheTotal = cacheRead + cacheWrite;
            rows.Add(CacheBarRow(cacheRead, cacheWrite, cacheTotal, hitPercent, barWidth));
        }
        else
        {
            rows.Add(PanelView.Label("cache none recorded this session"));
        }

        PanelLine total = cost.IsCostUnpriced
            ? PanelView.Warning($"total {PanelText.FormatCount(totalTokens).PadLeft(12)}  {money}  (unpriced)")
            : PanelView.Success($"total {PanelText.FormatCount(totalTokens).PadLeft(12)}  {money}");
        rows.Add(PanelView.Rule(ctx.Width));
        rows.Add(total);

        if (cost.ContextTokens > 0)
        {
            rows.Add(PanelView.Value($"context {PanelText.FormatCount(cost.ContextTokens)} tokens"));
        }

        return rows;
    }

    private static PanelLine BarRow(
        string label,
        long value,
        long scale,
        int barWidth,
        long totalTokens,
        PanelLineKind fillKind)
    {
        string prefix = $"{label}  {PanelText.FormatCount(value).PadLeft(12)}  ";
        string bar = PanelText.Bar(value, barWidth, scale);
        int share = totalTokens <= 0
            ? 0
            : (int)Math.Round(value * 100.0 / totalTokens, MidpointRounding.AwayFromZero);
        string suffix = $"  {share,3}%";
        string text = prefix + bar + suffix;
        int filled = 0;
        while (filled < bar.Length && bar[filled] == '█')
        {
            filled++;
        }

        var spans = new List<PanelSpan>(4)
        {
            new(prefix, PanelLineKind.Label),
            new(bar[..filled], fillKind),
            new(bar[filled..], PanelLineKind.Muted),
            new(suffix, PanelLineKind.Value),
        };
        return new PanelLine(text, PanelLineKind.Value, spans);
    }

    private static PanelLine CacheBarRow(
        long cacheRead,
        long cacheWrite,
        long cacheTotal,
        int hitPercent,
        int barWidth)
    {
        string prefix = "cache ";
        string bar = PanelText.Bar(cacheRead, barWidth, Math.Max(cacheTotal, 1));
        string suffix = $"  {hitPercent,3}% hit";
        string text = prefix + bar + suffix;
        int filled = 0;
        while (filled < bar.Length && bar[filled] == '█')
        {
            filled++;
        }

        var spans = new List<PanelSpan>(4)
        {
            new(prefix, PanelLineKind.Label),
            new(bar[..filled], PanelLineKind.Warning),
            new(bar[filled..], PanelLineKind.Muted),
            new(suffix, PanelLineKind.Value),
        };
        return new PanelLine(text, PanelLineKind.Value, spans);
    }
}
