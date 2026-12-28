using Harbor.Tui.CellForge.Layout;

namespace Harbor.Tui.CellForge.Widgets;

internal enum DialogSelectListAction : byte
{
    None = 0,
}

internal readonly record struct DialogSelectListProps(
    IReadOnlyList<string> Items,
    int Revision,
    int SelectedIndex,
    int FirstVisible,
    int Height);

/// <summary>Pure row layout for the dialog select-list primitive.</summary>
internal sealed class DialogSelectListComponent
    : CellComponent<DialogSelectListProps, DialogSelectListAction>
{
    public override CellLayout<DialogSelectListAction> Build(in DialogSelectListProps props, int width)
    {
        int w = Math.Max(1, width);
        var card = new CellCard<DialogSelectListAction>(w);
        IReadOnlyList<string> items = props.Items;
        var itemCatalog = new StyleCatalog(ChatPalette.ToolArgs, Selected: PanelChrome.FocusRingStyle);
        int painted = 0;
        for (int i = props.FirstVisible; i < items.Count && painted < props.Height; i++)
        {
            bool isPicked = i == props.SelectedIndex;
            string text = PanelChrome.FitOverlayText((isPicked ? "› " : "  ") + items[i], w);
            card.Text(
                text,
                StylePriority.Resolve(
                    itemCatalog,
                    isPicked ? VisualState.Selected : VisualState.None,
                    disabled: false),
                truncate: false);
            painted++;
        }

        return card.Build();
    }
}
