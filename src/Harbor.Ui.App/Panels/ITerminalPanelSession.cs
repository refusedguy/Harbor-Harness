namespace Harbor.Ui.App.Panels;

/// <summary>
///     Renderer-neutral terminal panel session view: the scrollback mirror the
///     terminal panel shows while a host terminal pane is attached. The TUI
///     adapter implements this over its live terminal session; the pane
///     launcher itself stays in infrastructure.
/// </summary>
public interface ITerminalPanelSession
{
    /// <summary>Display title for the pane header.</summary>
    public string Title { get; }

    /// <summary>False once the pane has been closed; a closed session is never re-attached.</summary>
    public bool IsAlive { get; }

    /// <summary>Rendered scrollback (oldest first).</summary>
    public IReadOnlyList<string> Lines { get; }
}
