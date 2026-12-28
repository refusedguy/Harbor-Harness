using System.Collections.Immutable;
using CSharpFunctionalExtensions;
using Harbor.Tui.CellForge.Layout;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Ui.App.Overlays;
using Harbor.Ui.App.Panels;
// Alias, not a namespace import: the engine Input namespace and the Rendering
// Input namespace both declare IsCommandModifier(ConsoleModifiers), and this
// file's legacy HandleKey calls it on ConsoleKeyInfo.Modifiers (#833).
using KeyLegendInput = Harbor.Tui.CellForge.Input;

namespace Harbor.Tui.CellForge.Widgets;

/// <summary>
/// Context-aware which-key help overlay (PRIM11, crush ctrl+g / codex
/// ?-overlay pattern): a centered modal for the PRIM2a z-stack rendering the
/// shared <see cref="HelpKeymap"/> rows read-only plus a context section
/// naming the focused panel and the active overlay when the host supplies
/// them. Mirrors the <c>DialogOverlay</c> modal language (rounded box, panel
/// fill, accent title) without touching it.
/// Hidden paint is a no-op so steady-state frames and goldens stay
/// byte-identical until the host shows it.
/// Not thread-safe: show/hide/paint on the render thread only.
/// </summary>
public sealed class WhichKeyHelpOverlay
{
    public const int MinWidth = 20;
    public const int MaxWidth = 72;
    public const int MinHeight = 5;
    public const int MaxHeight = 30;
    private const int Padding = 1;
    private const int Chrome = 2 + (Padding * 2);

    // Shown flag, context, leader rows and pending chord live in the
    // renderer-neutral WhichKeyUiState (ADR-088 S10); this overlay keeps only
    // the renderer-local legend binding and paint.
    private WhichKeyUiState _state = WhichKeyUiState.Empty;
    private readonly WhichKeyHelpComponent _paintComponent = new();
    private readonly WhichKeyHelpComponent _measureComponent = new();

    // #2325: the hotkey rows and the dismiss hint can come from the bindings
    // registry instead of HelpKeymap's curated strings. Null keeps the legacy
    // rendering byte-identical for hosts that have not supplied a legend.
    private Maybe<KeyLegendInput.KeyLegend> _legend;

    private void Apply(WhichKeyMsg message) => _state = WhichKeyReducer.Reduce(_state, message);

    /// <summary>
    ///     The single authority on "did the host show this overlay?". The layer's
    ///     <see cref="WhichKeyHelpOverlayLayer.Visible" /> used to be a second,
    ///     independent answer (shown AND big enough to fit), so a shown overlay
    ///     reported <c>Visible == false</c> on a small terminal and the host could not
    ///     tell a geometry problem from a state problem. That is now
    ///     <see cref="WhichKeyHelpOverlayLayer.HasRoom" />, named for what it answers.
    /// </summary>
    public bool IsShown => _state.IsShown;

    /// <summary>Alias of <see cref="IsShown" />, kept for the existing caller surface.</summary>
    public bool Visible => _state.IsShown;

    /// <summary>
    ///     Host-supplied context. <see cref="Maybe{T}.None" /> when the host showed the
    ///     overlay with no context — a real, expected state, not a missing value.
    /// </summary>
    public Maybe<WhichKeyContext> Context => _state.Context;

    /// <summary>
    ///     True when the context section has something to print: a context was supplied
    ///     AND it names a focused panel or an active overlay. Derived from
    ///     <see cref="Context" /> rather than re-deriving the lookup.
    /// </summary>
    public bool HasContext => _state.HasContext;

    public void Show(WhichKeyContext? context = null) => Apply(new WhichKeyMsg.Show(context));

    /// <summary>
    ///     Dismiss. The context is deliberately NOT cleared: a host primes it with
    ///     <see cref="SetContext" /> while hidden and then hands it to
    ///     <see cref="Show(WhichKeyContext?)" />. The shown flag is the state; the context
    ///     is content. Note that <see cref="Show(WhichKeyContext?)" /> assigns its argument
    ///     unconditionally, so calling it with no argument clears the primed context — that
    ///     is pre-existing behaviour, not something this wave changed.
    /// </summary>
    public void Hide() => Apply(new WhichKeyMsg.Hide());

    public void SetContext(WhichKeyContext? context) => Apply(new WhichKeyMsg.SetContext(context));

    /// <summary>
    /// Mirrors the host's live leader bindings as grouped which-key rows.
    /// Null clears. The overlay copies the rows — later router rebinds need
    /// another call, which keeps the render surface pure (no router read).
    /// </summary>
    public void SetLeaderBindings(IEnumerable<LeaderEntry>? entries)
    {
        var builder = ImmutableArray.CreateBuilder<LeaderEntry>();
        if (entries is not null)
        {
            foreach (LeaderEntry entry in entries)
            {
                if (entry is not null)
                {
                    builder.Add(entry);
                }
            }
        }

        Apply(new WhichKeyMsg.SetLeaderBindings(builder.ToImmutable()));
    }

    /// <summary>Grouped leader rows mirrored from the host (empty until <see cref="SetLeaderBindings"/>).</summary>
    public IReadOnlyList<LeaderEntry> LeaderBindings => _state.LeaderBindings;

