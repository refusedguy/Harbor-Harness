using Ensure = Harbor.Abstractions.Extensions.Ensure;

namespace Harbor.Tui.CellForge.Widgets;

public sealed partial class VirtualizedChatTimeline
{
    private bool _nearTopNotified;

    /// <summary>
    ///     Raised once when an unpinned viewport reaches the top of the loaded
    ///     history, so the host can request the next older page. The flag resets
    ///     when the viewport moves away from the top or new blocks are prepended.
    /// </summary>
    public Action NearTopReached { get; set; } = static () => { };

    /// <summary>
    ///     Prepends older history blocks ahead of the resident transcript while
    ///     keeping the anchored viewport content in place. Tail-follow stays off:
    ///     a scroll-up load must not yank the reader back to the live tail.
    /// </summary>
    public void Prepend(IReadOnlyList<IChatBlock> blocks)
    {
        Ensure.NotNull(blocks);
        if (blocks.Count == 0)
        {
            return;
        }

        bool preserveAnchor = !FollowTail;
        long oldScroll = EffectiveScrollY;
        if (preserveAnchor)
        {
            _cache.PinAnchor(oldScroll);
        }

        for (int i = 0; i < blocks.Count; i++)
        {
            _budgetUsed += Math.Max(0, blocks[i].BudgetBytes);
        }

        _cache.PrependRange(blocks);
        _dirtyGeometry = true;
        _broadDamage = true;
        _nearTopNotified = false;

        if (preserveAnchor && _lastWidth >= 0)
        {
            int viewH = Math.Max(1, _lastViewportH);
            _ = _cache.PrepareLayout(_lastWidth, viewH, oldScroll);
            ScrollY = Math.Max(0, _cache.RestoreAnchor());
            _visualScrollY = ScrollY;
            _scrollAnimating = false;
            _lastScrollY = -1;
            _viewport.Configure(TotalHeight, Math.Max(0, _lastViewportH));
            _viewport.SetOffset(ScrollY);
        }
    }

    private void NotifyNearTopIfNeeded(long target)
    {
        if (FollowTail || target > 0)
        {
            _nearTopNotified = false;
            return;
        }

        if (_nearTopNotified)
        {
            return;
        }

        _nearTopNotified = true;
        NearTopReached();
    }
}
