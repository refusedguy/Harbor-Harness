using System.Text;
using Harbor.Ui.App.Overlays;
using Harbor.Ui.App.State;
using Harbor.Ui.Framework.Rendering;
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
    private const int AccentWidth = 3;
    private const int MinInnerHeight = 1;

    /// <summary>
    ///     Cells a toast row may take: the glyph, the separator, the message
    ///     and the ellipsis. The row is bounded by the toast width, which is
    ///     bounded by <see cref="MaxWidth" />.
    /// </summary>
    private const int MaxRowChars = MaxWidth + 2;

    private readonly HarborUiStore? _store;
    private ToastUiState _state = ToastUiState.Empty;

    public ToastOverlay()
    {
    }

    /// <summary>Store-backed overlay over the shared toast queue.</summary>
    public ToastOverlay(HarborUiStore store)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
    }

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
        IReadOnlyList<ToastNotification> active = State.Active;
        if (active.Count == 0)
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
        int right = rect.X + width + AccentWidth - 1;
        // No snapshot: _active is owned by the render thread (mutated only via
        // Show/Dismiss/Tick/Clear on the owning ChatScreenLayout; Paint runs on
        // the same pass) and never published, so a per-paint ToArray copied a
        // list nothing else can touch mid-pass. Capped index loop: at most
        // MaxVisible reads, no allocation.
        int count = Math.Min(active.Count, ToastUiState.MaxVisible);
        int bottom = Math.Min(rect.Y + count - 1, rect.Bottom - 1);
        int painted = 0;
        // One row buffer for the whole strip. The row used to be built as a
        // fresh string per toast per frame ("<glyph> " + message, plus a
        // truncated copy when it did not fit) — two allocations per toast on
        // every frame the toast was up. The buffer is allocated once per
        // painted strip, on the stack, and never escapes.
        Span<char> row = stackalloc char[MaxRowChars];
        for (int i = 0; i < count && rect.Y + painted <= bottom; i++)
        {
            PaintToast(buffer, rect.X, rect.Y + painted, right, active[i], row);
            painted++;
        }
    }

    private void PaintToast(
        ScreenBuffer buffer,
        int left,
        int top,
        int right,
        ToastNotification toast,
        Span<char> row)
    {
        if (top >= buffer.Rows || right >= buffer.Cols)
        {
            return;
        }

        // The accent is a PALETTE COLOUR, not a presentation key, so it does
        // not come from the shared table: the table names theme resource keys
        // and a glyph, and the colour it would have to name lives in
        // Harbor.DesignSystem, which this project references and
        // Harbor.Ui.Framework.Services does not. The kind still decides the
        // colour; it just decides it here, next to the palette.
        var accentColor = toast.Kind switch
        {
            ToastKind.Success => ChatPalette.Success,
            ToastKind.Warning => ChatPalette.Warning,
            ToastKind.Error => ChatPalette.Error,
            _ => ChatPalette.Accent,
        };
        var accentStyle = new CellStyle(accentColor, ChatPalette.Panel);
        var fillStyle = new CellStyle(ChatPalette.Text, ChatPalette.Panel);
        var textStyle = new CellStyle(ChatPalette.Accent, ChatPalette.Panel);

        for (int x = left; x <= right; x++)
        {
            buffer.At(x, top) = Cell.From(new Rune(' '), fillStyle);
        }
        for (int dx = 0; dx < AccentWidth && left + dx <= right; dx++)
        {
            buffer.At(left + dx, top) = Cell.From(new Rune('█'), accentStyle);
        }
        int textX = left + AccentWidth;
        int textW = right - textX + 1;

        // The row is "<glyph> <message>", truncated to textW - 1 characters
        // plus an ellipsis when it does not fit — the same characters, in the
        // same order, as the concatenated string the row used to be.
        int full = 2 + toast.Message.Length;
        bool ellipsis = full > textW;
        int take = ellipsis ? Math.Max(0, textW - 1) : full;

        int len = 0;
        if (take > 0)
        {
            // The glyph comes from the shared table (#1543): the toast's
            // leading character is a property of the KIND, and the table that
            // says so is the one the Avalonia converters read too. A char and
            // not a string, because the row is written into a caller-owned
            // buffer and a one-character string per toast per frame would be
            // an allocation for a constant.
            row[len++] = ToastPresentations.Glyph(toast.Kind);
        }
        if (take > 1)
        {
            row[len++] = ' ';
        }

        int message = Math.Min(Math.Max(0, take - 2), toast.Message.Length);
        if (message > 0)
        {
            toast.Message.AsSpan(0, message).CopyTo(row[len..]);
            len += message;
        }

        if (ellipsis)
        {
            row[len++] = '…';
        }

        buffer.SetText(textX, top, row[..len], textStyle);
    }

}