namespace Harbor.Tui.CellForge.Widgets;

/// <summary>Read-only debug projection helpers for the virtualized timeline.</summary>
public sealed partial class VirtualizedChatTimeline
{
    internal bool TryGetDebugDirtyRect(out Rect dirty)
    {
        if (_dirtyRectValid)
        {
            dirty = _dirtyRect;
            return true;
        }

        dirty = default;
        return false;
    }
}
