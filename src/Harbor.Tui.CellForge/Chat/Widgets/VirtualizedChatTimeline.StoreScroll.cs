using System.Text;
using Ensure = Harbor.Abstractions.Extensions.Ensure;
using Harbor.Tui.CellForge.Input;
using Harbor.Tui.CellForge.Rendering;
// #436: GlowRegion is engine-typed; its accent/rect convert exactly below.
using EngineCells = Harbor.Tui.CellForge.Rendering;
// #436: the wheel payload comes from the engine input vocabulary rather
// than its grid vocabulary. The shared alias below pins the other twin,
// so this file names the engine side through a dedicated alias.
using EngineInput = Harbor.Tui.CellForge.Input;
using Harbor.Ui.Framework.Rendering.Input;
using Harbor.Abstractions.Models;

using Harbor.Ui.App.State;
using Harbor.Ui.Framework.State;
namespace Harbor.Tui.CellForge.Widgets;

public sealed partial class VirtualizedChatTimeline
{
    // ── Store-driven scroll (CF-B-006 + CF-C-002/C-003) ────────────────────
    // HarborUiState (Harbor.Ui.Framework.State) is the single source of truth for scroll
    // position: ScrollOffset (0 = pinned to the live tail, grows toward the top),
    // ViewportLines (visible history rows) and TotalLines (wrapped transcript rows).
    // These helpers only *build* HarborAppMsg values for the host to dispatch via
    // UiStore.Dispatch and *read* HarborUiState snapshots — dispatch stays with the host,
    // so the widget keeps no second scroll authority and the reducer stays pure.
    // Tail-follow is derived, never stored twice: ScrollOffset == 0 means pinned.
    // NOTE: CellForgeViewport has no Refresh/PrepareLayout methods (only
    // RefreshFromConsole/Resize/SetViewportLines/Apply) — layout runs through
    // TimelineLayoutCache.PrepareLayout via PrepareFrame below; the viewport
    // object itself is only read by the host, never mutated here.

    /// <summary>PageUp key → store page-up scroll (reducer clamps via SetScroll).</summary>
    public static HarborAppMsg PageUpMsg() => new HarborAppMsg.KeyInput(ChatAction.ScrollUpPage, new UiKey(UiKeyCode.PageUp));

    /// <summary>PageDown key → store page-down scroll (reducer clamps via SetScroll).</summary>
    public static HarborAppMsg PageDownMsg() => new HarborAppMsg.KeyInput(ChatAction.ScrollDownPage, new UiKey(UiKeyCode.PageDown));

    /// <summary>Up-arrow key → store single-line scroll up.</summary>
    public static HarborAppMsg LineUpMsg() => new HarborAppMsg.KeyInput(ChatAction.ScrollUpLine, new UiKey(UiKeyCode.Up));

    /// <summary>Down-arrow key → store single-line scroll down.</summary>
    public static HarborAppMsg LineDownMsg() => new HarborAppMsg.KeyInput(ChatAction.ScrollDownLine, new UiKey(UiKeyCode.Down));

    /// <summary>Home key → store jump to the oldest row (offset = max).</summary>
    public static HarborAppMsg ScrollTopMsg() => new HarborAppMsg.KeyInput(ChatAction.ScrollTop, new UiKey(UiKeyCode.Home));

    /// <summary>End key → store pin to the live tail (offset = 0).</summary>
    public static HarborAppMsg ScrollBottomMsg() => new HarborAppMsg.KeyInput(ChatAction.ScrollBottom, new UiKey(UiKeyCode.End));

    /// <summary>
    ///     Pin to the live tail (offset = 0); the reducer also sets WasRunning.
    ///     The viewport name is the handle (#2357): a named region pins only
    ///     its own offset, never another viewport's.
    /// </summary>
    public static HarborAppMsg ResetToTailMsg(string viewportName = FrameworkUiState.DefaultViewport)
        => new HarborAppMsg.ScrollResetToTail(viewportName);

    /// <summary>
    /// Maps a mouse-wheel tick to the store scroll message. Positive
    /// <paramref name="delta"/> = wheel up (the <c>IPointerTarget</c> contract) →
    /// <c>ScrollUpLine</c>; negative → <c>ScrollDownLine</c>; zero → a
    /// <c>ChatAction.None</c> no-op. Line (not page) granularity: the reducer
    /// treats both identically (both clamp via <c>SetScroll</c>), and a full page
    /// per wheel tick is too coarse — hosts that want page steps dispatch
    /// <see cref="PageUpMsg"/> / <see cref="PageDownMsg"/> (possibly several line
    /// messages per tick for acceleration).
    /// </summary>
    /// <remarks>
    /// #33/T2: the tick→direction step is <c>MouseRouter.WheelToKey</c>'s, not
    /// this file's. It used to be spelled here as well, and the engine's copy
    /// carried a comment admitting the duplication ("Same mapping as
    /// VirtualizedChatTimeline.WheelMsg") — two edits to keep in step for one
    /// decision. Delegating makes the direction single-sourced and leaves this
    /// method owning only what is genuinely the host's: which action a
    /// direction resolves to.
    /// </remarks>
    public static HarborAppMsg WheelMsg(int delta) => WheelMsg(MouseRouter.WheelToKey(delta));

