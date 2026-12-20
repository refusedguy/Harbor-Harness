using System.Text;
using Harbor.Ui.Framework.Rendering;
using Harbor.Ui.Framework.Rendering.Input;

// #436: same-namespace capture as LayoutTree — this file declares the
// host-owned overlay plane in Harbor.Tui.CellForge.Rendering, where the
// engine's verbatim ports (Rect, ScreenBuffer, Cell) shadow the Rendering
// vocabulary. Layers across Chat/Widgets implement this interface with the
// Rendering types, so the contract is pinned through UIR. KeyEvent has no
// engine twin in this namespace and stays bare.
using UIR = Harbor.Ui.Framework.Rendering;

namespace Harbor.Tui.CellForge.Rendering;

/// <summary>
/// One floating layer above the panel layout (PRIM2a overlay plane): a dialog,
/// toast, palette, or any future floater. Layers stack bottom-to-top in
/// <see cref="OverlayStack"/> push order and paint after the
/// <see cref="LayoutTree"/> panels (btea Compositor pattern: base layout first,
/// floaters on top, input routed top-down).
/// </summary>
public interface IOverlayLayer
{
    /// <summary>Stable layer id; pushing a layer with an existing id moves it to the top.</summary>
    string Id { get; }

    /// <summary>Screen-space bounds the layer may paint within. Clipped to the viewport on paint.</summary>
    UIR.Rect Bounds { get; }

    /// <summary>Hidden layers are skipped by both paint and hit-test.</summary>
    bool Visible { get; }

    /// <summary>
    /// Opaque layers occlude layers beneath: the occluded fragments are clipped away
    /// before lower layers paint (overlap clipping), so lower layers never overpaint
    /// cells the opaque layer will cover. Non-opaque layers (shadows, dimming veils)
    /// still let lower fragments paint underneath them.
    /// </summary>
    bool Opaque { get; }

    /// <summary>
    /// Hit-transparent layers never win hit-tests — pointer events fall through to
    /// layers beneath (e.g. toasts). Non-transparent layers capture the event.
    /// </summary>
    bool HitTransparent { get; }

    /// <summary>
    /// Modal layers form a TGui-style input barrier: while any visible modal layer
    /// sits on the stack, keys must not reach panels beneath it (ENG4 #275).
    /// Defaults to false so PRIM2a layers (toasts, veils) stay non-blocking.
    /// </summary>
    bool IsModal => false;

    /// <summary>
    /// Offers a key to the layer, top-down (btea message-routing pattern).
    /// Returns true when consumed. Default is false (observe-only layer).
    /// </summary>
    bool OnKey(in KeyEvent key) => false;

    /// <summary>
    /// Paints one visible <paramref name="clip"/> fragment. The clip is already
    /// intersected with the viewport and occlusion-subtracted against opaque layers
    /// above; the layer must not paint outside it.
    /// </summary>
    void Paint(UIR.ScreenBuffer buffer, UIR.Rect clip);
}

/// <summary>
/// Z-ordered overlay stack over <see cref="LayoutTree.PaintAll"/> (PRIM2a, btea
/// Compositor pattern). Paint runs bottom-to-top with overlap clipping; hit-test
/// and key routing run top-down. ENG4 (#275) adds the TGui modal barrier
/// (<see cref="IOverlayLayer.IsModal"/>, <see cref="HasModalBarrier"/>,
/// <see cref="RouteKey"/>) and the Ratatui Clear-popup helpers
/// (<see cref="OverlayPopup"/>). Empty-stack paint is a no-op — steady-state
/// frames and goldens stay byte-identical until PRIM2c seats
/// DialogOverlay/ToastOverlay on the stack.
/// Not thread-safe: push/remove/paint/route on the render thread only.
/// </summary>
public sealed class OverlayStack
{
    private readonly List<IOverlayLayer> _layers = [];

    /// <summary>
    ///     Scratch: the visible fragments of the layer being painted. Owned by
    ///     the stack rather than allocated per painted frame (#1140) — the
    ///     stack is render-thread-owned (see the class header) and
    ///     <see cref="PaintOver" /> is not re-entrant, so the list cannot be
    ///     aliased by two paints at once. It is cleared before every use, so a
    ///     frame never sees the previous frame's rects.
    /// </summary>
    private readonly List<UIR.Rect> _fragments = new(4);

    /// <summary>
    ///     Scratch: the opaque bounds above the layer being painted. Same
    ///     ownership and same re-entrancy argument as
    ///     <see cref="_fragments" />.
    /// </summary>
    private readonly List<UIR.Rect> _occluders = new(4);

    /// <summary>Layers bottom-to-top (paint order).</summary>
    public IReadOnlyList<IOverlayLayer> Layers => _layers;

    public int Count => _layers.Count;

