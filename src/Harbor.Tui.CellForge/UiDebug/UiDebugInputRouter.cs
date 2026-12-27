using System.Globalization;
using System.Text;
using Harbor.Tui.CellForge.Generic.Widgets;
using Harbor.Tui.CellForge.Input;
using Harbor.Tui.CellForge.Panels;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Streaming;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.Rendering;
using Harbor.Ui.Framework.Rendering.Input;
using Harbor.Ui.Framework.Rendering.Widgets;
using Harbor.Ui.Framework.State;

using System.Diagnostics;
using System.Text.Json;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.DesignSystem;
using Harbor.Tui.CellForge.Brand;
using Harbor.Tui.CellForge.Mascot;
using Harbor.Tui.CellForge.Raster;
using Harbor.Tui.CellForge.Raster.Welcome;
using Harbor.Tui.CellForge.Welcome;
using Harbor.Ui.Framework.Panels;
using Harbor.Ui.Framework.Services;
using EngineCells = Harbor.Tui.CellForge.Rendering;
namespace Harbor.Tui.CellForge.UiDebug;

/// <summary>Routes scripted and mouse input into the headless debug host widgets.</summary>
internal sealed class UiDebugInputRouter
{
    private readonly UiDebugHost _host;
    private readonly UiDebugCopyTracker _copy;

    public UiDebugInputRouter(UiDebugHost host, UiDebugCopyTracker copy)
    {
        _host = host;
        _copy = copy;
    }

    public void HandleKey(KeyEvent key)
    {
        // The live host routes modal overlay keys directly (ReplInputLoop);
        // OverlayStack.RouteKey is the dead plane this host does not call.
        if (_host.ProviderAuth.Visible)
        {
            _ = _host.ProviderAuth.HandleKey(key);
            if (_host.ProviderAuth.StateMachine.TakePendingSave() is { } save)
            {
                _host.ProviderAuth.StateMachine.CompleteSave(save.ProviderId, save.Key);
            }

            if (_host.ProviderAuth.StateMachine.TakePendingRemove() is { } remove)
            {
                _host.ProviderAuth.StateMachine.CompleteRemove(remove.ProviderId);
            }

            return;
        }

        if (_host.SettingsWindow.Visible)
        {
            _ = _host.SettingsWindow.HandleKey(key);
            return;
        }

        if (_host.ModelPicker.Visible)
        {
            _ = _host.ModelPicker.HandleKey(key);
            return;
        }

        if (_host.SessionPicker.Visible)
        {
            _ = _host.SessionPicker.HandleKey(key);
            return;
        }

        if (_host.ContextBreakdown.Visible)
        {
            _ = _host.ContextBreakdown.HandleKey(key);
            return;
        }

        if (_host.FilePicker.Visible)
        {
            _ = _host.FilePicker.HandleKey(key);
            return;
        }

        if (_host.Palette.Model.Visible)
        {
            _ = _host.Palette.HandleKey(key);
            return;
        }

        if (_host.Screen.Dialog.Visible)
        {
            _ = _host.Screen.Dialog.HandleKey(key);
            return;
        }

        if (_host.Screen.ImageViewer.Visible)
        {
            _ = _host.Screen.ImageViewer.HandleKey(key);
            return;
        }

        if (_host.Screen.Sheet.IsOpen)
        {
            _ = _host.Screen.Sheet.HandleKey(key);
            return;
        }

        if (_host.Screen.Markup.Visible)
        {
            _ = _host.Screen.Markup.HandleKey(key);
            return;
        }

        if (_host.Screen.Tree.Overlays.HasModalBarrier)
        {
            return;
        }

        if (_host.AttachedSubAgentCard is { } subAgentCard
            && KeyEventMapper.TryMap(key, out UiKeyDto subDto)
            && subAgentCard.HandleKey(KeyEventAdapter.ToUiKey(subDto)))
        {
            return;
        }

        if (!string.IsNullOrEmpty(_host.Store.State.Ui.FocusedPanelId)
            && KeyEventMapper.TryMap(key, out UiKeyDto panelDto)
            && ChatScreenPanelDock.RoutePanelKey(
                _host.Panels.Registry,
                _host.Store.State,
                KeyEventAdapter.ToUiKey(panelDto),
                _host.PanelServices,
                _host.Cols,
                _host.Rows,
                _host.Screen.Shell.SupportsShell ? _host.Screen.Shell.Config : null))
        {
            return;
        }

        if (_host.Screen.Tabs is { } tabs && (key.Modifiers & KeyModifiers.Ctrl) != 0)
        {
            if (key.Key == KeyCode.Tab)
            {
                if ((key.Modifiers & KeyModifiers.Shift) != 0)
                {
                    _ = tabs.Previous();
                }
                else
                {
                    _ = tabs.Next();
                }

                return;
            }

            if (key.Key == KeyCode.Char
                && key.Character.Value >= '1'
                && key.Character.Value <= '9')
            {
                _ = tabs.ActivateSlot(key.Character.Value - '0');
                return;
            }
        }

        if (_host.Bridge.TryRouteApprovalKey(key))
        {
            return;
        }

        if (_host.Composer.Buffer.IsEmpty && _host.Bridge.TryRouteToolCardKey(key))
        {
            return;
        }

        ComposerAction action = _host.Composer.HandleKey(key);
        if (action == ComposerAction.Submitted
            && string.Equals(_host.Composer.Buffer.SnapshotText().Trim(), "/settings", StringComparison.Ordinal))
        {
            _host.Composer.Buffer.Clear();
            _host.SettingsWindow.Open();
        }
    }

