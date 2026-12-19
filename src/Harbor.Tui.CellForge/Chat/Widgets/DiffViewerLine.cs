namespace Harbor.Tui.CellForge.Widgets;

/// <summary>Kind of one parsed unified-diff content line.</summary>
public enum DiffViewerLineKind
{
    Context,
    Added,
    Removed,
}

/// <summary>One parsed unified-diff content line (prefix stripped).</summary>
public sealed record DiffViewerLine(DiffViewerLineKind Kind, string Text);