    public bool IsEmpty => _layers.Count == 0;

    /// <summary>
    /// Pushes a layer on top. A layer with the same <see cref="IOverlayLayer.Id"/>
    /// is replaced and moved to the top.
    /// </summary>
    public void Push(IOverlayLayer layer)
    {
        ArgumentNullException.ThrowIfNull(layer);
        ArgumentException.ThrowIfNullOrWhiteSpace(layer.Id);
        for (int i = 0; i < _layers.Count; i++)
        {
            if (string.Equals(_layers[i].Id, layer.Id, StringComparison.Ordinal))
            {
                _layers.RemoveAt(i);
                break;
            }
        }

        _layers.Add(layer);
    }

    public bool Remove(string id)
    {
        for (int i = 0; i < _layers.Count; i++)
        {
            if (string.Equals(_layers[i].Id, id, StringComparison.Ordinal))
            {
                _layers.RemoveAt(i);
                return true;
            }
        }

        return false;
    }

    public void Clear() => _layers.Clear();

    public IOverlayLayer? Get(string id)
    {
        for (int i = 0; i < _layers.Count; i++)
        {
            if (string.Equals(_layers[i].Id, id, StringComparison.Ordinal))
            {
                return _layers[i];
            }
        }

        return null;
    }

    /// <summary>
    /// Topmost visible modal layer (TGui modal-stack pattern), or null when no
    /// barrier is active. Hidden modals never block.
    /// </summary>
    public IOverlayLayer? TopModal
    {
        get
        {
            for (int i = _layers.Count - 1; i >= 0; i--)
            {
                var layer = _layers[i];
                if (layer.Visible && layer.IsModal)
                {
                    return layer;
                }
            }

            return null;
        }
    }

    /// <summary>
    /// True while a visible modal layer sits on the stack: panels beneath must
    /// starve (TGui barrier). Host key-routing pattern:
    /// <code>
    /// if (overlays.RouteKey(key)) return true;      // overlay consumed
    /// if (overlays.HasModalBarrier) return true;    // swallowed by the barrier
    /// // ... route to the focused panel
    /// </code>
    /// </summary>
    public bool HasModalBarrier => TopModal is not null;

    /// <summary>
    /// Routes a key top-down through visible layers (btea pattern): the first
    /// layer whose <see cref="IOverlayLayer.OnKey"/> returns true consumes it.
    /// Routing stops at the topmost visible modal — layers (and panels) beneath
    /// a modal never see the key. Returns true when consumed, false otherwise
    /// (when false with <see cref="HasModalBarrier"/> set, the host must still
    /// swallow the key so panels starve).
    /// </summary>
    public bool RouteKey(in KeyEvent key)
    {
        for (int i = _layers.Count - 1; i >= 0; i--)
        {
            var layer = _layers[i];
            if (!layer.Visible)
            {
                continue;
            }

            if (layer.OnKey(in key))
            {
                return true;
            }

            if (layer.IsModal)
            {
                return false;
            }
        }

        return false;
    }

    /// <summary>
    /// Paints every visible layer bottom-to-top. Each layer receives its bounds
    /// clipped to the viewport minus the opaque layers above it (overlap
    /// clipping); fully occluded layers are skipped. No-op when empty.
    /// </summary>
    public void PaintOver(UIR.ScreenBuffer buffer)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        if (_layers.Count == 0)
        {
            return;
        }