    public void SendText(string text)
    {
        if (text.Length == 0)
        {
            return;
        }

        foreach (Rune rune in text.EnumerateRunes())
        {
            HandleKey(KeyEvent.Char(rune));
        }
    }

    public void RouteMouse(UiDebugStep step)
    {
        Input.MouseEventType type = UiDebugStepParser.ParseMouseType(step.Type);
        Input.MouseButton button = UiDebugStepParser.ParseMouseButton(step.Button);
        int x = step.X ?? 0;
        int y = step.Y ?? 0;
        var mouse = new Input.MouseEvent(
            type,
            button,
            x,
            y,
            Input.KeyModifiers.None);
        if (_host.Bridge.TryRouteApprovalClick(mouse))
        {
            return;
        }

        if (type is Input.MouseEventType.Press or Input.MouseEventType.Click
            && button == Input.MouseButton.Left
            && _host.AttachedSubAgentCard?.HandleClick(x, y) == true)
        {
            return;
        }

        if (_host.Bridge.TryRouteToolCardClick(mouse))
        {
            return;
        }

        if (type is Input.MouseEventType.Press or Input.MouseEventType.Click
            && button == Input.MouseButton.Left)
        {
            if (_host.Screen.Tabs is { } tabs
                && tabs.IsVisible
                && tabs.Rect.Width > 0
                && tabs.Rect.Contains(x, y))
            {
                Cell cell = _host.Session.PaintBuffer.Get(x, y);
                if (cell.Width != Cell.WSkip && (cell.Rune == '×' || cell.Rune == '✕'))
                {
                    _ = tabs.CloseAt(x - tabs.Rect.X);
                }
                else
                {
                    _ = tabs.ActivateAt(x - tabs.Rect.X);
                }

                return;
            }

            _ = _copy.TryCopyAt(x, y, _host.Screen.Timeline.Timeline);
            return;
        }

        if (type == Input.MouseEventType.WheelUp)
        {
            DispatchScroll(3);
        }
        else if (type == Input.MouseEventType.WheelDown)
        {
            DispatchScroll(-3);
        }
    }

    public void DispatchScroll(int delta)
    {
        if (delta == 0)
        {
            return;
        }

        ChatAction action = delta > 0 ? ChatAction.ScrollUpLine : ChatAction.ScrollDownLine;
        int steps = Math.Abs(delta);
        for (int i = 0; i < steps; i++)
        {
            _ = _host.Store.Dispatch(new AppMsg.KeyInput(action, UiKey.Unknown));
        }
    }
}
