using System.Text;
using Harbor.DesignSystem;
using Harbor.Tui.CellForge.Layout;
using Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Widgets;

internal enum StatusRowAction : byte
{
    None = 0,
}

/// <summary>Immutable snapshot of the static status-row segments, reused while values match.</summary>
internal sealed class StatusRowSegments
{
    public static readonly StatusRowSegments Empty = new([]);

    public StatusRowSegments(StatusSeg[] segments)
    {
        Segments = segments;
    }

    internal StatusSeg[] Segments { get; }
}

/// <summary>Compares per-frame segment scratch against the previous immutable snapshot.</summary>
internal sealed class StatusRowSegmentsTracker
{
    private StatusRowSegments _snapshot = StatusRowSegments.Empty;

    public StatusRowSegments Update(ReadOnlySpan<StatusSeg> segments)
    {
        if (segments.IsEmpty)
        {
            _snapshot = StatusRowSegments.Empty;
            return _snapshot;
        }

        StatusSeg[] previous = _snapshot.Segments;
        bool same = previous.Length == segments.Length;
        if (same)
        {
            for (int i = 0; i < segments.Length; i++)
            {
                StatusSeg current = segments[i];
                if (previous[i].Accent != current.Accent
                    || previous[i].FixedPriority != current.FixedPriority
                    || !string.Equals(previous[i].Text, current.Text, StringComparison.Ordinal))
                {
                    same = false;
                    break;
                }
            }
        }

        if (same)
        {
            return _snapshot;
        }

        var copy = new StatusSeg[segments.Length];
        segments.CopyTo(copy);
        _snapshot = new StatusRowSegments(copy);
        return _snapshot;
    }
}

internal readonly record struct StatusBarProps(
    StatusRowSegments Segments,
    bool HasSpinner,
    int Height,
    bool ShowChrome,
    HarborTheme Theme,
    ColorOutputMode ColorMode,
    int MascotReserve,
    string HintText,
    int HintReserve);

/// <summary>
/// Pure layout for the status footer row: full-rect background fill, fitted
/// segment spans with single-space gaps, trailing mascot reservation and the
/// transient shell hint. Tick-driven spinner/mascot glyphs and Fx crossfades
/// stay in <see cref="StatusPanel" /> as post-paint overlays.
/// </summary>
internal sealed class StatusBarComponent
    : CellComponent<StatusBarProps, StatusRowAction>
{
    internal const string SpinnerPlaceholder = " ";

    internal static StatusBarProps PropsOf(
        StatusRowSegments segments,
        bool hasSpinner,
        int height,
        bool showChrome,
        int mascotReserve,
        string hintText,
        int hintReserve) =>
        new(
            segments,
            hasSpinner,
            height,
            showChrome,
            TerminalColorPalette.Current,
            TerminalColorPalette.ColorMode,
            mascotReserve,
            hintText,
            hintReserve);

    public override CellLayout<StatusRowAction> Build(in StatusBarProps props, int width)
    {
        int w = Math.Max(1, width);
        int height = Math.Max(0, props.Height);
        var card = new CellCard<StatusRowAction>(w);

        PackedColor background = props.ShowChrome ? PanelChrome.PanelBackground : ChatPalette.Bg;
        card.Fill(0, 0, w, height, new Rune(' '), new CellStyle(bg: background));

        StatusSeg[] segments = props.Segments.Segments;
        if (segments.Length > 0)
        {
            int budget = w - 1 - props.HintReserve - props.MascotReserve;
            var fitted = new StatusSeg[segments.Length];
            Array.Copy(segments, fitted, segments.Length);
            TruncateModelSegment(fitted, props.HasSpinner ? 1 : 0, budget);
            int kept = StatusBarLayout.Fit(fitted, budget);

            int x = 0;
            for (int i = 0; i < kept; i++)
            {
                if (i > 0)
                {
                    card.TextAt(" ", CellStyle.Plain, x, 0, truncate: false);
                    x++;
                }

                string text = fitted[i].Text;
                card.TextAt(text, StatusBarWidget.StyleOf(fitted[i].Accent), x, 0, truncate: false);
                x += UnicodeWidth.Width(text.AsSpan());
            }
        }

        if (props.HintReserve > 0 && !string.IsNullOrEmpty(props.HintText))
        {
            card.TextAt(
                props.HintText,
                ChatPalette.Dim,
                w - props.HintReserve + 1,
                0,
                truncate: false);
        }

        return card.Build(height: height);
    }

    private static void TruncateModelSegment(Span<StatusSeg> segments, int modelIndex, int budget)
    {
        if ((uint)modelIndex >= (uint)segments.Length || budget <= 0)
        {
            return;
        }

        string model = segments[modelIndex].Text;
        if (string.IsNullOrEmpty(model))
        {
            return;
        }

        int modelWidth = UnicodeWidth.Width(model.AsSpan());
        if (modelWidth <= 1)
        {
            return;
        }

        int total = StatusBarLayout.TotalWidth(segments);
        if (total <= budget)
        {
            return;
        }

        int maxModel = Math.Max(1, budget - (total - modelWidth));
        if (maxModel >= modelWidth)
        {
            return;
        }

        string cut = UnicodeTruncation.Truncate(model, maxModel, UnicodeTruncation.Ellipsis);
        if (cut.Length > 0)
        {
            segments[modelIndex] = new StatusSeg(cut, segments[modelIndex].Accent, segments[modelIndex].FixedPriority);
        }
    }
}