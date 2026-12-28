using Harbor.Tui.CellForge.Layout;
using Harbor.Ui.App.Overlays;
using Harbor.Ui.App.State;
using Harbor.Ui.Framework.Services;

namespace Harbor.Tui.CellForge.Widgets;

/// <summary>
/// Cell-native toast overlay (CellForge EPIC H).
/// Renders queued toast notifications above the chat feed, stacked
/// top-to-bottom, with a 3-cell accent strip on the left edge and a
/// 280-380 px content area (capped to the terminal width).
/// Pure over the renderer-neutral <see cref="ToastUiState" /> queue (ADR-088
/// S10) — no layout side effects; the widget keeps paint, bounds and geometry.
/// </summary>
public sealed class ToastOverlay
{
    private const int MinWidth = 28;
    private const int MaxWidth = 38;
    internal const int AccentWidth = 3;
    private const int MinInnerHeight = 1;

    private readonly HarborUiStore? _store;
    private readonly ToastComponent _component = new();
    private ToastUiState _state = ToastUiState.Empty;

    public ToastOverlay()
    {
    }

    /// <summary>Store-backed overlay over the shared toast queue.</summary>
    public ToastOverlay(HarborUiStore store)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
    }

    internal int LayoutBuildsForTests => _component.LayoutBuilds;

    private ToastUiState State => _store?.State.Toasts ?? _state;

    private void Apply(ToastMsg message)
    {
        if (_store is not null)
        {
            _ = _store.Dispatch(new HarborAppMsg.Toast(message));
        }
        else
        {
            _state = ToastReducer.Reduce(_state, message);
        }
    }

    /// <summary>Number of toasts currently painted (visible + queued).</summary>
    public int Count => State.Count;

    public bool IsEmpty => State.IsEmpty;

    public void Show(string message, ToastKind kind = ToastKind.Info) =>
        Show(new ToastNotification(message, kind));

    /// <summary>
    ///     Enqueues an already-materialised notification (#2372). The
    ///     <see cref="IToastService" /> adapter uses this so the id it reports
    ///     on <c>ToastAdded</c> is the id actually sitting in the queue.
    /// </summary>
    public void Show(ToastNotification toast)
    {
        if (toast is null || string.IsNullOrEmpty(toast.Message))
        {
            return;
        }

        Apply(new ToastMsg.Show(toast));
    }

    public bool Dismiss(Guid id)
    {
        if (!State.HasActive(id))
        {
            return false;
        }

        Apply(new ToastMsg.Dismiss(id));
        return true;
    }

    public void Clear() => Apply(new ToastMsg.Clear());

    public void Tick() => Apply(new ToastMsg.Tick());

    public IReadOnlyList<ToastNotification> Active => State.Active;

    /// <summary>
    /// Computes the toast strip for <paramref name="viewport"/>: top-right with a
    /// 1-cell margin, one row per visible toast (capped to <c>MaxVisible</c>).
    /// Returns default when empty or the viewport is too small. Single source of
    /// truth for the PRIM2c overlay-layer seating (<see cref="ToastOverlayLayer"/>
    /// reports this as its bounds; <see cref="Paint"/> keeps painting at the
    /// given rect origin so manual-blit callers are unaffected).
    /// </summary>
    public Rect ComputeBounds(Rect viewport)
    {
        if (IsEmpty)
        {
            return default;
        }
        if (viewport.Width < MinWidth + AccentWidth || viewport.Height < MinInnerHeight)
        {
            return default;
        }

        int count = Math.Min(Count, ToastUiState.MaxVisible);
        if (count <= 0)
        {
            return default;
        }

        int width = Math.Min(MaxWidth, Math.Min(MinWidth, viewport.Width - AccentWidth));
        int totalW = width + AccentWidth;
        int x = viewport.Right - totalW - 1;
        if (x < viewport.X)
        {
            x = viewport.X;
        }
        // Anchor the strip to the bottom-right, above the footer row, so it
        // never covers the sidebar's SESSION block at the top-right.
        int y = viewport.Bottom - count - 1;
        if (y < viewport.Y)
        {
            y = viewport.Y;
        }
        return new Rect(x, y, totalW, count);
    }

    public void Paint(ScreenBuffer buffer, Rect rect)
    {
        if (State.Active.Length == 0)
        {
            Apply(new ToastMsg.Drain());
            if (State.Active.Length == 0)
            {
                return;
            }
        }

        var active = State.Active;
        if (active.Length == 0)
        {
            return;
        }

        if (rect.Width < MinWidth + AccentWidth || rect.Height < MinInnerHeight)
        {
            return;
        }

        if (rect.X >= buffer.Cols || rect.Y >= buffer.Rows)
        {
            return;
        }

        int width = Math.Min(MaxWidth, Math.Min(MinWidth, rect.Width - AccentWidth));
        int totalW = width + AccentWidth;
        int right = rect.X + totalW - 1;
        if (right >= buffer.Cols)
        {
            return;
        }

        int count = Math.Min(active.Length, ToastUiState.MaxVisible);
        int targetHeight = Math.Min(count, rect.Height);
        if (targetHeight <= 0)
        {
            return;
        }

        CellLayout<ToastAction> layout = _component.Layout(new ToastProps(active), totalW);
        layout.Paint(buffer, new Rect(rect.X, rect.Y, totalW, targetHeight));
    }
}