        var screen = new UIR.Rect(0, 0, buffer.Cols, buffer.Rows);
        // Scratch lists owned by the stack, not per-call locals: an overlay
        // that is up is painted on every frame, and two list allocations per
        // painted frame were the price of the fragment/occluder bookkeeping.
        // The stack is render-thread-owned (see the class header) and this
        // method is not re-entrant — a layer's Paint writes to the buffer and
        // never calls back into the stack — so the lists cannot be aliased by
        // two paints at once.
        List<UIR.Rect> frags = _fragments;
        List<UIR.Rect> occluders = _occluders;
        for (int i = 0; i < _layers.Count; i++)
        {
            var layer = _layers[i];
            if (!layer.Visible)
            {
                continue;
            }

            var bounds = layer.Bounds.Intersect(screen);
            if (bounds.Width <= 0 || bounds.Height <= 0)
            {
                continue;
            }

            occluders.Clear();
            for (int j = i + 1; j < _layers.Count; j++)
            {
                var above = _layers[j];
                if (!above.Visible || !above.Opaque)
                {
                    continue;
                }

                var occluder = above.Bounds.Intersect(screen);
                if (occluder.Width > 0 && occluder.Height > 0)
                {
                    occluders.Add(occluder);
                }
            }

            frags.Clear();
            frags.Add(bounds);
            for (int k = 0; k < occluders.Count && frags.Count > 0; k++)
            {
                SubtractAll(frags, occluders[k]);
            }

            // ENG6 #277 (TGui #5360 pattern): a fully-covered opaque overlapped
            // sibling skips drawing entirely. Layers carry no dirty state, so
            // the TGui ClearNeedsDraw step is vacuous here — the culled layer
            // simply never paints this frame and stays clean by construction.
            if (frags.Count == 0)
            {
                continue;
            }

            for (int f = 0; f < frags.Count; f++)
            {
                // #1204 (compose popup primitive): Ratatui Clear as a pipeline
                // step, not a widget — an opaque floater blanks its visible
                // fragments before content paints, so sparse popovers (border
                // + a few rows) never leak panel cells through.
                if (layer.Opaque)
                {
                    OverlayPopup.Clear(buffer, frags[f]);
                }

                layer.Paint(buffer, frags[f]);
            }
        }
    }

    /// <summary>
    /// Top-down hit-test: the topmost visible, non-<see cref="IOverlayLayer.HitTransparent"/>
    /// layer containing (<paramref name="col"/>, <paramref name="row"/>) wins, or null.
    /// While a modal barrier is active, a point outside the topmost modal returns
    /// null so the host treats click-outside as an explicit no-op instead of
    /// reaching the panels beneath.
    /// </summary>
    public IOverlayLayer? HitTest(int col, int row)
    {
        IOverlayLayer? modal = TopModal;
        for (int i = _layers.Count - 1; i >= 0; i--)
        {
            var layer = _layers[i];
            if (!layer.Visible || layer.HitTransparent)
            {
                continue;
            }

            if (layer.Bounds.Contains(col, row))
            {
                return layer;
            }

            if (modal is not null && ReferenceEquals(layer, modal))
            {
                return null;
            }
        }

        return null;
    }

    private static void SubtractAll(List<UIR.Rect> frags, UIR.Rect occluder)
    {
        for (int i = frags.Count - 1; i >= 0; i--)
        {
            var frag = frags[i];
            var cut = frag.Intersect(occluder);
            if (cut.Width <= 0 || cut.Height <= 0)
            {
                continue;
            }

            frags.RemoveAt(i);
            // Left strip (full height).
            if (cut.X > frag.X)
            {
                frags.Add(new UIR.Rect(frag.X, frag.Y, cut.X - frag.X, frag.Height));
            }

            // Right strip (full height).
            if (cut.Right < frag.Right)
            {
                frags.Add(new UIR.Rect(cut.Right, frag.Y, frag.Right - cut.Right, frag.Height));
            }

            // Top strip (between the cut's horizontal edges).
            if (cut.Y > frag.Y)
            {
                frags.Add(new UIR.Rect(cut.X, frag.Y, cut.Width, cut.Y - frag.Y));
            }

            // Bottom strip (between the cut's horizontal edges).
            if (cut.Bottom < frag.Bottom)
            {
                frags.Add(new UIR.Rect(cut.X, cut.Bottom, cut.Width, frag.Bottom - cut.Bottom));
            }
        }
    }
}

/// <summary>
/// Ratatui Clear-popup pattern for overlay floaters (ENG4 #275): a popup first
/// blanks its footprint with <see cref="Clear"/> (the Ratatui <c>Clear</c>
/// widget — no ghost text from panels beneath), then paints its widget inside
/// <see cref="CenteredRect"/>-computed bounds. PRIM2c dialog/toast layers use
/// these helpers when they seat on the <see cref="OverlayStack"/>.
/// </summary>
public static class OverlayPopup
{
    /// <summary>
    /// Centers a <paramref name="width"/>×<paramref name="height"/> popup inside
    /// <paramref name="screen"/> (Ratatui <c>centered_rect</c> pattern).
    /// Oversized requests clamp to the screen; non-positive sizes yield an
    /// empty rect.
    /// </summary>
    public static UIR.Rect CenteredRect(UIR.Rect screen, int width, int height)
    {
        int w = Math.Min(width, screen.Width);
        int h = Math.Min(height, screen.Height);
        if (w <= 0 || h <= 0)
        {
            return default;
        }

        return new UIR.Rect(
            screen.X + ((screen.Width - w) / 2),
            screen.Y + ((screen.Height - h) / 2),
            w,
            h);
    }

    /// <summary>
    /// Blanks <paramref name="rect"/> to empty cells (Ratatui <c>Clear</c>).
    /// Clipped to the viewport by <see cref="ScreenBuffer.Fill"/>.
    /// </summary>
    public static void Clear(UIR.ScreenBuffer buffer, UIR.Rect rect)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        buffer.Fill(rect, UIR.Cell.From(new Rune(' '), new UIR.CellStyle(bg: GenericPalette.Background)));
    }
}
