using Harbor.App.Cli.Repl.Commands;
using Harbor.Tui.CellForge.Input;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.Rendering;
using Rect = Harbor.Ui.Framework.Rendering.Rect;
using ScreenBuffer = Harbor.Ui.Framework.Rendering.ScreenBuffer;

namespace Harbor.App.Cli.Repl;

/// <summary>
///     Owns mouse click routing for the CellForge REPL: press/release/click,
///     drag and wheel dispatch, modal mouse barriers, tab hover updates, and
///     hit resolution for the sidebar headers, tab strip, context sidebar
///     handles, context segments and timeline file links.
///     <see cref="ReplInputLoop" /> only forwards mouse events here.
/// </summary>
internal sealed class ReplClickRouter(CellForgeReplRunner host)
{
    /// <summary>Wheel tick ≈ three rows (xterm convention).</summary>
    private const int WheelScrollLines = 3;

    private enum SidebarHeader
    {
        None,
        Sessions,
        Model,
        Directory,
    }

    internal async Task HandleMouseAsync(MouseEvent mouse, CancellationToken ct)
    {
        switch (mouse.Type)
        {
            case MouseEventType.Press:
                await HandlePressAsync(mouse, ct).ConfigureAwait(false);
                break;

            case MouseEventType.Click:
                await HandleClickAsync(mouse, ct).ConfigureAwait(false);
                break;

            case MouseEventType.Drag when mouse.Button == MouseButton.Left:
                await HandleDragAsync(mouse, ct).ConfigureAwait(false);
                break;

            case MouseEventType.Release when mouse.Button == MouseButton.Left:
                await HandleReleaseAsync(mouse, ct).ConfigureAwait(false);
                break;

            case MouseEventType.WheelUp:
                HandleWheelUp();
                break;

            case MouseEventType.WheelDown:
                HandleWheelDown();
                break;
        }
    }

