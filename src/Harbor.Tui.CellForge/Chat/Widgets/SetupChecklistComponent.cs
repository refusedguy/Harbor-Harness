using System.Text;
using Harbor.Tui.CellForge.Generic;
using Harbor.Tui.CellForge.Layout;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Ui.App.Projection;

namespace Harbor.Tui.CellForge.Widgets;

internal enum SetupChecklistAction : byte
{
    None = 0,
}

internal readonly record struct SetupChecklistProps(
    SetupChecklistModel Model,
    string Title,
    string FooterHint,
    int InnerRows);

/// <summary>Pure content layout for the setup-guide modal body.</summary>
internal sealed class SetupChecklistComponent : CellComponent<SetupChecklistProps, SetupChecklistAction>
{
    public override CellLayout<SetupChecklistAction> Build(in SetupChecklistProps props, int width)
    {
        int w = Math.Max(1, width);
        int innerRows = Math.Max(0, props.InnerRows);
        SetupChecklistModel model = props.Model;
        var card = new CellCard<SetupChecklistAction>(w);

        card.Text(
            UnicodeTruncation.Truncate(props.Title, w, UnicodeTruncation.Ellipsis),
            PanelChrome.TitleStyle,
            truncate: false);

        int gaugeRow = card.Height;
        card.Custom(
            canvas => PaintGauge(canvas, gaugeRow, w, model.Ratio, model.ProgressText),
            rows: 1);
        card.Text(string.Empty, ChatPalette.Dim, truncate: false);

        IReadOnlyList<SetupTaskState> tasks = model.Tasks;
        for (int i = 0; i < tasks.Count && card.Height < innerRows; i++)
        {
            SetupTaskState task = tasks[i];
            CellStyle markerStyle = task.IsDone
                ? new CellStyle(ChatPalette.Success, attrs: StyleAttr.Bold)
                : ChatPalette.Dim;
            card.Text(
                UnicodeTruncation.Truncate(task.Marker, w, string.Empty),
                markerStyle,
                truncate: false,
                advance: false);
            card.Text(
                UnicodeTruncation.Truncate(task.Label, Math.Max(0, w - 2), UnicodeTruncation.Ellipsis),
                new CellStyle(ChatPalette.Text),
                x: 2,
                truncate: false);
        }

        if (card.Height < innerRows)
        {
            card.PadTo(innerRows - 1);
            card.Text(
                UnicodeTruncation.Truncate(props.FooterHint, w, UnicodeTruncation.Ellipsis),
                ChatPalette.Dim,
                truncate: false);
        }

        return card.Build(height: innerRows);
    }

    private static void PaintGauge(CellCanvas canvas, int row, int width, double ratio, string label)
    {
        if (width <= 0)
        {
            return;
        }

        int filled = GaugeBar.FilledCells(ratio, width);
        var fillStyle = new CellStyle(GenericPalette.Accent);
        CellStyle trackStyle = GenericPalette.Dim;
        if (filled > 0)
        {
            canvas.SetText(0, row, new string(GaugeBar.Filled, filled), fillStyle);
        }

        if (filled < width)
        {
            canvas.SetText(filled, row, new string(GaugeBar.Track, width - filled), trackStyle);
        }

        string text = GaugeBar.LabelText(new GaugeState(ratio, label, ShowLabel: true));
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        int labelWidth = UnicodeWidth.Width(text);
        if (labelWidth <= 0 || labelWidth > width)
        {
            return;
        }

        var onFill = new CellStyle(GenericPalette.Accent, attrs: StyleAttr.Bold);
        CellStyle onTrack = GenericPalette.Dim;
        int cursor = (width - labelWidth) / 2;
        var span = text.AsSpan();
        while (!span.IsEmpty && cursor < width)
        {
            Rune.DecodeFromUtf16(span, out Rune rune, out int consumed);
            if (consumed <= 0)
            {
                break;
            }

            bool overFill = cursor < filled;
            canvas.SetText(cursor, row, span[..consumed].ToString(), overFill ? onFill : onTrack);
            cursor += Math.Max(1, UnicodeWidth.Width(rune));
            span = span[consumed..];
        }
    }
}
