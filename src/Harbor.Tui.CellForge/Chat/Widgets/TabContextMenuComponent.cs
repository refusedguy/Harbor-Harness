using Harbor.Tui.CellForge.Layout;
using Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Widgets;

internal enum TabContextMenuRowAction : byte
{
    None = 0,
    Close = 1,
    CloseOthers = 2,
    CloseAll = 3,
}

internal enum TabContextMenuCommand : byte
{
    None = 0,
    Dismiss = 1,
    Previous = 2,
    Next = 3,
    Activate = 4,
}

internal readonly record struct TabContextMenuProps(int SelectedIndex, int Height);

/// <summary>Pure row layout, hit regions and key bindings for the tab context menu.</summary>
internal sealed class TabContextMenuComponent : CellComponent<TabContextMenuProps, TabContextMenuRowAction>
{
    internal static readonly string[] RowLabels = ["Close", "Close others", "Close all"];

    internal static readonly KeyBindings<TabContextMenuCommand> Keys = BuildKeys();

    private static KeyBindings<TabContextMenuCommand> BuildKeys()
    {
        var keys = new KeyBindings<TabContextMenuCommand>();
        keys.Bind(KeyGesture.ForKey(KeyCode.Escape), TabContextMenuCommand.Dismiss);
        keys.Bind(KeyGesture.ForKey(KeyCode.Up), TabContextMenuCommand.Previous);
        keys.Bind(KeyGesture.ForKey(KeyCode.Down), TabContextMenuCommand.Next);
        keys.Bind(KeyGesture.ForKey(KeyCode.Enter), TabContextMenuCommand.Activate);
        return keys;
    }

    internal static bool TryRoute(in KeyEvent key, out TabContextMenuCommand command)
    {
        if (Keys.TryRoute(in key, out command))
        {
            return true;
        }

        if (key.EventType is not (KeyEventType.Press or KeyEventType.Repeat))
        {
            command = TabContextMenuCommand.None;
            return false;
        }

        // Named menu keys are modifier-insensitive, matching the pre-DX switch.
        command = key.Key switch
        {
            KeyCode.Escape => TabContextMenuCommand.Dismiss,
            KeyCode.Up => TabContextMenuCommand.Previous,
            KeyCode.Down => TabContextMenuCommand.Next,
            KeyCode.Enter => TabContextMenuCommand.Activate,
            _ => TabContextMenuCommand.None,
        };
        return command != TabContextMenuCommand.None;
    }

    public override CellLayout<TabContextMenuRowAction> Build(in TabContextMenuProps props, int width)
    {
        int w = Math.Max(1, width);
        int h = Math.Max(1, props.Height);
        int innerW = Math.Max(0, w - 4);
        var card = new CellCard<TabContextMenuRowAction>(w);

        for (int i = 0; i < RowLabels.Length && 1 + i < h - 1; i++)
        {
            bool selected = i == props.SelectedIndex;
            string text = (selected ? "› " : "  ") + RowLabels[i];
            CellStyle style = selected ? PanelChrome.FocusRingStyle : ChatPalette.ToolArgs;
            card.TextAt(
                PanelChrome.FitOverlayText(text, innerW),
                style,
                2,
                1 + i,
                truncate: false);
        }

        for (int i = 0; i < RowLabels.Length && 1 + i < h; i++)
        {
            card.Hit(0, 1 + i, w, 1, (TabContextMenuRowAction)(i + 1));
        }

        return card.Build(height: h);
    }
}