    private async Task HandlePressAsync(MouseEvent mouse, CancellationToken ct)
    {
        if (host.Tabs.ContextMenu.Visible)
        {
            TabContextAction? tabAction = host.Tabs.ContextMenu.HandleMousePress(
                mouse.Column,
                mouse.Row,
                FullViewport());
            if (tabAction is { } chosen)
            {
                host.Tabs.ExecuteContextAction(chosen);
            }
            else
            {
                host._wake.Writer.TryWrite(null);
            }

            return;
        }

        // Markup barrier (issue #400): ReplAnnotateController captures
        // place/select clicks through the store; nothing reaches gates,
        // cards, selection or the sidebar.
        if (host.Annotate.TryCaptureMouse(mouse))
        {
            return;
        }

        if (host.ModelPicker.Visible)
        {
            if (mouse.Button == MouseButton.Left
                && host.ModelPicker.TryHandleMouse(mouse.Column, mouse.Row))
            {
                host._wake.Writer.TryWrite(null);
            }

            return;
        }

        if (host.ProviderAuth.Visible)
        {
            if (mouse.Button == MouseButton.Left
                && await host.ProviderAuth.TryHandleMouseAsync(mouse.Column, mouse.Row, ct).ConfigureAwait(false))
            {
                host._wake.Writer.TryWrite(null);
            }

            return;
        }

        if (host.SettingsFlow.Window.Visible)
        {
            if (mouse.Button == MouseButton.Left
                && host.SettingsFlow.Window.TryHandleMouse(mouse.Column, mouse.Row))
            {
                host._wake.Writer.TryWrite(null);
            }

            return;
        }

        if (host.SessionPicker.Visible)
        {
            if (mouse.Button == MouseButton.Left
                && host.SessionPicker.TryHandleMouse(mouse.Column, mouse.Row))
            {
                host._wake.Writer.TryWrite(null);
            }

            return;
        }

        if (host.ContextBreakdown.Visible)
        {
            host.CloseContextBreakdown();
            return;
        }

        // Modal barrier: while any overlay is up, clicks outside it are
        // an explicit no-op and never reach approvals, cards, selection
        // or the sidebar beneath.
        if (HasModalBarrierForMouse())
        {
            return;
        }

        if (mouse.Button == MouseButton.Right
            && host.Tabs.TryOpenContextMenu(mouse))
        {
            host._selection.Clear();
            host._wake.Writer.TryWrite(null);
            return;
        }

        if (mouse.Button == MouseButton.Left
            && host.Resize.TryBegin(mouse))
        {
            host._selection.Clear();
            host._wake.Writer.TryWrite(null);
            return;
        }

        if (mouse.Button == MouseButton.Left
            && host.TryHandleMascotClick(mouse.Column, mouse.Row))
        {
            host._selection.Clear();
            host._wake.Writer.TryWrite(null);
            return;
        }

        if (mouse.Button == MouseButton.Left
            && host.Panels.TryHandlePanelChromeClick(mouse.Column, mouse.Row))
        {
            host._selection.Clear();
            host._wake.Writer.TryWrite(null);
            return;
        }

        if (mouse.Button == MouseButton.Left
            && await TryHandleShellClickAsync(mouse, ct).ConfigureAwait(false))
        {
            host._selection.Clear();
            host._wake.Writer.TryWrite(null);
            return;
        }

        if (mouse.Button == MouseButton.Left
            && TryHandleContextSidebarChromeClick(mouse))
        {
            host._selection.Clear();
            host._wake.Writer.TryWrite(null);
            return;
        }

        if (mouse.Button == MouseButton.Left
            && TryHandleContextClick(mouse))
        {
            host._selection.Clear();
            return;
        }

        if (host.Screen.Shell.SupportsShell
            && (host.Panels.ShellPanelFocused || host.ShellSidebarFocused || host.ShellSearchFocused))
        {
            host.ReturnFocusToComposer();
        }

        if (mouse.Button == MouseButton.Left
            && await TryHandleFileLinkClickAsync(mouse, ct).ConfigureAwait(false))
        {
            host._selection.Clear();
            return;
        }

        UpdateTabHover(mouse);

        // Click-to-decide: pending approval gates get first claim on a
        // left press; otherwise a press anchors a copy-on-select
        // selection (P6.4) — a plain click selects nothing on release.
        if (host.Bridge.TryRouteApprovalClick(mouse))
        {
            host._selection.Clear();
        }
        else if (host.Bridge.TryRouteSubAgentCardClick(mouse))
        {
            host._selection.Clear();
            host._wake.Writer.TryWrite(null);
        }
        else if (host.Bridge.TryRouteToolCardClick(mouse))
        {
            host._selection.Clear();
            host._wake.Writer.TryWrite(null);
        }
        else if (await host.Annotate.TryHandleCodeCopyClickAsync(mouse, ct).ConfigureAwait(false))
        {
            // ReplAnnotateController wrote the clipboard sequence, cleared
            // the selection and woke the frame.
        }
        else if (await TryHandleTabStripPressAsync(mouse, ct).ConfigureAwait(false))
        {
            host._selection.Clear();
            host._wake.Writer.TryWrite(null);
        }
        else if (mouse.Button == MouseButton.Left
                 && await TryHandleSidebarHeaderClickAsync(mouse.Column, mouse.Row, ct).ConfigureAwait(false))
        {
            host._selection.Clear();
            host._wake.Writer.TryWrite(null);
        }
        else if (host._selection.OnPress(mouse.Column, mouse.Row, mouse.Button))
        {
            host._wake.Writer.TryWrite(null);
        }
        else
        {
            host._selection.Clear();
        }
    }

    private async Task HandleClickAsync(MouseEvent mouse, CancellationToken ct)
    {
        // SGR terminals emit a clean click as Press followed by Click
        // (button release without motion). Actions claim Press; Click is
        // the release half and must never repeat a toggle or activation.
        if (host.Annotate.TryCaptureMouse(mouse))
        {
            return;
        }

        if (HasModalBarrierForMouse())
        {
            return;
        }

        if (host.Resize.IsResizing)
        {
            host.Resize.Finish();
            return;
        }

        host.Screen.Tabs?.ClearHover();
        await host.Annotate.FinishSelectionAsync(mouse.Column, mouse.Row, ct).ConfigureAwait(false);
    }

