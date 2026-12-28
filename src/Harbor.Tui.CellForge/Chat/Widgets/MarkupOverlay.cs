using System.Text;
using Ensure = Harbor.Abstractions.Extensions.Ensure;
using Harbor.Tui.CellForge.Input;
using Harbor.Tui.CellForge.Layout;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Ui.App.State;
namespace Harbor.Tui.CellForge.Widgets;

/// <summary>
/// Screenshot-markup overlay (KILLER_FEATURES §2.7 Feature 14, issue #400
/// slice 1/2): keyboard- and mouse-driven annotation over the image row the
/// viewer opened, with the session living in the store, not here.
/// <para><b>Contract.</b> Modal and opaque — it occludes the chat beneath it
/// and forms an input barrier, so keys never reach the agent while it is open:
/// the host checks <see cref="Visible" /> and calls <see cref="HandleKey" />
/// directly in <c>ReplInputLoop.HandleKeyAsync</c>, then swallows the rest.
/// That is the same object <see cref="MarkupOverlayLayer" /> wraps, and the
/// layer's <c>OnKey</c> forwards to this same handler for stack consumers;
/// the host keeps the direct call because it dispatches the returned store
/// message. <c>Sync</c> adopts the store snapshot each frame; the overlay keeps
/// no session of its own, so closing it restores the feed by construction —
/// the host re-applies the scroll the state snapshotted at open.</para>
/// <para><b>Honest wireframe.</b> The overlay does not repaint the source
/// bitmap (paint-time file I/O is forbidden, and the store carries paths, not
/// bytes). It draws the aspect-fitted image box plus the annotations as cell
/// wireframes over it; the bake step composites the same model onto the real
/// pixels. A live-bitmap backdrop is slice-2 work.</para>
/// </summary>
public sealed class MarkupOverlay
{
    /// <summary>Smallest viewport the overlay will paint into.</summary>
    public const int MinWidth = 20;

    /// <summary>Smallest viewport height the overlay will paint into.</summary>
    public const int MinHeight = 6;

    /// <summary>Keyboard nudge step in unit space (arrows move / resize).</summary>
    public const double KeyStep = 0.05;

    private readonly MarkupOverlayComponent _component = new();
    private MarkupOverlayState _snapshot = MarkupOverlayState.Closed;

    internal int LayoutBuildsForTests => _component.LayoutBuilds;

    /// <summary>Store snapshot adopted on the last <see cref="Sync" /> (closed until the first open).</summary>
    public MarkupOverlayState Snapshot => _snapshot;

    /// <summary>Whether the overlay is up and must occlude the chat.</summary>
    public bool Visible => _snapshot.IsOpen;

    /// <summary>Adopts the store snapshot. Called every frame; the overlay never edits it.</summary>
    public void Sync(MarkupOverlayState snapshot) => _snapshot = snapshot ?? MarkupOverlayState.Closed;

    /// <summary>
    /// Routes a decoded key to a store message. Null means "not a markup
    /// gesture" — the host still swallows the key (the barrier contract:
    /// panels beneath starve) but dispatches nothing. Release events are
    /// never gestures. Ctrl+S is the host's save chord and Ctrl+Enter its
    /// send chord (issue #402); both are deliberately NOT claimed here: the
    /// reducer is pure, so saving and sending stay host effects
    /// (see the save/send paths in the REPL loop).
    /// </summary>
    public HarborAppMsg? HandleKey(in KeyEvent key)
    {
        if (!Visible)
        {
            return null;
        }

        if (key.EventType == KeyEventType.Release)
        {
            return null;
        }

        var markup = _snapshot;
        switch (key.Key)
        {
            case KeyCode.Escape:
                return new HarborAppMsg.CloseMarkup();
            case KeyCode.Enter:
                return new HarborAppMsg.MarkupPlace();
            case KeyCode.Tab when key.Modifiers.IsUnmodified():
                return new HarborAppMsg.MarkupSelectNext();
            case KeyCode.Up:
                return ShiftDown(key.Modifiers)
                    ? new HarborAppMsg.MarkupResize(0, -KeyStep)
                    : MoveOrCursor(0, -KeyStep);
            case KeyCode.Down:
                return ShiftDown(key.Modifiers)
                    ? new HarborAppMsg.MarkupResize(0, KeyStep)
                    : MoveOrCursor(0, KeyStep);
            case KeyCode.Left:
                return ShiftDown(key.Modifiers)
                    ? new HarborAppMsg.MarkupResize(-KeyStep, 0)
                    : MoveOrCursor(-KeyStep, 0);
            case KeyCode.Right:
                return ShiftDown(key.Modifiers)
                    ? new HarborAppMsg.MarkupResize(KeyStep, 0)
                    : MoveOrCursor(KeyStep, 0);
            case KeyCode.Delete:
                return new HarborAppMsg.MarkupDeleteSelected();
            case KeyCode.Backspace:
                return markup.PendingText.Length > 0 && markup.ActiveTool == MarkupKind.Text
                    ? new HarborAppMsg.MarkupSetPendingText(markup.PendingText[..^1])
                    : new HarborAppMsg.MarkupDeleteSelected();
            case KeyCode.Char:
                return HandleChar(key, markup);
            default:
                return null;
        }
    }

