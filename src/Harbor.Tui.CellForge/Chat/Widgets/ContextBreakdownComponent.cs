using System.Globalization;
using System.Text;
using Harbor.Abstractions.Models;
using Harbor.Tui.CellForge.Layout;
using Harbor.Ui.App.Overlays;

namespace Harbor.Tui.CellForge.Widgets;

internal enum ContextBreakdownAction : byte
{
    None = 0,
}

internal readonly record struct ContextBreakdownProps(ContextBreakdownData Data, int FooterRow);

/// <summary>Pure content layout for the context breakdown modal.</summary>
internal sealed class ContextBreakdownComponent : CellComponent<ContextBreakdownProps, ContextBreakdownAction>
{
    private static readonly string[] Labels =
    [
        "free",
        "messages",
        "session input",
        "session output",
        "cache read",
        "cache write",
    ];

    public override CellLayout<ContextBreakdownAction> Build(in ContextBreakdownProps props, int width)
    {
        int w = Math.Max(1, width);
        ContextBreakdownData data = props.Data;
        var card = new CellCard<ContextBreakdownAction>(w);
        card.Text(PanelChrome.FitOverlayText("CONTEXT WINDOW", w), PanelChrome.TitleStyle, truncate: false);
        card.Text(string.Empty, ChatPalette.Dim, truncate: false);

        int pct = data.ContextWindow > 0
            ? ContextUsage.PercentUsed(data.ContextTokensUsed, data.ContextWindow)
            : 0;
        int shown = data.ContextTokensUsed;
        int window = Math.Max(1, data.ContextWindow);
        string usedText = $"ctx {pct.ToString(CultureInfo.InvariantCulture)}% · "
            + $"{shown.ToString(CultureInfo.InvariantCulture)} / "
            + $"{window.ToString(CultureInfo.InvariantCulture)} tokens";
        card.Text(PanelChrome.FitOverlayText(usedText, w), new CellStyle(ChatPalette.Text), truncate: false);

        int barCells = Math.Max(0, w - 2);
        int filled = Math.Clamp((pct * barCells + 50) / 100, 0, barCells);
        card.Custom(canvas =>
        {
            if (barCells <= 0)
            {
                return;
            }

            var filledStyle = new CellStyle(ChatPalette.Accent);
            var emptyStyle = new CellStyle(ChatPalette.Border);
            for (int i = 0; i < barCells; i++)
            {
                canvas.SetRune(1 + i, 3, new Rune(i < filled ? '█' : '░'),
                    i < filled ? filledStyle : emptyStyle);
            }
        }, rows: 1);

        string[] values =
        [
            Math.Max(0, window - shown).ToString(CultureInfo.InvariantCulture) + " tokens",
            data.MessageCount.ToString(CultureInfo.InvariantCulture),
            data.TokensIn.ToString(CultureInfo.InvariantCulture) + " tokens",
            data.TokensOut.ToString(CultureInfo.InvariantCulture) + " tokens",
            data.CacheRead.ToString(CultureInfo.InvariantCulture) + " tokens",
            data.CacheWrite.ToString(CultureInfo.InvariantCulture) + " tokens",
        ];

        for (int i = 0; i < Labels.Length; i++)
        {
            if (card.Height >= props.FooterRow)
            {
                break;
            }

            card.Text(
                PanelChrome.FitOverlayText(Labels[i] + ": " + values[i], w),
                ChatPalette.ToolArgs,
                truncate: false);
        }

        if (card.Height < props.FooterRow)
        {
            string cost = PanelChrome.FitOverlayText(
                "session cost: " + (data.IsCostUnpriced ? UsdCell.Unpriced : UsdCell.ToUsd(data.CostUsd)),
                w);
            card.Text(cost, ChatPalette.ToolArgs, truncate: false);
        }

        while (card.Height < props.FooterRow)
        {
            card.Text(string.Empty, ChatPalette.Dim, truncate: false);
        }

        card.Text(PanelChrome.FitOverlayText("esc close", w), ChatPalette.Dim, truncate: false);
        return card.Build();
    }
}