    private async Task HandleDragAsync(MouseEvent mouse, CancellationToken ct)
    {
        // Markup drag (issue #400): ReplAnnotateController stretches the draft
        // or moves the pressed annotation; the copy-on-select path starves.
        if (host.Annotate.TryCaptureMouse(mouse))
        {
            return;
        }

        if (HasModalBarrierForMouse())
        {
            return;
        }

        if (host.Resize.IsResizing)
        {
            host.Resize.Update(mouse);
            host._wake.Writer.TryWrite(null);
            return;
        }

        host._selection.OnDrag(mouse.Column, mouse.Row);
        host._wake.Writer.TryWrite(null); // repaint the growing highlight
    }

    private async Task HandleReleaseAsync(MouseEvent mouse, CancellationToken ct)
    {
        // Markup release (issue #400): ReplAnnotateController commits the
        // draft as a new primitive. No selection, no clipboard.
        if (host.Annotate.TryCaptureMouse(mouse))
        {
            return;
        }

        if (HasModalBarrierForMouse())
        {
            return;
        }

        if (host.Resize.IsResizing)
        {
            host.Resize.Finish();
            return;
        }

        host.Screen.Tabs?.ClearHover();
        await host.Annotate.FinishSelectionAsync(mouse.Column, mouse.Row, ct).ConfigureAwait(false);
    }

    private void HandleWheelUp()
    {
        // Swallowed while the markup overlay is up: the feed beneath
        // must not scroll out from under the wireframe.
        if (host.Annotate.MarkupOpen)
        {
            return;
        }

        if (HasModalBarrierForMouse())
        {
            return;
        }

        // Store-owned scroll (epic C): one line message per row; the
        // frame's ApplyStoreState mirrors the offset into the timeline.
        for (int i = 0; i < WheelScrollLines; i++)
        {
            _ = host._replStore.Dispatch(VirtualizedChatTimeline.LineUpMsg());
        }
    }

    private void HandleWheelDown()
    {
        if (host.Annotate.MarkupOpen)
        {
            return;
        }

        if (HasModalBarrierForMouse())
        {
            return;
        }

        for (int i = 0; i < WheelScrollLines; i++)
        {
            _ = host._replStore.Dispatch(VirtualizedChatTimeline.LineDownMsg());
        }
    }

    /// <summary>
    ///     Hit-test the sidebar's painted section headers by scanning the last
    ///     frame's paint buffer, so the click targets follow the widget layout
    ///     even when sections are added or resized.
    /// </summary>
    private SidebarHeader HitSidebarHeader(int col, int row)
    {
        if (host.Screen.Sidebar is not { } sidebar)
        {
            return SidebarHeader.None;
        }

        Rect rect = sidebar.Rect;
        if (rect.Width <= 0 || rect.Height <= 0 || !rect.Contains(col, row))
        {
            return SidebarHeader.None;
        }

        ScreenBuffer buffer = host.ScreenSession.PaintBuffer;
        if (RowHasText(buffer, row, rect.X + 2, rect.Right, "● SESSION"))
        {
            return SidebarHeader.Sessions;
        }

        if (RowHasText(buffer, row, rect.X + 2, rect.Right, "● MODEL"))
        {
            return SidebarHeader.Model;
        }

        if (RowHasText(buffer, row, rect.X + 2, rect.Right, "● DIRECTORY"))
        {
            return SidebarHeader.Directory;
        }

        return SidebarHeader.None;
    }

    private async Task<bool> TryHandleShellClickAsync(MouseEvent mouse, CancellationToken ct)
    {
        if (!host.Screen.Shell.SupportsShell)
        {
            return false;
        }

        if (host.Screen.Header is { IsVisible: true } header
            && header.Rect.Width > 0
            && header.Rect.Contains(mouse.Column, mouse.Row))
        {
            ShellSidebarHit hit = ShellSidebarView.HitTestHeader(header.Rect, header.HeaderState, mouse.Column, mouse.Row);
            if (hit.Zone != ShellSidebarZone.None)
            {
                _ = await host.ActivateShellChromeHitAsync(hit, ct).ConfigureAwait(false);
            }

            return true;
        }

        if (host.Screen.ShellSidebar is { IsVisible: true } sidebar
            && sidebar.Rect.Width > 0
            && sidebar.Rect.Contains(mouse.Column, mouse.Row))
        {
            ShellSidebarHit hit = ShellSidebarView.HitTest(
                sidebar.Rect,
                sidebar.DisplayMode,
                sidebar.ShellState,
                mouse.Column,
                mouse.Row,
                host.Screen.Shell.Config.ShowHints,
                host.Screen.Shell.Config.Side);
            if (hit.Zone != ShellSidebarZone.SessionClose)
            {
                host.FocusShellSidebar();
                if (hit.NavIndex >= 0)
                {
                    host.SetShellSidebarSelection(hit.NavIndex);
                }
            }

            if (hit.Zone != ShellSidebarZone.None)
            {
                _ = await host.ActivateShellChromeHitAsync(hit, ct).ConfigureAwait(false);
            }

            return true;
        }

        return false;
    }