    /// <summary>
    /// The other half of <see cref="WheelMsg(int)" />: a wheel tick the engine has
    /// already reduced to a direction becomes the store message. Hosts that bind
    /// <c>TimelineWheelTarget</c> (whose callback is <c>Action&lt;UiKeyDto&gt;</c>,
    /// because the engine cannot name <c>HarborAppMsg</c> since #435) call this
    /// overload. The parameter is the ENGINE dto (#436: the wheel mapping lives
    /// in the standalone leaf); the kinds compared below are its twins.
    /// </summary>
    public static HarborAppMsg WheelMsg(EngineInput.UiKeyDto key) =>
        key.Kind switch
        {
            EngineInput.UiKeyKind.Up => LineUpMsg(),
            EngineInput.UiKeyKind.Down => LineDownMsg(),
            _ => new HarborAppMsg.KeyInput(ChatAction.None, UiKey.Unknown),
        };

    /// <summary>
    /// Mirrors a store snapshot into <see cref="ScrollY"/> / <see cref="FollowTail"/>
    /// and runs layout. Viewport height precedence: explicit
    /// <paramref name="viewportH"/> when positive, else
    /// <c>state.Ui.ViewportLines</c>. <c>state.Ui.TotalLines</c> is informational only —
    /// the authoritative total is the cache's <see cref="TotalHeight"/>, reported
    /// back to the store via <see cref="MeasureMsgs"/> (geometry flows
    /// timeline → store, never the reverse). Store offset maps to timeline space
    /// as <c>ScrollY = max - offset</c> (same convention as
    /// <c>CellForgeViewport.FirstVisibleRow</c>); a zero offset re-pins the tail.
    /// Post-layout the view is re-clamped to the freshly measured range without
    /// re-pinning, so a growing streaming tail cannot yank an unpinned view.
    /// </summary>
    public LayoutOutcome ApplyStoreState(HarborUiState state, int width, int viewportH)
        => ApplyStoreState(state, width, viewportH, FrameworkUiState.DefaultViewport);

    /// <summary>
    ///     Named-viewport form of <see cref="ApplyStoreState(HarborUiState, int, int)"/>
    ///     (#2357). Reads the handle for <paramref name="viewportName"/> instead
    ///     of the default one, so two virtualized regions mirror their own store
    ///     offset and never pull each other off the tail.
    /// </summary>
    public LayoutOutcome ApplyStoreState(HarborUiState state, int width, int viewportH, string viewportName)
    {
        Ensure.NotNull(state);
        var scroll = state.Ui.ScrollOf(viewportName);
        int viewH = viewportH > 0 ? viewportH : Math.Max(0, scroll.Viewport);
        FollowTail = scroll.Offset <= 0;
        if (FollowTail)
        {
            _nearTopNotified = false;
        }

        if (!FollowTail)
        {
            // Pre-layout snap on the (possibly stale) range keeps the measure
            // window near the target; the authoritative snap below re-asserts
            // the store offset against the freshly settled total.
            SnapScroll(_cache.ClampScrollY(ScrollY, viewH));
        }

        var outcome = PrepareFrame(width, viewH);
        if (!FollowTail)
        {
            // Fresh max: TotalHeight settles only inside PrepareLayout
            // (post-Append _virtual[_count] is stale until patched), so the
            // store-driven position is mapped here. A FullRebuild anchor
            // restore is intentionally overridden: the store is the source
            // of truth; clamping (never re-pinning) keeps a growing
            // streaming tail from yanking an unpinned view.
            long max = _cache.MaxScrollFor(viewH);
            long target = Math.Clamp(max - (long)scroll.Offset, 0, max);
            NotifyNearTopIfNeeded(target);
            if (_smoothScroll)
            {
                if (target != ScrollY)
                {
                    long fromVisual = _scrollAnimating ? (long)Math.Round(_visualScrollY) : ScrollY;
                    SetScrollY(target);
                    BeginScrollAnimation(fromVisual);
                }
            }
            else
            {
                SnapScroll(target);
            }
        }

        return outcome;
    }

    /// <summary>
    /// Builds the geometry messages the host dispatches after layout so the store
    /// tracks the measured viewport (resize path, CF-C-003): <c>Viewport</c> with
    /// the visible height, <c>HistoryMeasured</c> with the settled total
    /// (clamped to <c>int.MaxValue</c> — <c>HarborUiState</c> totals are <c>int</c>),
    /// then <c>ScrollClamp</c> with the measured maximum. Order matters: the
    /// reducer's <c>Viewport</c>/<c>HistoryMeasured</c> arms do not clamp, so the
    /// host must always dispatch the trailing <c>ScrollClamp</c> (a shrunken
    /// viewport otherwise leaves a stale out-of-range offset).
    /// </summary>
    public HarborAppMsg[] MeasureMsgs(int viewportH, string viewportName = FrameworkUiState.DefaultViewport)
    {
        int viewH = Math.Max(0, viewportH);
        int total = (int)Math.Min(TotalHeight, int.MaxValue);
        int max = (int)Math.Min(_cache.MaxScrollFor(viewH), int.MaxValue);
        return new HarborAppMsg[]
        {
            new HarborAppMsg.Viewport(viewH, viewportName),
            new HarborAppMsg.HistoryMeasured(total, viewportName),
            new HarborAppMsg.ScrollClamp(max, viewportName)
        };
    }
}
