using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.Panels;
using Harbor.Ui.Framework.Projection;

namespace Harbor.Tui.CellForge.Panels;

/// <summary>
///     Cell-native terminal panel: shows the scrollback of the live floating
///     terminal session when the host provides one, and an explicit idle state
///     otherwise. The provider never opens an OS process by itself.
/// </summary>
public sealed class CellForgeTerminalPanel : CellForgePanelBase
{
    private readonly Func<FloatingTerminalSession?>? _session;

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

    /// <inheritdoc />
    public override object? Build(PanelContext ctx)
    {
        Harbor.Abstractions.Extensions.Ensure.NotNull(ctx);
        var session = _session?.Invoke();
        var rows = new List<string>(Math.Max(4, ctx.Height));
        rows.Add("Terminal");
        rows.Add(PanelText.Separator);

        if (session is null || !session.IsAlive)
        {
            rows.Add("No live terminal session.");
            rows.Add("Ctrl+X t opens the floating terminal.");
            return PanelText.Clip(rows, ctx.Width, ctx.Height);
        }

        IReadOnlyList<string> lines = session.Lines;
        int available = Math.Max(0, ctx.Height - rows.Count);
        int start = Math.Max(0, lines.Count - available);
        for (int i = start; i < lines.Count; i++)
        {
            rows.Add(lines[i] ?? string.Empty);
        }

        return PanelText.Clip(rows, ctx.Width, ctx.Height);
    }
}
