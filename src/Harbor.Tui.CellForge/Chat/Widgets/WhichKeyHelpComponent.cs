using Harbor.Tui.CellForge.Layout;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Ui.App.Overlays;
using Harbor.Ui.App.Panels;
using KeyLegendInput = Harbor.Tui.CellForge.Input;

namespace Harbor.Tui.CellForge.Widgets;

internal enum WhichKeyAction : byte
{
    None = 0,
    Dismiss = 1,
}

internal readonly record struct WhichKeyProps(
    WhichKeyUiState State,
    KeyLegendInput.KeyLegend? Legend,
    int VisibleRows);

/// <summary>Pure line layout and dismissal routing for the which-key help modal.</summary>
internal sealed class WhichKeyHelpComponent : CellComponent<WhichKeyProps, WhichKeyAction>
{
    private const int HotStart = 3;

    internal static readonly KeyBindings<WhichKeyAction> Keys = BuildKeys();

    private static KeyBindings<WhichKeyAction> BuildKeys()
    {
        var keys = new KeyBindings<WhichKeyAction>();
        keys.Bind(KeyGesture.ForKey(KeyCode.Escape), WhichKeyAction.Dismiss);
        keys.Bind(KeyGesture.ForChar('?'), WhichKeyAction.Dismiss);
        keys.Bind(KeyGesture.ForChar('?', KeyModifiers.Shift), WhichKeyAction.Dismiss);
        return keys;
    }

    /// <summary>Routes Esc (any modifiers) and plain/shifted '?' to Dismiss on press/repeat.</summary>
    internal static bool TryRoute(in KeyEvent key, out WhichKeyAction action)
    {
        if (key.EventType is not (KeyEventType.Press or KeyEventType.Repeat))
        {
            action = default;
            return false;
        }

        if (key.Key == KeyCode.Escape)
        {
            action = WhichKeyAction.Dismiss;
            return true;
        }

        return Keys.TryRoute(in key, out action);
    }

    public override CellLayout<WhichKeyAction> Build(in WhichKeyProps props, int width)
    {
        List<string> lines = BuildLines(in props, width);
        int rows = Math.Max(0, Math.Min(lines.Count, props.VisibleRows));
        List<string> visible = SelectVisible(lines, rows);
        var card = new CellCard<WhichKeyAction>(Math.Max(1, width));
        for (int i = 0; i < visible.Count; i++)
        {
            string line = visible[i];
            card.Text(line, StyleFor(i, line), truncate: false);
        }

        return card.Build(height: visible.Count);
    }

    private static List<string> SelectVisible(List<string> lines, int rows)
    {
        if (lines.Count <= rows)
        {
            return lines;
        }

        int hotEnd = HotStart;
        while (hotEnd < lines.Count && lines[hotEnd].Length > 0)
        {
            hotEnd++;
        }

        int tailCount = lines.Count - hotEnd;
        int keepHot = rows - HotStart - tailCount;
        var visible = new List<string>(rows);
        if (hotEnd < lines.Count && keepHot >= 0)
        {
            for (int i = 0; i < HotStart + keepHot; i++)
            {
                visible.Add(lines[i]);
            }

            for (int i = hotEnd; i < lines.Count; i++)
            {
                visible.Add(lines[i]);
            }

            return visible;
        }

        for (int i = 0; i < rows - 1; i++)
        {
            visible.Add(lines[i]);
        }

        if (lines.Count > 0)
        {
            visible.Add(lines[^1]);
        }

        return visible;
    }

    private static List<string> BuildLines(in WhichKeyProps props, int innerWidth)
    {
        WhichKeyUiState state = props.State;
        KeyLegendInput.KeyLegend? legend = props.Legend;
        var lines = new List<string>(
            (legend is not null ? legend.Rows.Count : HelpKeymap.Rows.Count) + 8)
        {
            "Which-key — hotkeys",
            new string('─', Math.Clamp(innerWidth == int.MaxValue ? 48 : innerWidth, 8, 48)),
            "Hotkeys",
        };

        if (legend is not null)
        {
            foreach (KeyLegendInput.KeyLegendRow row in legend.Rows)
            {
                lines.Add($"  {row.Key,-12} {row.Description}");
            }
        }
        else
        {
            foreach (HelpKeymap.Entry hotkey in HelpKeymap.Rows)
            {
                lines.Add($"  {hotkey.Gesture,-12} {hotkey.Description}");
            }
        }

        if (state.Context.HasValue)
        {
            WhichKeyContext value = state.Context.Value;
            bool hasFocus = !string.IsNullOrEmpty(value.FocusedPanelId);
            bool hasOverlay = !string.IsNullOrEmpty(value.ActiveOverlayId);
            if (hasFocus || hasOverlay)
            {
                lines.Add(string.Empty);
                lines.Add("Context");
                if (hasFocus)
                {
                    lines.Add($"  focus   {value.FocusedPanelId}");
                }

                if (hasOverlay)
                {
                    lines.Add($"  overlay {value.ActiveOverlayId}");
                }
            }
        }

        if (state.LeaderBindings.Length > 0)
        {
            lines.Add(string.Empty);
            lines.Add("Leader");
            string? currentGroup = null;
            foreach (LeaderEntry entry in state.LeaderBindings)
            {
                if (!string.Equals(currentGroup, entry.Group, StringComparison.Ordinal))
                {
                    currentGroup = entry.Group;
                    lines.Add($"  {currentGroup}");
                }

                lines.Add($"    ctrl+x {entry.Chord}  {entry.Description}");
            }
        }

        if (state.PendingChord.HasValue)
        {
            lines.Add(string.Empty);
            lines.Add($"  pending ctrl+x {state.PendingChord.Value} …");
        }

        if (legend is null)
        {
            lines.Add(string.Empty);
            lines.Add("Press ? to close.");
        }
        else if (legend.Hint.Length > 0)
        {
            lines.Add(string.Empty);
            lines.Add(legend.Hint);
        }

        if (innerWidth != int.MaxValue)
        {
            for (int i = 0; i < lines.Count; i++)
            {
                lines[i] = UnicodeTruncation.Truncate(lines[i], innerWidth, UnicodeTruncation.Ellipsis);
            }
        }

        return lines;
    }

    private static CellStyle StyleFor(int index, string line)
    {
        if (index == 0)
        {
            return PanelChrome.TitleStyle;
        }

        if (line is "Hotkeys" or "Context" or "Leader")
        {
            return new CellStyle(ChatPalette.Text, attrs: StyleAttr.Bold);
        }

        if (line.Length == 0 || line[0] == '─')
        {
            return ChatPalette.Dim;
        }

        return new CellStyle(ChatPalette.Text);
    }
}
