using Harbor.Tui.CellForge.UiDebug;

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

    internal void CaptureDebugTimeline(
        Rect panelRect,
        List<UiDebugTimelineBlock> blocks,
        out UiDebugScroll scroll)
    {
        long top = EffectiveScrollY;
        int viewportHeight = Math.Max(0, panelRect.Height);
        var (first, last) = _cache.VisibleRange(top, viewportHeight);
        int contentX = ContentX(panelRect.X, panelRect.Width, ChromeLayout);
        int contentWidth = Math.Max(1, ContentWidth(panelRect.Width, ChromeLayout));

        for (int i = 0; i < _cache.Count; i++)
        {
            IChatBlock block = _cache.BlockAt(i);
            long blockTop = _cache.BlockTop(i);
            int height = _cache.EffectiveHeight(i);
            long screenTopLong = (long)panelRect.Y + (blockTop - top);
            long screenBottomLong = screenTopLong + height;
            bool visible = height > 0
                && blockTop + height > top
                && blockTop < top + viewportHeight
                && screenBottomLong > panelRect.Y
                && screenTopLong < panelRect.Bottom;

            UiDebugRect? screenRect = null;
            UiDebugRect? headerHit = null;
            if (visible)
            {
                int clippedTop = (int)Math.Clamp(screenTopLong, panelRect.Y, panelRect.Bottom);
                int clippedBottom = (int)Math.Clamp(screenBottomLong, panelRect.Y, panelRect.Bottom);
                if (clippedBottom > clippedTop)
                {
                    screenRect = new UiDebugRect(contentX, clippedTop, contentWidth, clippedBottom - clippedTop);
                }

                if (screenTopLong >= panelRect.Y && screenTopLong < panelRect.Bottom)
                {
                    headerHit = new UiDebugRect(contentX, (int)screenTopLong, contentWidth, 1);
                }
            }

            bool collapsible = block is ICollapsibleChatBlock;
            bool expanded = false;
            bool hasCollapsibleContent = false;
            if (block is ICollapsibleChatBlock collapsibleBlock)
            {
                expanded = collapsibleBlock.IsExpanded;
                hasCollapsibleContent = collapsibleBlock.HasCollapsibleContent(contentWidth);
            }

            string? toolName = null;
            string? toolStatus = null;
            string? approvalDecision = null;
            if (block is ToolCallBlock toolBlock)
            {
                toolName = toolBlock.Info.ToolName;
                toolStatus = toolBlock.State.StatusPill;
            }
            else if (block is ApprovalGateView gate)
            {
                approvalDecision = gate.Decision.ToString();
            }

            string kind = block is AssistantMarkdownBlock assistant && assistant.DebugTable is not null
                ? "table"
                : block.Kind;
            blocks.Add(new UiDebugTimelineBlock(
                i,
                kind,
                blockTop,
                height,
                expanded,
                collapsible,
                hasCollapsibleContent,
                visible,
                screenRect,
                headerHit,
                toolName,
                toolStatus,
                approvalDecision));
        }

        bool scrollbarVisible = (ShowScrollbar || ShowSeparators)
            && Scrollbar.IsVisible(TotalHeight, viewportHeight);
        int thumbStart = 0;
        int thumbLength = 0;
        if (scrollbarVisible)
        {
            (thumbStart, thumbLength, _) = Scrollbar.ThumbGeometry(
                TotalHeight, EffectiveScrollY, viewportHeight, viewportHeight);
            if (thumbLength <= 0)
            {
                scrollbarVisible = false;
            }
        }

        scroll = new UiDebugScroll(
            ScrollY,
            EffectiveScrollY,
            FollowTail,
            TotalHeight,
            viewportHeight,
            first,
            last,
            scrollbarVisible,
            thumbStart,
            thumbLength,
            ShowSeparators,
            ShowScrollbar);
    }
}
