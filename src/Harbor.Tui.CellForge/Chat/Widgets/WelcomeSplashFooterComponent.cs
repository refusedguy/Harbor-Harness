using Harbor.Tui.CellForge.Layout;

namespace Harbor.Tui.CellForge.Widgets;

internal enum WelcomeSplashFooterAction : byte
{
    None = 0,
}

internal readonly record struct WelcomeSplashFooterProps(string Banner, string ModelLine, bool Compact);

/// <summary>
/// Pure static footer layout for <see cref="WelcomeSplashPanel"/>: the dim
/// centered banner/model block and the cheat-sheet rows. Backdrop, mascot,
/// bubble and Kitty sinks stay direct paints in the panel.
/// </summary>
internal sealed class WelcomeSplashFooterComponent
    : CellComponent<WelcomeSplashFooterProps, WelcomeSplashFooterAction>
{
    internal const int BannerRows = 2;
    internal const int CheatRows = 2;
    internal const int Height = BannerRows + CheatRows;

    private static readonly string[] CheatLines =
    [
        "@file attach · !cmd shell · Ctrl+P settings",
        "/sessions switch · Ctrl+X commands · /undo rewind",
    ];

    public override CellLayout<WelcomeSplashFooterAction> Build(
        in WelcomeSplashFooterProps props,
        int width)
    {
        int w = Math.Max(1, width);
        var card = new CellCard<WelcomeSplashFooterAction>(w);
        CellStyle dim = ChatPalette.Dim;
        AddCentered(card, PanelChrome.FitOverlayText(props.Banner, w), dim, w, 0);
        if (props.ModelLine.Length > 0)
        {
            AddCentered(card, PanelChrome.FitOverlayText(props.ModelLine, w), dim, w, 1);
        }

        var cheatStyle = new CellStyle(ChatPalette.Text, attrs: StyleAttr.Dim);
        int rows = props.Compact ? 1 : Math.Min(CheatLines.Length, CheatRows);
        for (int i = 0; i < rows; i++)
        {
            AddCentered(
                card,
                PanelChrome.FitOverlayText(CheatLines[i], w),
                cheatStyle,
                w,
                BannerRows + i);
        }

        return card.Build(height: Height);
    }

    private static void AddCentered(
        CellCard<WelcomeSplashFooterAction> card,
        string text,
        CellStyle style,
        int width,
        int row)
    {
        if (text.Length == 0)
        {
            return;
        }

        int x = Math.Max(0, (width - UnicodeWidth.Width(text.AsSpan())) / 2);
        card.TextAt(text, style, x, row, truncate: false);
    }
}
