using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.App.Panels;
using Harbor.Ui.App.State;
using Harbor.Ui.Framework.State;
using Harbor.Ui.Framework.Panels;
namespace Harbor.Tui.CellForge.Panels;

/// <summary>
///     Cell-native terminal panel: shows the scrollback of the live floating
///     terminal session when the host provides one, and an explicit idle state
///     otherwise. The provider never opens an OS process by itself; j/k/PgUp/PgDn
///     scroll the mirrored scrollback and End returns to the live tail.
/// </summary>
public sealed class CellForgeTerminalPanel : CellForgePanelBase
{
    private readonly Func<FloatingTerminalSession?>? _session;
    private readonly object _gate = new();
    private int _scroll;

    /// <summary>Create an idle terminal panel.</summary>
    public CellForgeTerminalPanel()
    {
    }

    /// <summary>Create a terminal panel with a live-session accessor.</summary>
    public CellForgeTerminalPanel(Func<FloatingTerminalSession?> session)
    {
        _session = session;
    }

    /// <inheritdoc />
    public override string Id => "terminal";

    /// <inheritdoc />
    public override string Title => "Terminal";

    /// <inheritdoc />
    public override TuiPanelPlacement DefaultPlacement => TuiPanelPlacement.Bottom;

    /// <inheritdoc />
    public override int DefaultSize => 10;

    private protected override IReadOnlyList<PanelLine> Render(PanelContext ctx)
    {
        Harbor.Abstractions.Extensions.Ensure.NotNull(ctx);
        var rows = new List<PanelLine>(Math.Max(4, ctx.Height))
        {
            PanelView.Section("Terminal"),
        };
        FloatingTerminalSession? session = _session?.Invoke();
        if (session is null || !session.IsAlive)
        {
            rows.Add(PanelView.Rule(ctx.Width));
            rows.Add(PanelView.Hint("No live terminal session."));
            rows.Add(PanelView.Label("Ctrl+X t opens the floating terminal."));
            rows.Add(PanelView.Label("The panel mirrors the pane scrollback while it is attached."));
            return rows;
        }

        IReadOnlyList<string> lines = session.Lines;
        int scroll;
        lock (_gate)
        {
            scroll = _scroll;
        }

        rows.Add(PanelView.Label($"{session.Title} · live · {lines.Count} lines"));
        rows.Add(PanelView.Rule(ctx.Width));
        int maxScroll = Math.Max(0, lines.Count - Math.Max(1, ctx.Height - 4));
        scroll = Math.Clamp(scroll, 0, maxScroll);
        lock (_gate)
        {
            _scroll = scroll;
        }

        bool showBelow = scroll > 0;
        int available = Math.Max(1, ctx.Height - 4 - (showBelow ? 1 : 0));
        int end = Math.Max(0, lines.Count - scroll);
        int start = Math.Max(0, end - available);
        if (showBelow)
        {
            rows.Add(PanelView.Hint($"↓ {scroll} line(s) below"));
        }

        for (int i = start; i < end; i++)
        {
            rows.Add(new PanelLine(lines[i] ?? string.Empty, PanelLineKind.Value));
        }

        string range = lines.Count == 0 ? "empty" : $"{start + 1}-{end} of {lines.Count}";
        rows.Add(PanelView.Hint($"j/k scroll · PgUp/PgDn page · End tail · Ctrl+X t attach · {range}"));
        return rows;
    }

    /// <inheritdoc />
    public override bool OnKey(UiKey key, PanelContext ctx)
    {
        Harbor.Abstractions.Extensions.Ensure.NotNull(ctx);
        if (key.Mods.IsCommandModifier())
        {
            return false;
        }

        FloatingTerminalSession? session = _session?.Invoke();
        if (session is null || !session.IsAlive)
        {
            return false;
        }

        int lines = session.Lines.Count;
        int max = Math.Max(0, lines - Math.Max(1, ctx.Height - 4));
        int page = Math.Max(1, ctx.Height - 5);
        lock (_gate)
        {
            int current = Math.Clamp(_scroll, 0, max);
            int next = current;
            bool moved = true;
            switch (key.Code)
            {
                case UiKeyCode.Up:
                case UiKeyCode.Char when key.Character is 'k' or 'K':
                    next = Math.Min(max, current + 1);
                    break;
                case UiKeyCode.Down:
                case UiKeyCode.Char when key.Character is 'j' or 'J':
                    next = Math.Max(0, current - 1);
                    break;
                case UiKeyCode.PageUp:
                    next = Math.Min(max, current + page);
                    break;
                case UiKeyCode.PageDown:
                    next = Math.Max(0, current - page);
                    break;
                case UiKeyCode.Home:
                    next = max;
                    break;
                case UiKeyCode.End:
                    next = 0;
                    break;
                default:
                    moved = false;
                    break;
            }

            if (!moved)
            {
                return false;
            }

            _scroll = next;
            return true;
        }
    }
}