    /// <summary>
    /// Supplies the registry-derived legend (#2325): its rows replace the
    /// hardcoded <see cref="HelpKeymap"/> hotkey table and its <c>Hint</c>
    /// replaces the "Press ? to close." footer.
    /// Null restores the legacy rendering. The overlay only renders the data —
    /// the '?' key is still gated here by <see cref="HandleKey"/>, the site
    /// declared in KeyGateFamilyRules (#833), so no new gate site is added.
    /// </summary>
    public void SetLegend(KeyLegendInput.KeyLegend? legend) => _legend = Maybe.From(legend);

    /// <summary>The registry-derived legend in use; None on the legacy path (#592).</summary>
    public Maybe<KeyLegendInput.KeyLegend> Legend => _legend;

    private KeyLegendInput.KeyLegend? LegendValue => _legend.HasValue ? _legend.Value : null;

    internal int LayoutBuildsForTests => _paintComponent.LayoutBuilds;

    internal int MeasureBuildsForTests => _measureComponent.LayoutBuilds;

    /// <summary>
    /// Stages the in-flight chord for the pending preview (the router is
    /// armed and waiting for this chord). Null clears — no preview.
    /// </summary>
    public void SetPending(char? chord) => Apply(new WhichKeyMsg.SetPending(chord));

    /// <summary>In-flight chord awaiting resolution (None when the router is not armed).</summary>
    public Maybe<char> PendingChord => _state.PendingChord;

    /// <summary>
    /// Overlay-local dismissal (Esc / '?'), mirroring
    /// <c>DialogOverlay.HandleKey</c>. Anything else passes through untouched —
    /// chord resolution stays with the host keymap.
    /// </summary>
    public bool HandleKey(ConsoleKeyInfo key)
    {
        if (!IsShown)
        {
            return false;
        }

        if (key.Key == ConsoleKey.Escape)
        {
            Hide();
            return true;
        }

        if (key.KeyChar == '?')
        {
            // #833: a chord is not a dismissal. The gate is the ConsoleModifiers
            // overload of the same rule the kitty path uses — and it admits
            // Shift, because `?` IS a shifted rune, so a strict "no modifiers"
            // gate would refuse this overlay's own dismiss key.
            if (key.Modifiers.IsCommandModifier())
            {
                return false;
            }

            Hide();
            return true;
        }

        return false;
    }

    /// <summary>
    /// Decoded-key twin of <see cref="HandleKey(ConsoleKeyInfo)"/>: Esc and '?'
    /// dismiss, release events apply nothing, and command chords pass through.
    /// </summary>
    public bool HandleKey(in KeyEvent key)
    {
        if (!IsShown || key.EventType == KeyEventType.Release)
        {
            return false;
        }

        if (!WhichKeyHelpComponent.TryRoute(in key, out WhichKeyAction action))
        {
            return false;
        }

        if (action == WhichKeyAction.Dismiss)
        {
            Hide();
            return true;
        }

        return false;
    }

    /// <summary>
    /// Single source of truth for the centered box: content-measured width
    /// clamped to <c>MinWidth..MaxWidth</c> and the viewport, height from the
    /// truncated line count. Never escapes the viewport.
    /// </summary>
    public Rect ComputeBox(Rect viewport)
    {
        if (viewport.Width <= 0 || viewport.Height <= 0)
        {
            return default;
        }

        CellLayout<WhichKeyAction> measure = _measureComponent.Layout(
            new WhichKeyProps(_state, LegendValue, int.MaxValue),
            int.MaxValue);
        int longest = 0;
        for (int i = 0; i < measure.Spans.Count; i++)
        {
            int cells = UnicodeWidth.Width(measure.Spans[i].Text);
            if (cells > longest)
            {
                longest = cells;
            }
        }

        int availW = Math.Max(0, viewport.Width - 2);
        int availH = Math.Max(0, viewport.Height - 2);
        int width = Math.Min(Math.Clamp(longest + Chrome, MinWidth, MaxWidth), Math.Max(1, availW));
        int innerW = Math.Max(0, width - Chrome);
        int count = measure.Height;

        int height = Math.Min(Math.Clamp(count + 2, MinHeight, MaxHeight), Math.Max(1, availH));
        int x = viewport.X + Math.Max(0, (viewport.Width - width) / 2);
        int y = viewport.Y + Math.Max(0, (viewport.Height - height) / 2);
        return new Rect(x, y, width, height);
    }

    /// <summary>
    /// Paints the modal centered inside <paramref name="viewport"/> (typically
    /// the full screen). No-op when hidden or the box drops below minimums.
    /// </summary>
    public void Paint(ScreenBuffer buffer, Rect viewport)
    {
        Harbor.Abstractions.Extensions.Ensure.NotNull(buffer);
        if (!IsShown)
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

        OverlayBackdrop.DimOutside(buffer, viewport, box);
        PanelChrome.PaintBorderBox(buffer, box);

        int innerW = box.Width - Chrome;
        CellLayout<WhichKeyAction> layout = _paintComponent.Layout(
            new WhichKeyProps(_state, LegendValue, box.Height - 2),
            innerW);
        if (layout.Height <= 0)
        {
            return;
        }

        layout.Paint(buffer, new Rect(box.X + 2, box.Y + 1, innerW, layout.Height));
    }
}
