using Harbor.Tui.CellForge.Layout;
using Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Widgets;

/// <summary>Action chosen from the session-tab context menu.</summary>
public enum TabContextAction : byte
{
    /// <summary>Close the tab that opened the menu.</summary>
    Close = 0,

    /// <summary>Close every other tab, keeping pinned tabs.</summary>
    CloseOthers = 1,

    /// <summary>Close every open tab, including pinned tabs.</summary>
    CloseAll = 2,
}

/// <summary>
/// Compact right-click menu for a session tab (top strip, sidebar row, or
/// legacy tab strip). It owns only menu state and paint; the host performs the
/// chosen tab transition and recovers when the last tab closes.
/// </summary>
public sealed class TabContextMenu
{
    /// <summary>Fixed menu width in columns.</summary>
    public const int MenuWidth = 18;

    /// <summary>Fixed menu height in rows (border plus three actions).</summary>
    public const int MenuHeight = 5;

    private readonly TabContextMenuComponent _component = new();
    private int _anchorCol;
    private int _anchorRow;

    internal int LayoutBuildsForTests => _component.LayoutBuilds;

    /// <summary>True while the menu is shown.</summary>
    public bool Visible { get; private set; }

    /// <summary>Session id the menu actions target.</summary>
    public string TargetSessionId { get; private set; } = string.Empty;

    /// <summary>Highlighted action index.</summary>
    public int SelectedIndex { get; private set; }

    /// <summary>Opens the menu anchored at the click cell.</summary>
    public void Show(string sessionId, int anchorCol, int anchorRow)
    {
        TargetSessionId = sessionId ?? string.Empty;
        _anchorCol = anchorCol;
        _anchorRow = anchorRow;
        SelectedIndex = 0;
        Visible = true;
    }

    /// <summary>Dismisses the menu.</summary>
    public void Hide()
    {
        Visible = false;
        SelectedIndex = 0;
    }

    /// <summary>Menu box clamped inside <paramref name="viewport"/>.</summary>
    public Rect ComputeBox(Rect viewport)
    {
        if (viewport.Width <= 0 || viewport.Height <= 0)
        {
            return default;
        }

        int width = Math.Min(MenuWidth, viewport.Width);
        int height = Math.Min(MenuHeight, viewport.Height);
        int maxX = viewport.X + Math.Max(0, viewport.Width - width);
        int maxY = viewport.Y + Math.Max(0, viewport.Height - height);
        int x = Math.Clamp(_anchorCol, viewport.X, maxX);
        int y = _anchorRow + 1;
        if (y + height > viewport.Bottom)
        {
            y = _anchorRow - height;
        }

        y = Math.Clamp(y, viewport.Y, maxY);
        return new Rect(x, y, width, height);
    }

    /// <summary>Paints the menu over <paramref name="viewport"/> when visible.</summary>
    public void Paint(ScreenBuffer buffer, Rect viewport)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        if (!Visible)
        {
            return;
        }

        Rect box = ComputeBox(viewport);
        if (box.Width <= 0 || box.Height <= 0 || box.X >= buffer.Cols || box.Y >= buffer.Rows)
        {
            return;
        }

        PanelChrome.PaintBorderBox(buffer, box);
        CellLayout<TabContextMenuRowAction> layout = _component.Layout(
            new TabContextMenuProps(SelectedIndex, box.Height),
            box.Width);
        layout.Paint(buffer, box);
    }

    /// <summary>Routes one key while the menu owns focus; returns a chosen action or null.</summary>
    public TabContextAction? HandleKey(in KeyEvent key)
    {
        if (!Visible || !TabContextMenuComponent.TryRoute(in key, out TabContextMenuCommand command))
        {
            return null;
        }

        int count = TabContextMenuComponent.RowLabels.Length;
        switch (command)
        {
            case TabContextMenuCommand.Dismiss:
                Hide();
                return null;
            case TabContextMenuCommand.Previous:
                SelectedIndex = (SelectedIndex + count - 1) % count;
                return null;
            case TabContextMenuCommand.Next:
                SelectedIndex = (SelectedIndex + 1) % count;
                return null;
            case TabContextMenuCommand.Activate:
                var action = (TabContextAction)SelectedIndex;
                Hide();
                return action;
            default:
                return null;
        }
    }

    /// <summary>
    /// Handles a mouse press while the menu is open and dismisses it. A press on
    /// an action row returns that action; a border or outside press returns null.
    /// </summary>
    public TabContextAction? HandleMousePress(int column, int row, Rect viewport)
    {
        if (!Visible)
        {
            return null;
        }

        Rect box = ComputeBox(viewport);
        TabContextAction? action = null;
        if (box.Width > 0 && box.Height > 0)
        {
            CellLayout<TabContextMenuRowAction> layout = _component.Layout(
                new TabContextMenuProps(SelectedIndex, box.Height),
                box.Width);
            if (layout.TryHit(column - box.X, row - box.Y, out TabContextMenuRowAction hit))
            {
                action = hit switch
                {
                    TabContextMenuRowAction.Close => TabContextAction.Close,
                    TabContextMenuRowAction.CloseOthers => TabContextAction.CloseOthers,
                    TabContextMenuRowAction.CloseAll => TabContextAction.CloseAll,
                    _ => null,
                };
            }
        }

        Hide();
        return action;
    }
}

/// <summary>Modal overlay seat for <see cref="TabContextMenu"/>.</summary>
public sealed class TabContextMenuLayer : OverlayLayerBase<TabContextMenu>
{
    /// <summary>Stable layer id.</summary>
    public const string LayerId = "tab-context-menu";

    /// <summary>Wraps a tab context menu.</summary>
    public TabContextMenuLayer(TabContextMenu menu)
        : base(menu, LayerId, opaque: true, hitTransparent: false, isModal: true)
    {
    }

    /// <inheritdoc />
    public override bool OnKey(in KeyEvent key) => Overlay.Visible;

    /// <inheritdoc />
    protected override Rect ComputeBoundsCore(Rect viewport) => Overlay.ComputeBox(viewport);

    /// <inheritdoc />
    protected override bool IsShownCore => Overlay.Visible;

    /// <inheritdoc />
    protected override void PaintCore(ScreenBuffer buffer, Rect box) => Overlay.Paint(buffer, Viewport);
}
