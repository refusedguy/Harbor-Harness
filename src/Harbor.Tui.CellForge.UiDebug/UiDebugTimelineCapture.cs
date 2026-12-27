using Harbor.Tui.CellForge.Widgets;

namespace Harbor.Tui.CellForge.UiDebug;

/// <summary>Captures the virtualized timeline view for UI debug snapshots.</summary>
internal static class UiDebugTimelineCapture
{
    internal static void Capture(
        VirtualizedChatTimeline timeline,
        Rect panelRect,
        List<UiDebugTimelineBlock> blocks,
        out UiDebugScroll scroll)
    {
        long top = timeline.EffectiveScrollY;
        int viewportHeight = Math.Max(0, panelRect.Height);
        TimelineLayoutCache cache = timeline.DebugLayoutCache;
        var (first, last) = cache.VisibleRange(top, viewportHeight);
        int contentX = VirtualizedChatTimeline.ContentX(panelRect.X, panelRect.Width, timeline.ChromeLayout);
        int contentWidth = Math.Max(1, VirtualizedChatTimeline.ContentWidth(panelRect.Width, timeline.ChromeLayout));

        for (int i = 0; i < cache.Count; i++)
        {
            IChatBlock block = cache.BlockAt(i);
            long blockTop = cache.BlockTop(i);
            int height = cache.EffectiveHeight(i);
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

        bool scrollbarVisible = (timeline.ShowScrollbar || timeline.ShowSeparators)
            && Scrollbar.IsVisible(timeline.TotalHeight, viewportHeight);
        int thumbStart = 0;
        int thumbLength = 0;
        if (scrollbarVisible)
        {
            (thumbStart, thumbLength, _) = Scrollbar.ThumbGeometry(
                timeline.TotalHeight, timeline.EffectiveScrollY, viewportHeight, viewportHeight);
            if (thumbLength <= 0)
            {
                scrollbarVisible = false;
            }
        }

        scroll = new UiDebugScroll(
            timeline.ScrollY,
            timeline.EffectiveScrollY,
            timeline.FollowTail,
            timeline.TotalHeight,
            viewportHeight,
            first,
            last,
            scrollbarVisible,
            thumbStart,
            thumbLength,
            timeline.ShowSeparators,
            timeline.ShowScrollbar);
    }
}
