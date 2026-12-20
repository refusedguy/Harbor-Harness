using CSharpFunctionalExtensions;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Ui.Framework.Panels;
// Alias, not a namespace import: the engine Input namespace and the Rendering
// Input namespace both declare IsCommandModifier(ConsoleModifiers), and this
// file's legacy HandleKey calls it on ConsoleKeyInfo.Modifiers (#833).
using KeyLegendInput = Harbor.Tui.CellForge.Input;

namespace Harbor.Tui.CellForge.Widgets;

/// <summary>
/// Passive context for the which-key help overlay (PRIM11, #306): which panel
/// is focused and which overlay sits on top of the z-stack. Pure data — the
/// overlay renders it, never routes keys (keymap logic stays in
/// <c>ChatKeyMap</c> / <c>HelpKeymap</c>, untouched).
/// </summary>
public sealed record WhichKeyContext(string? FocusedPanelId, string? ActiveOverlayId);

/// <summary>
/// One leader-chord row for the which-key panel (opencode steal O6, #1175):
/// the group it belongs to (session / panel / diff …), the single chord
/// character after the leader, and what it does. The host pushes its live
/// <see cref="LeaderKeyRouter"/> bindings here via
/// <see cref="WhichKeyHelpOverlay.SetLeaderBindings"/> — the overlay never
/// reads the router itself, so it stays a pure render surface.
/// </summary>
public sealed record LeaderEntry(string Group, char Chord, string Description);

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

    // ONE source of truth for "no context was supplied". Was a bare `WhichKeyContext?`
    // that three members each re-derived from, so `Show(null)` produced a shown
    // overlay whose Context was null while HasContext asked a different question
    // (#592). Maybe makes the absence explicit at every read, and `Context` below is
    // the only projection of it — HasContext and BuildLines both read through that.
    private Maybe<WhichKeyContext> _context;

    private bool _shown;

    // ── leader groups + pending preview (opencode steal O6, #1175) ──────
    // The host mirrors its LeaderKeyRouter bindings here (grouped rows) and
    // the in-flight chord while the router is armed (pending preview). Both
    // default to empty/absent so hidden paint and the no-context goldens stay
    // byte-identical until the host supplies them.
    private readonly List<LeaderEntry> _leader = new();
    private char? _pendingChord;

    // #2325: the hotkey rows and the dismiss hint can come from the bindings
    // registry instead of HelpKeymap's curated strings. Null keeps the legacy
    // rendering byte-identical for hosts that have not supplied a legend.
    private Maybe<KeyLegendInput.KeyLegend> _legend;

    /// <summary>
    ///     The single authority on "did the host show this overlay?". The layer's
    ///     <see cref="WhichKeyHelpOverlayLayer.Visible" /> used to be a second,
    ///     independent answer (shown AND big enough to fit), so a shown overlay
    ///     reported <c>Visible == false</c> on a small terminal and the host could not
    ///     tell a geometry problem from a state problem. That is now
    ///     <see cref="WhichKeyHelpOverlayLayer.HasRoom" />, named for what it answers.
    /// </summary>
    public bool IsShown => _shown;

    /// <summary>Alias of <see cref="IsShown" />, kept for the existing caller surface.</summary>
    public bool Visible => _shown;

    /// <summary>
    ///     Host-supplied context. <see cref="Maybe{T}.None" /> when the host showed the
    ///     overlay with no context — a real, expected state, not a missing value.
    /// </summary>
    public Maybe<WhichKeyContext> Context => _context;

    /// <summary>
    ///     True when the context section has something to print: a context was supplied
    ///     AND it names a focused panel or an active overlay. Derived from
    ///     <see cref="Context" /> rather than re-deriving the lookup.
    /// </summary>
    public bool HasContext
    {
        get
        {
            Maybe<WhichKeyContext> context = Context;
            if (context.HasNoValue)
            {
                return false;
            }

            WhichKeyContext value = context.Value;
            return !string.IsNullOrEmpty(value.FocusedPanelId) ||
                   !string.IsNullOrEmpty(value.ActiveOverlayId);
        }
    }

    public void Show(WhichKeyContext? context = null)
    {
        _context = Maybe.From(context);
        _shown = true;
    }

    /// <summary>
    ///     Dismiss. The context is deliberately NOT cleared: a host primes it with
    ///     <see cref="SetContext" /> while hidden and then hands it to
    ///     <see cref="Show(WhichKeyContext?)" />. The shown flag is the state; the context
    ///     is content. Note that <see cref="Show(WhichKeyContext?)" /> assigns its argument
    ///     unconditionally, so calling it with no argument clears the primed context — that
    ///     is pre-existing behaviour, not something this wave changed.
    /// </summary>
    public void Hide()
    {
        _shown = false;
    }

    public void SetContext(WhichKeyContext? context) => _context = Maybe.From(context);

    /// <summary>
    /// Mirrors the host's live leader bindings as grouped which-key rows.
    /// Null clears. The overlay copies the rows — later router rebinds need
    /// another call, which keeps the render surface pure (no router read).
    /// </summary>
    public void SetLeaderBindings(IEnumerable<LeaderEntry>? entries)
    {
        _leader.Clear();
        if (entries is null)
        {
            return;
        }

        foreach (var entry in entries)
        {
            if (entry is not null)
            {
                _leader.Add(entry);
            }
        }
    }

    /// <summary>Grouped leader rows mirrored from the host (empty until <see cref="SetLeaderBindings"/>).</summary>
    public IReadOnlyList<LeaderEntry> LeaderBindings => _leader;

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

    /// <summary>
    /// Stages the in-flight chord for the pending preview (the router is
    /// armed and waiting for this chord). Null clears — no preview.
    /// </summary>
    public void SetPending(char? chord) => _pendingChord = chord is null
        ? null
        : char.ToLowerInvariant(chord.Value);

    /// <summary>In-flight chord awaiting resolution (None when the router is not armed).</summary>
    public Maybe<char> PendingChord => _pendingChord.HasValue
        ? Maybe<char>.From(_pendingChord.Value)
        : Maybe<char>.None;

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

        if (key.Key == KeyCode.Escape)
        {
            Hide();
            return true;
        }

        if (key.Key == KeyCode.Char && key.Character.Value == '?' && !key.Modifiers.IsCommandModifier())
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

        int longest = 0;
        foreach (string line in BuildLines(int.MaxValue))
        {
            int cells = UnicodeWidth.Width(line);
            if (cells > longest)
            {
                longest = cells;
            }
        }

        int availW = Math.Max(0, viewport.Width - 2);
        int availH = Math.Max(0, viewport.Height - 2);
        int width = Math.Min(Math.Clamp(longest + Chrome, MinWidth, MaxWidth), Math.Max(1, availW));
        int innerW = Math.Max(0, width - Chrome);
        int count = BuildLines(innerW).Count;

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
        var lines = BuildLines(innerW);
        int rows = Math.Min(lines.Count, box.Height - 2);
        List<string> visible = lines;
        if (lines.Count > rows)
        {
            // O6 (#1175) added grouped leader rows below the hotkey table, so a
            // populated overlay no longer fits an 80x24 frame: the old head-cut
            // dropped the trailing "Press ? to close." first. The dismiss hint
            // and the leader/context/pending tail are the overlay's point; the
            // truncatable middle is the hotkey table (BuildLines order: title,
            // separator, "Hotkeys", hotkey rows, then the tail). Drop hotkey
            // rows first and pin the tail.
            const int HotStart = 3;
            int hotEnd = HotStart;
            while (hotEnd < lines.Count && lines[hotEnd].Length > 0)
            {
                hotEnd++;
            }

            int tailCount = lines.Count - hotEnd;
            int keepHot = rows - HotStart - tailCount;
            if (hotEnd < lines.Count && keepHot >= 0)
            {
                visible = new List<string>(rows);
                for (int i = 0; i < HotStart + keepHot; i++)
                {
                    visible.Add(lines[i]);
                }

                for (int i = hotEnd; i < lines.Count; i++)
                {
                    visible.Add(lines[i]);
                }
            }
            else
            {
                // Even the tail does not fit: pin the footer, show the head.
                visible = new List<string>(rows);
                for (int i = 0; i < rows - 1; i++)
                {
                    visible.Add(lines[i]);
                }

                visible.Add(lines[^1]);
            }
        }

        for (int i = 0; i < visible.Count; i++)
        {
            buffer.SetText(box.X + 2, box.Y + 1 + i, visible[i], StyleFor(i, visible[i]));
        }

        if (lines.Count > rows && rows > 0)
        {
            // The box is capped at MaxHeight, so a long hotkey table plus leader
            // rows can overflow it — and the clipped line is the dismiss footer,
            // the one line that must stay reachable. It takes the last row.
            buffer.SetText(box.X + 2, box.Y + 1 + rows - 1, lines[^1], StyleFor(rows - 1, lines[^1]));
        }
    }

    internal List<string> BuildLines(int innerWidth)
    {
        var lines = new List<string>((_legend.HasValue ? _legend.Value.Rows.Count : HelpKeymap.Rows.Count) + 8);
        lines.Add("Which-key — hotkeys");
        lines.Add(new string('─', Math.Clamp(innerWidth == int.MaxValue ? 48 : innerWidth, 8, 48)));
        lines.Add("Hotkeys");
        if (_legend.HasValue)
        {
            // #2325: rows come from the bindings registry, so a rebind or a
            // hidden binding changes this table without editing this file.
            foreach (KeyLegendInput.KeyLegendRow row in _legend.Value.Rows)
            {
                lines.Add($"  {row.Key,-12} {row.Description}");
            }
        }
        else
        {
            foreach (HelpKeymap.Entry hotkey in HelpKeymap.Rows)
            {
                lines.Add($"  {hotkey.Key,-12} {hotkey.Description}");
            }
        }

        // Read through Context, not the backing field: the render path and the public
        // surface now look at one value, so a future state change cannot leave them
        // disagreeing about whether a context exists.
        Maybe<WhichKeyContext> context = Context;
        if (context.HasValue)
        {
            WhichKeyContext value = context.Value;
            bool hasFocus = !string.IsNullOrEmpty(value.FocusedPanelId);
            bool hasOverlay = !string.IsNullOrEmpty(value.ActiveOverlayId);
            if (hasFocus || hasOverlay)
            {
                lines.Add(string.Empty);
                lines.Add("Context");
                if (hasFocus)
                {
                    lines.Add($"  focus   {value.FocusedPanelId}");
                }

                if (hasOverlay)
                {
                    lines.Add($"  overlay {value.ActiveOverlayId}");
                }
            }
        }

        if (_leader.Count > 0)
        {
            lines.Add(string.Empty);
            lines.Add("Leader");
            string? currentGroup = null;
            foreach (LeaderEntry entry in _leader)
            {
                if (!string.Equals(currentGroup, entry.Group, StringComparison.Ordinal))
                {
                    currentGroup = entry.Group;
                    lines.Add($"  {currentGroup}");
                }

                lines.Add($"    ctrl+x {entry.Chord}  {entry.Description}");
            }
        }

        if (_pendingChord.HasValue)
        {
            lines.Add(string.Empty);
            lines.Add($"  pending ctrl+x {_pendingChord.Value} …");
        }

        if (_legend.HasNoValue)
        {
            // Legacy path: unchanged so goldens and no-legend hosts stay exact.
            lines.Add(string.Empty);
            lines.Add("Press ? to close.");
        }
        else if (_legend.Value.Hint.Length > 0)
        {
            // Registry-derived footer. The key AND the label come from the
            // help binding; an unbound help action prints no footer at all
            // rather than inventing one here.
            lines.Add(string.Empty);
            lines.Add(_legend.Value.Hint);
        }

        if (innerWidth != int.MaxValue)
        {
            for (int i = 0; i < lines.Count; i++)
            {
                lines[i] = UnicodeTruncation.Truncate(lines[i], innerWidth, UnicodeTruncation.Ellipsis);
            }
        }

        return lines;
    }

    private static CellStyle StyleFor(int index, string line)
    {
        if (index == 0)
        {
            return PanelChrome.TitleStyle;
        }

        if (line is "Hotkeys" or "Context" or "Leader")
        {
            return new CellStyle(ChatPalette.Text, attrs: StyleAttr.Bold);
        }

        if (line.Length == 0 || line[0] == '─')
        {
            return ChatPalette.Dim;
        }

        return new CellStyle(ChatPalette.Text);
    }
}
