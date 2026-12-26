using Harbor.Ui.Framework.Panels;
using Harbor.Ui.Framework.State;

namespace Harbor.Tui.CellForge.Panels;

/// <summary>
///     Cell-native help panel: shared <see cref="HelpKeymap"/> hotkey rows, one
///     action row per enabled registered panel, and the slash command list.
///     Rows are selectable; Enter opens the selected panel or pre-fills the
///     selected slash command in the composer, and <c>?</c> closes the panel.
/// </summary>
public sealed class CellForgeHelpPanel : CellForgePanelBase
{
    private enum HelpActionKind : byte
    {
        Panel = 0,
        Slash = 1,
    }

    private readonly record struct HelpAction(HelpActionKind Kind, string Value);

    private readonly PanelCursorState _cursor = new("help");

    /// <inheritdoc />
    public override string Id => "help";

    /// <inheritdoc />
    public override string Title => "Help";

    /// <inheritdoc />
    public override TuiPanelPlacement DefaultPlacement => TuiPanelPlacement.Right;

    /// <inheritdoc />
    public override int DefaultSize => 48;

    private protected override IReadOnlyList<PanelLine> Render(PanelContext ctx)
    {
        Harbor.Abstractions.Extensions.Ensure.NotNull(ctx);
        var actions = BuildActions(ctx);
        int cursor = _cursor.Clamped(ctx, actions.Count);
        var actionLineIndex = new List<int>(actions.Count);
        var lines = new List<PanelLine>(48)
        {
            PanelView.Section("Harbor — keymap & panels"),
            PanelView.Section("Hotkeys"),
        };
        foreach (HelpKeymap.Entry hotkey in HelpKeymap.Rows)
        {
            lines.Add(new PanelLine($"  {hotkey.Key,-12} {hotkey.Description}", PanelLineKind.Value));
        }

        lines.Add(PanelView.Blank());
        lines.Add(PanelView.Section("PANELS"));
        int actionIndex = 0;
        IReadOnlyList<IPanelProvider> panels = ctx.Deps.PanelRegistry?.All ?? Array.Empty<IPanelProvider>();
        bool seeded = ctx.State.Ui.RegisteredPanelIds.Length > 0 || ctx.State.Ui.PanelStates.Count > 0;
        int listed = 0;
        for (int i = 0; i < panels.Count; i++)
        {
            IPanelProvider panel = panels[i];
            if (seeded && !ctx.State.Ui.PanelStates.ContainsKey(panel.Id))
            {
                continue;
            }

            var state = ctx.State.Ui.PanelStates.TryGetValue(panel.Id, out var known) ? known : TuiPanelState.Hidden;
            bool isFocused = panel.Id == ctx.State.Ui.FocusedPanelId && state == TuiPanelState.Focused;
            string stateText = isFocused ? "*focused*" : state == TuiPanelState.Hidden ? "closed" : "open";
            string slot = PanelShortcuts.DefaultFor(panel.Id);
            string body = $"{slot,-8}  {panel.Id}  {panel.Title}  {stateText}";
            actionLineIndex.Add(lines.Count);
            lines.Add(PanelView.Row(body, actionIndex == cursor && actions.Count > 0));
            actionIndex++;
            listed++;
        }

        if (listed == 0)
        {
            lines.Add(PanelView.Hint("  (no panels)"));
        }

        lines.Add(PanelView.Blank());
        lines.Add(PanelView.Section("SLASH COMMANDS"));
        foreach (string cmd in ChatCommands.Slash)
        {
            actionLineIndex.Add(lines.Count);
            lines.Add(PanelView.Row(cmd, actionIndex == cursor && actions.Count > 0));
            actionIndex++;
        }

        int visible = Math.Max(1, ctx.Height - 1);
        int selectedLine = actions.Count > 0 && cursor < actionLineIndex.Count ? actionLineIndex[cursor] : 0;
        int start = selectedLine < visible
            ? 0
            : Math.Min(selectedLine - visible + 1, Math.Max(0, lines.Count - visible));
        int end = Math.Min(lines.Count, start + visible);
        var rows = new List<PanelLine>(end - start + 1);
        for (int i = start; i < end; i++)
        {
            rows.Add(lines[i]);
        }

        string range = lines.Count > end - start ? $" · {start + 1}-{end}/{lines.Count}" : string.Empty;
        rows.Add(PanelView.Hint($"j/k select · Enter open · PgUp/PgDn page · ? close{range}"));
        return rows;
    }

    /// <inheritdoc />
    public override bool OnKey(UiKey key, PanelContext ctx)
    {
        if (key.Code == UiKeyCode.Char && key.Character == '?')
        {
            if (key.Mods.IsCommandModifier())
            {
                return false;
            }

            if (ctx.Deps.Store is { } store)
            {
                _ = store.Dispatch(new AppMsg.TogglePanel(Id));
            }

            return true;
        }

        var actions = BuildActions(ctx);
        if (key.Mods.IsCommandModifier())
        {
            return false;
        }

        if (PanelKeys.IsEnter(key))
        {
            if (actions.Count == 0)
            {
                return true;
            }

            int index = _cursor.Clamped(ctx, actions.Count);
            HelpAction action = actions[index];
            if (ctx.Deps.Store is { } store)
            {
                if (action.Kind == HelpActionKind.Panel)
                {
                    _ = store.Dispatch(new AppMsg.FocusPanel(action.Value));
                }
                else
                {
                    string existing = ctx.State.Ui.Input.Text;
                    string separator = existing.Length > 0 && !char.IsWhiteSpace(existing[^1]) ? " " : string.Empty;
                    _ = store.Dispatch(new AppMsg.InputText(existing + separator + action.Value + " "));
                }
            }

            return true;
        }

        int page = Math.Max(1, ctx.Height - 1);
        if (PanelKeys.TryMove(key, _cursor.Clamped(ctx, actions.Count), actions.Count, page, out int next))
        {
            _cursor.Write(ctx, next);
            return true;
        }

        return false;
    }

    private static List<HelpAction> BuildActions(PanelContext ctx)
    {
        var actions = new List<HelpAction>(24);
        IReadOnlyList<IPanelProvider> panels = ctx.Deps.PanelRegistry?.All ?? Array.Empty<IPanelProvider>();
        bool seeded = ctx.State.Ui.RegisteredPanelIds.Length > 0 || ctx.State.Ui.PanelStates.Count > 0;
        for (int i = 0; i < panels.Count; i++)
        {
            IPanelProvider panel = panels[i];
            if (seeded && !ctx.State.Ui.PanelStates.ContainsKey(panel.Id))
            {
                continue;
            }

            actions.Add(new HelpAction(HelpActionKind.Panel, panel.Id));
        }

        foreach (string command in ChatCommands.Slash)
        {
            actions.Add(new HelpAction(HelpActionKind.Slash, command));
        }

        return actions;
    }
}
