using Harbor.Tui.CellForge.Layout;

namespace Harbor.Tui.CellForge.Widgets;

internal enum CompactionPillAction : byte
{
    None = 0,
}

internal readonly record struct CompactionPillProps(string Text);

/// <summary>Pure one-line layout for the compaction pill block.</summary>
internal sealed class CompactionPillComponent : CellComponent<CompactionPillProps, CompactionPillAction>
{
    internal static readonly CellStyle PillStyle = new(ChatPalette.Accent, attrs: StyleAttr.Bold);

    public override CellLayout<CompactionPillAction> Build(in CompactionPillProps props, int width)
    {
        var card = new CellCard<CompactionPillAction>(width);
        card.Text(props.Text, PillStyle);
        return card.Build();
    }
}