    /// <summary>
    /// Handles the collapsed context rail click (expand) and the expanded
    /// context sidebar title-row collapse handle. Other clicks fall through to
    /// the context section headers / ctx segment routing.
    /// </summary>
    private bool TryHandleContextSidebarChromeClick(in MouseEvent mouse)
    {
        if (!host.Screen.Shell.SupportsShell
            || host.Screen.Sidebar is not { IsVisible: true } sidebar)
        {
            return false;
        }

        Rect rect = sidebar.Rect;
        if (rect.Width <= 0 || rect.Height <= 0 || !rect.Contains(mouse.Column, mouse.Row))
        {
            return false;
        }

        if (sidebar.DisplayMode == ShellSidebarDisplayMode.ContextRail)
        {
            if (SideBarPanel.TryHitContextRailExpandHandle(rect, mouse.Column, mouse.Row))
            {
                host.ToggleContextSidebar();
                return true;
            }

            return false;
        }

        if (SideBarPanel.TryHitContextCollapseHandle(rect, mouse.Column, mouse.Row))
        {
            host.ToggleContextSidebar();
            return true;
        }

        return false;
    }

    private async Task<bool> TryHandleSidebarHeaderClickAsync(int col, int row, CancellationToken ct)
    {
        switch (HitSidebarHeader(col, row))
        {
            case SidebarHeader.Model:
                await new ModelCommand()
                    .ExecuteAsync(new ReplCommandContext(host, "model"), ct)
                    .ConfigureAwait(false);
                return true;
            case SidebarHeader.Sessions:
            case SidebarHeader.Directory:
                await SessionsCommand.ShowSwitchListAsync(host, ct).ConfigureAwait(false);
                return true;
            default:
                return false;
        }
    }

    private static bool RowHasText(ScreenBuffer buffer, int row, int startX, int endX, string text)
    {
        int lastStart = endX - text.Length;
        for (int x = startX; x <= lastStart; x++)
        {
            bool match = true;
            for (int i = 0; i < text.Length; i++)
            {
                if (buffer.Get(x + i, row).Rune != text[i])
                {
                    match = false;
                    break;
                }
            }

            if (match)
            {
                return true;
            }
        }

        return false;
    }

    private async Task<bool> TryHandleTabStripPressAsync(MouseEvent mouse, CancellationToken ct)
    {
        SessionTabStripPanel? tabs = host.Screen.Tabs;
        if (tabs is null)
        {
            return false;
        }

        Rect rect = tabs.Rect;
        if (rect.Width <= 0 || rect.Height <= 0 || !rect.Contains(mouse.Column, mouse.Row))
        {
            return false;
        }

        int localX = mouse.Column - rect.X;
        if (mouse.Button == MouseButton.Middle)
        {
            return tabs.CloseAt(localX);
        }

        if (mouse.Button != MouseButton.Left)
        {
            return false;
        }

        int hit = tabs.HitTest(localX);
        int rune = host.ScreenSession.PaintBuffer.Get(mouse.Column, mouse.Row).Rune;
        if (hit >= 0 && rune == '×')
        {
            return tabs.CloseAt(localX);
        }

        if (hit < 0 && rune == '+' && !IsOverflowCount(mouse.Column + 1, mouse.Row, rect))
        {
            await new NewSessionCommand()
                .ExecuteAsync(new ReplCommandContext(host, "new"), ct)
                .ConfigureAwait(false);
            return true;
        }

        return tabs.ActivateAt(localX);
    }

    private bool IsOverflowCount(int col, int row, Rect rect)
    {
        if (col >= rect.Right)
        {
            return false;
        }

        int next = host.ScreenSession.PaintBuffer.Get(col, row).Rune;
        return next >= '0' && next <= '9';
    }

