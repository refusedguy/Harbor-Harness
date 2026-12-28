using Harbor.Tui.CellForge.Layout;
using Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Widgets;

internal enum ImageViewerOverlayAction : byte
{
    None = 0,
}

internal readonly record struct ImageViewerOverlayProps(
    ImageBlock Block,
    int Zoom,
    bool Placed,
    int InnerHeight);

/// <summary>Pure text layout for the fullscreen image viewer body.</summary>
internal sealed class ImageViewerOverlayComponent : CellComponent<ImageViewerOverlayProps, ImageViewerOverlayAction>
{
    private const string Hints = "+/- zoom | m markup | esc close";

    public override CellLayout<ImageViewerOverlayAction> Build(in ImageViewerOverlayProps props, int width)
    {
        int innerW = Math.Max(1, width);
        int innerH = Math.Max(1, props.InnerHeight);
        ImageBlock block = props.Block;
        var card = new CellCard<ImageViewerOverlayAction>(innerW);

        string header = $"{block.Name}  {block.Dimensions ?? block.MimeType}  zoom {props.Zoom}%";
        card.TextAt(
            UnicodeTruncation.Truncate(header, innerW, UnicodeTruncation.Ellipsis),
            PanelChrome.TitleStyle,
            0,
            0,
            truncate: false);

        if (!props.Placed)
        {
            ReadOnlySpan<char> head = block.Name.AsSpan();
            string name = head[..Math.Min(innerW, head.Length)].ToString();
            card.TextAt(name, ChatPalette.ToolOk, 0, 1, truncate: false);
            ReadOnlySpan<char> summarySpan = block.SummaryLine().AsSpan();
            string summary = summarySpan[..Math.Min(innerW, summarySpan.Length)].ToString();
            card.TextAt(summary, ChatPalette.Dim, 0, 2, truncate: false);
        }

        card.TextAt(
            UnicodeTruncation.Truncate(Hints, innerW, string.Empty),
            ChatPalette.Dim,
            0,
            innerH - 1,
            truncate: false);
        return card.Build(height: innerH);
    }
}
