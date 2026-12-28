using System.Text;
using Harbor.Tui.CellForge.Layout;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Ui.App.Shell;
using Harbor.Ui.App.Settings;
namespace Harbor.Tui.CellForge.Widgets;

/// <summary>
/// Sidebar leaf (sprint UI-V2 P4): paints <see cref="SideBarView" />
/// into the resolved rect. Minimum width pins the default 42-column context
/// panel on wide terminals; priority 5 makes it collapse first when the
/// terminal is too narrow (auto-show policy lives in <see cref="SideBarLayout" />).
/// </summary>
public sealed class SideBarPanel : Panel
{
    public const string DefaultId = "chat.sidebar";
    public const string ShellSidebarId = "chat.shell.sidebar";
    public const string HeaderId = "chat.shell.header";

    private readonly ShellSidebarLayout _shellLayout = new();
    private readonly ContextSidebarRailComponent _railComponent = new();
    private readonly SideBarComponent _sidebarComponent = new();
    private readonly SideBarSlotTracker _sidebarSlots = new();
    private volatile SideBarState _state = SideBarState.Empty;

    internal int RailLayoutBuildsForTests => _railComponent.LayoutBuilds;

    internal int SidebarLayoutBuildsForTests => _sidebarComponent.LayoutBuilds;

    public SideBarPanel(string id, int minWidth = SideBarLayout.DefaultWidth, int priority = 5)
        : base(id, new Size(minWidth, 1), priority)
    {
    }

    /// <summary>Which chrome surface this leaf paints (legacy context, shell sidebar, rail or header).</summary>
    public ShellSidebarDisplayMode DisplayMode { get; set; } = ShellSidebarDisplayMode.Context;

    /// <summary>W16 shell config used by the shell paint path.</summary>
    public ShellChromeConfig Shell { get; set; } = ShellChromeConfig.None;

    /// <summary>Latest W16 shell sidebar snapshot.</summary>
    public ShellSidebarState ShellState { get; set; } = ShellSidebarState.Empty;

    /// <summary>Latest W16 top strip/header snapshot.</summary>
    public ShellHeaderState HeaderState { get; set; } = ShellHeaderState.Empty;

    /// <summary>Updates the solver minimum while the user drags the divider.</summary>
    public void SetWidthFloor(int minWidth)
    {
        SetMinWidth(SideBarLayout.ClampWidth(minWidth));
    }

    /// <summary>Compact chrome hides the expanded context sidebar below the 120×30 breakpoint.</summary>
    public override int CollapseBelowHeight =>
        DisplayMode == ShellSidebarDisplayMode.Context ? SideBarLayout.AutoShowMinHeight : 0;

    /// <summary>Latest sidebar snapshot — replaced wholesale by the host.</summary>
    public SideBarState State
    {
        get => _state;
        set => _state = value ?? SideBarState.Empty;
    }

    /// <summary>Plugin-contributed slots painted below the built-in sections.</summary>
    public IReadOnlyList<SideBarSlot>? Slots { get; set; }

    /// <summary>
    /// Content area inside the sidebar chrome (ratatui <c>Block::inner</c>):
    /// the left <c>│</c> hairline + 1 padding column, the <c>CONTEXT</c> title
    /// row and the 1-cell right margin stay outside — sections start at
    /// (<c>X+2, Y+1</c>) with width <c>W-3</c> (see <see cref="SideBarView"/>).
    /// </summary>
    public override Rect ContentRect => PanelChrome.Inset(Rect, 2, 1, 1, 0);

    public override void Paint(ScreenBuffer buffer)
    {
        if (Rect.Width <= 0 || Rect.Height <= 0)
        {
            return;
        }

        if (DisplayMode == ShellSidebarDisplayMode.Context)
        {
            SideBarView.Paint(buffer, Rect, State, Slots, _sidebarComponent, _sidebarSlots);
            PaintContextCollapseHandle(buffer);
            return;
        }

        if (DisplayMode == ShellSidebarDisplayMode.ContextRail)
        {
            PaintContextRail(buffer);
            return;
        }

        _shellLayout.Paint(buffer, Rect, DisplayMode, ShellState, HeaderState, Shell);
    }

    private void PaintContextRail(ScreenBuffer buffer)
    {
        if (Rect.X >= buffer.Cols || Rect.Y >= buffer.Rows)
        {
            return;
        }

        CellLayout<ContextSidebarRailAction> layout = _railComponent.Layout(
            ContextSidebarRailView.PropsOf(State, Rect.Height),
            Rect.Width);
        layout.Paint(buffer, Rect);
    }

    private void PaintContextCollapseHandle(ScreenBuffer buffer)
    {
        if (Rect.Width < 12 || Rect.Height <= 0 || Rect.Y >= buffer.Rows)
        {
            return;
        }

        int x = Rect.Right - 2;
        if (x >= Rect.X && x < buffer.Cols)
        {
            buffer.SetRune(x, Rect.Y, new Rune('›'), new CellStyle(ChatPalette.Accent, ChatPalette.Panel, StyleAttr.Bold));
        }
    }

    /// <summary>True when (col, row) lands on the context collapse handle.</summary>
    public static bool TryHitContextCollapseHandle(Rect rect, int col, int row) =>
        rect.Width >= 3
        && rect.Height > 0
        && row == rect.Y
        && col >= rect.Right - 2
        && col < rect.Right;

    /// <summary>True when (col, row) lands on the collapsed context rail expand handle.</summary>
    public static bool TryHitContextRailExpandHandle(Rect rect, int col, int row) =>
        ContextSidebarRailView.TryHitExpandHandle(rect, col, row);

    /// <summary>True when (col, row) lands on the sidebar header/title row.</summary>
    public bool TryHitHeader(int col, int row) => SideBarView.TryHitHeader(Rect, col, row);

    /// <summary>Hit-tests the shell sidebar/rail/header using this panel's cached paint plan.</summary>
    public ShellSidebarHit HitTestShell(int col, int row, bool showHints, SidebarSide side) =>
        _shellLayout.HitTest(Rect, DisplayMode, ShellState, col, row, showHints, side);

    /// <summary>Hit-tests the shell top strip/header using this panel's cached segment plan.</summary>
    public ShellSidebarHit HitTestShellHeader(int col, int row) =>
        _shellLayout.HitTestHeader(Rect, HeaderState, col, row);
}