    /// <summary>
    /// Opens the context breakdown when the click lands on a painted
    /// <c>ctx NN%</c> segment in the status footer or sidebar.
    /// </summary>
    private bool TryHandleContextClick(in MouseEvent mouse)
    {
        ScreenBuffer buffer = host.ScreenSession.PaintBuffer;
        if (TryFindContextSegment(buffer, host.Screen.Status.Rect, mouse.Column, mouse.Row)
            || (host.Screen.Sidebar is { } sidebar
                && TryFindContextSegment(buffer, sidebar.Rect, mouse.Column, mouse.Row)))
        {
            host.OpenContextBreakdown();
            return true;
        }

        return false;
    }

    private async Task<bool> TryHandleFileLinkClickAsync(MouseEvent mouse, CancellationToken ct)
    {
        if (!host.Screen.Timeline.Rect.Contains(mouse.Column, mouse.Row)
            || !FileLineLinker.TryTargetAt(
                host.ScreenSession.PaintBuffer,
                mouse.Column,
                mouse.Row,
                host.SessionModel.Directory,
                out string path,
                out int line))
        {
            return false;
        }

        await host.OpenFileInEditorAsync(path, line, ct).ConfigureAwait(false);
        return true;
    }

    private static bool TryFindContextSegment(ScreenBuffer buffer, Rect rect, int col, int row)
    {
        if (rect.Width <= 0 || rect.Height <= 0
            || row < rect.Y || row >= rect.Bottom
            || col < rect.X || col >= rect.Right)
        {
            return false;
        }

        return TryFindContextSegmentOnRow(buffer, rect.X, rect.Right, row, col);
    }

    private static bool TryFindContextSegmentOnRow(ScreenBuffer buffer, int startX, int endX, int row, int col)
    {
        if (col < startX || col >= endX)
        {
            return false;
        }

        int tokenStart = -1;
        int tokenEnd = -1;
        for (int x = startX; x + 4 <= endX; x++)
        {
            if (buffer.Get(x, row).Rune != 'c'
                || buffer.Get(x + 1, row).Rune != 't'
                || buffer.Get(x + 2, row).Rune != 'x'
                || buffer.Get(x + 3, row).Rune != ' ')
            {
                continue;
            }

            int end = x + 4;
            int digits = 0;
            while (end < endX && buffer.Get(end, row).Rune is >= '0' and <= '9')
            {
                end++;
                digits++;
            }

            if (digits > 0 && end < endX && buffer.Get(end, row).Rune == '%')
            {
                end++;
                tokenStart = x;
                tokenEnd = end;
                break;
            }
        }

        return tokenStart >= 0 && col >= tokenStart && col < tokenEnd;
    }

    /// <summary>Fullscreen viewport the markup overlay maps mouse cells through.</summary>
    private Rect FullViewport() => new(0, 0, host.ScreenSession.CurrentCols, host.ScreenSession.CurrentRows);

    private void UpdateTabHover(in MouseEvent mouse)
    {
        SessionTabStripPanel? tabs = host.Screen.Tabs;
        if (tabs is null)
        {
            return;
        }

        Rect rect = tabs.Rect;
        if (rect.Width > 0 && rect.Height > 0 && rect.Contains(mouse.Column, mouse.Row))
        {
            _ = tabs.HoverAt(mouse.Column - rect.X);
        }
        else
        {
            tabs.ClearHover();
        }
    }

    /// <summary>
    /// True while any overlay barrier is up, so pointer input in the mouse
    /// branches is an explicit no-op instead of reaching panels beneath.
    /// </summary>
    private bool HasModalBarrierForMouse() =>
        host.FloatingTerminal.IsAttached
        || host.Sheet.IsOpen
        || host.Annotate.MarkupOpen
        || host.Images.Visible
        || host.Onboarding.Active
        || host._palette.Visible
        || host.Screen.SetupChecklist.Visible
        || host.Screen.Dialog.Visible
        || host.SettingsFlow.Window.Visible
        || host.ModelPicker.Visible
        || host.ProviderAuth.Visible
        || host.SessionPicker.Visible
        || host.IsQueuedDockOpen
        || host.ContextBreakdown.Visible
        || host.FilePicker.Visible
        || host.Tabs.ContextMenu.Visible;
}