    /// <summary>
    /// Routes a mouse event to a store message using the current viewport's
    /// image box. Null when the overlay is closed, the button is not left, or
    /// the cell falls outside the image box — the host still swallows while
    /// open. Wheel never annotates.
    /// </summary>
    public HarborAppMsg? HandleMouse(in MouseEvent mouse, Rect viewport)
    {
        if (!Visible || mouse.Button != MouseButton.Left)
        {
            return null;
        }

        var box = ComputeBox(viewport);
        var image = ComputeImageRect(box);
        if (image.Width <= 1 || image.Height <= 1)
        {
            return null;
        }

        if (!image.Contains(mouse.Column, mouse.Row))
        {
            return null;
        }

        double x = (double)(mouse.Column - image.X) / (image.Width - 1);
        double y = (double)(mouse.Row - image.Y) / (image.Height - 1);
        return mouse.Type switch
        {
            MouseEventType.Press => new HarborAppMsg.MarkupPressAt(x, y),
            MouseEventType.Click => new HarborAppMsg.MarkupSelectAt(x, y),
            MouseEventType.Drag => new HarborAppMsg.MarkupDragTo(x, y),
            MouseEventType.Release => new HarborAppMsg.MarkupReleaseAt(x, y),
            _ => null,
        };
    }

    /// <summary>
    /// Fullscreen box: the whole viewport when it fits the minimums, default
    /// (empty) otherwise. Single source of truth for <see cref="Paint" /> and
    /// the layer seating.
    /// </summary>
    public Rect ComputeBox(Rect viewport)
    {
        if (viewport.Width < MinWidth || viewport.Height < MinHeight)
        {
            return default;
        }

        return new Rect(viewport.X, viewport.Y, viewport.Width, viewport.Height);
    }

    /// <summary>
    /// The cell box the source image maps into: aspect-fitted (cell aspect
    /// <see cref="ImageBlock.CellAspect" />) into the body area, centred.
    /// Pure, so the paint test and the mouse mapping share it.
    /// </summary>
    public Rect ComputeImageRect(Rect box)
    {
        Rect local = MarkupOverlayComponent.ComputeLocalImageRect(
            _snapshot.SourceWidth,
            _snapshot.SourceHeight,
            box.Width,
            box.Height);
        return local.Width <= 0 || local.Height <= 0
            ? local
            : new Rect(box.X + local.X, box.Y + local.Y, local.Width, local.Height);
    }

    /// <summary>Paints the wireframe overlay: frame, image box, annotations, cursor, footer.</summary>
    public void Paint(ScreenBuffer buffer, Rect viewport)
    {
        Ensure.NotNull(buffer);
        if (!Visible)
        {
            return;
        }

        var box = ComputeBox(viewport);
        if (box.Width < MinWidth || box.Height < MinHeight)
        {
            return;
        }

        if (box.X >= buffer.Cols || box.Y >= buffer.Rows)
        {
            return;
        }

        buffer.Fill(box, Cell.From(new Rune(' '), new CellStyle(bg: ChatPalette.Panel)));
        PanelChrome.PaintBorderBox(buffer, box, BoxStyle.SquareFrame);
        CellLayout<MarkupOverlayAction> layout = _component.Layout(
            new MarkupOverlayProps(_snapshot, box.Height),
            box.Width);
        layout.Paint(buffer, box);
    }

    private HarborAppMsg? HandleChar(in KeyEvent key, MarkupOverlayState markup)
    {
        if (key.Modifiers.IsCommandModifier())
        {
            // Ctrl+R redoes; every other command chord belongs to the host keymap.
            string chord = key.Character.ToString();
            if ((key.Modifiers & KeyModifiers.Ctrl) != 0 && (chord == "r" || chord == "R"))
            {
                return new HarborAppMsg.MarkupRedo();
            }

            return null;
        }

        string text = key.Character.ToString();
        switch (text)
        {
            case "u":
                return new HarborAppMsg.MarkupUndo();
            case "q" when markup.ActiveTool != MarkupKind.Text:
                // Second dismiss gesture (the viewer closes on q too); while
                // the text tool is armed every printable feeds the buffer.
                return new HarborAppMsg.CloseMarkup();
            case "1":
                return new HarborAppMsg.MarkupSelectTool(MarkupKind.Arrow);
            case "2":
                return new HarborAppMsg.MarkupSelectTool(MarkupKind.Rectangle);
            case "3":
                return new HarborAppMsg.MarkupSelectTool(MarkupKind.Text);
            case "n":
            case " ":
                return new HarborAppMsg.MarkupPlace();
            default:
                if (markup.ActiveTool == MarkupKind.Text && IsTypable(key.Character))
                {
                    return new HarborAppMsg.MarkupSetPendingText(markup.PendingText + text);
                }

                return null;
        }
    }

    private HarborAppMsg MoveOrCursor(double dx, double dy) =>
        _snapshot.Model.SelectedId is not null
            ? new HarborAppMsg.MarkupNudge(dx, dy)
            : new HarborAppMsg.MarkupMoveCursor(dx, dy);

    private static bool ShiftDown(KeyModifiers modifiers) => (modifiers & KeyModifiers.Shift) != 0;

    private static bool IsTypable(Rune rune)
    {
        if (Rune.IsControl(rune))
        {
            return false;
        }

        // DEL and the C1 block are not text even though some land in Char keys.
        int value = rune.Value;
        return value != 0x7F && (value < 0x80 || value >= 0xA0);
    }

}
