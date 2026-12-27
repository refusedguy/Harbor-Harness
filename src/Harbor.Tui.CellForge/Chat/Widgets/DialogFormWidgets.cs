using Ensure = Harbor.Abstractions.Extensions.Ensure;
using Harbor.Tui.CellForge.Generic.Widgets;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Ui.App.State;

namespace Harbor.Tui.CellForge.Widgets;

/// <summary>
/// SelectList form primitive ([PRIM4], part of #289): single-column option
/// list with palette-style keyboard navigation (Up/Down/PageUp/PageDown/
/// Home/End, clamped — the <see cref="CommandPaletteView"/> list behavior
/// minus the fuzzy query; dialog option sets are enumerated, not searched).
/// Navigation state lives in a <see cref="ListPromptState{T}"/> (SC7, #1215:
/// Single mode, no wrap, no search — this widget is the engine's clamp
/// special case). Scroll state lives in <see cref="ScrollableViewport"/>; the
/// host syncs it to the painted rows via <see cref="SyncViewport"/> (the same
/// Configure+EnsureVisible pattern the palette uses since [PRIM3c]) and paints
/// a <see cref="Scrollbar"/> overlay while overflowing.
///
/// Selection + scroll live outside the widget (#1158, ratatui
/// <c>StatefulWidget</c> analog, same recipe as <c>CommandPaletteView</c>
/// #1407): <see cref="State"/> survives frames and owns the option axis,
/// while this type owns content (options) and geometry. <see
/// cref="Paint(ScreenBuffer, Rect, GenericNavState)"/> renders with any
/// count-compatible state, so two lists can share one. The legacy selection
/// API + <see cref="Paint(ScreenBuffer, Rect)"/> path is unchanged.
/// UI-only state — the overlay seats the rows in the dialog box.
/// </summary>
public sealed class DialogSelectList : IStatefulGenericWidget<GenericNavState>
{
    private readonly List<string> _values = new();
    private ListPromptState<string> _state = ListPromptState<string>.FromValues([]);
    private readonly ScrollableViewport _viewport = new();
    private readonly GenericNavState _navState = new();

    /// <summary>Options in host order (defensive copy).</summary>
    public IReadOnlyList<string> Items => _values;

    /// <summary>Number of options.</summary>
    public int Count => _values.Count;

    /// <summary>
    /// External navigation state (selection + scroll), count-synced with the
    /// options on every <see cref="SetItems"/>. Mutating it directly (e.g. <see
    /// cref="GenericNavState.SelectNext"/>) drives the <see
    /// cref="Paint(ScreenBuffer, Rect, GenericNavState)"/> overload.
    /// </summary>
    public GenericNavState State => _navState;

    /// <summary>Selected index (clamped; -1 when empty).</summary>
    public int SelectedIndex => _state.Index;

    /// <summary>Selected option (empty when none).</summary>
    public string SelectedItem
    {
        get
        {
            return _state.TryGetCurrent(out string? item) && item is not null ? item : string.Empty;
        }
    }

    /// <summary>Scroll viewport over the option rows.</summary>
    public ScrollableViewport Viewport => _viewport;

    /// <summary>Replaces the options (copied; null entries coerce to empty) and resets selection/scroll.</summary>
    public void SetItems(IReadOnlyList<string> items)
    {
        Ensure.NotNull(items);
        _values.Clear();
        for (int i = 0; i < items.Count; i++)
        {
            _values.Add(items[i] ?? string.Empty);
        }
        _state = ListPromptState<string>.FromValues(_values);
        _viewport.SetTotal(_values.Count);
        _viewport.SetOffset(0);
        _navState.SetContent(_values.Count);
    }

    /// <summary>Selects an index (clamped). No-op when empty.</summary>
    public void MoveTo(int index)
    {
        if (_values.Count == 0)
        {
            return;
        }
        _ = _state.MoveTo(index);
        EnsureVisible();
    }

    /// <summary>Moves the selection by a signed delta (clamped, palette-style — no wrap).</summary>
    public void Move(int delta)
    {
        if (_values.Count == 0 || delta == 0)
        {
            return;
        }
        _ = _state.MoveBy(delta);
        EnsureVisible();
    }

    /// <summary>
    /// Syncs the viewport to <paramref name="visibleRows"/> painted rows.
    /// Call from Paint before slicing (the palette does the same).
    /// </summary>
    public void SyncViewport(int visibleRows)
    {
        _viewport.Configure(_values.Count, Math.Max(0, visibleRows));
        EnsureVisible();
    }

    private void EnsureVisible()
    {
        if (_values.Count == 0 || _viewport.ViewportH <= 0)
        {
            return;
        }
        int target = Math.Clamp(_state.Index, 0, _values.Count - 1);
        if (target < _viewport.Offset)
        {
            _viewport.SetOffset(target);
        }
        else if (target >= _viewport.Offset + _viewport.ViewportH)
        {
            _viewport.SetOffset(target - _viewport.ViewportH + 1);
        }
    }

    /// <summary>
    /// Paints the option rows into <paramref name="rect"/> (one row per
    /// option, "› "/"  " marker, "…" ellipsis at <see cref="Rect.Width"/>).
    /// While overflowing, the scrollbar overlay paints on the border column
    /// just past <paramref name="rect"/> (the overlay seats the rows one
    /// column inside the box, as before).
    /// </summary>
    /// <remarks>Legacy path: highlights the widget-local selection, scrolled by the widget-local viewport.</remarks>
    public void Paint(ScreenBuffer buffer, Rect rect) => PaintCore(buffer, rect, null);

    /// <summary>
    /// Paints with an external navigation state (#1158): when <paramref
    /// name="navState"/> is count-compatible (<c>Count == option count</c>)
    /// the highlight and scroll come from it, so one state object can drive
    /// two lists; otherwise falls back to the widget-local selection. The
    /// option axis stays widget-local.
    /// </summary>
    public void Paint(ScreenBuffer buffer, Rect rect, GenericNavState navState)
    {
        Ensure.NotNull(navState);
        PaintCore(buffer, rect, navState);
    }

    private void PaintCore(ScreenBuffer buffer, Rect rect, GenericNavState? navState)
    {
        if (rect.Width <= 0 || rect.Height <= 0 || _values.Count == 0)
        {
            return;
        }
        int selIdx;
        int firstVis;
        bool useExternal;
        if (navState is not null && navState.Count == _values.Count)
        {
            navState.Sync(rect.Height);
            selIdx = navState.Selected;
            firstVis = navState.Offset;
            useExternal = true;
        }
        else
        {
            SyncViewport(rect.Height);
            selIdx = _state.Index;
            firstVis = (int)_viewport.Offset;
            useExternal = false;
        }

        var selectedStyle = PanelChrome.FocusRingStyle;
        // Item priority (ordinary text → picked) lives in StylePriority.
        var itemCatalog = new StyleCatalog(ChatPalette.ToolArgs, Selected: selectedStyle);
        int painted = 0;
        for (int i = firstVis; i < _values.Count && painted < rect.Height; i++)
        {
            bool isPicked = i == selIdx;
            string text = PanelChrome.FitOverlayText((isPicked ? "› " : "  ") + _values[i], rect.Width);
            buffer.SetText(rect.X, rect.Y + painted, text,
                StylePriority.Resolve(itemCatalog, isPicked ? VisualState.Selected : VisualState.None, disabled: false));
            painted++;
        }
        if (_values.Count > rect.Height)
        {
            // Scrollbar overlay on the last column of the list rows only —
            // hidden (buffer untouched) when the content fits. The stateful
            // path reports the same triple without touching Viewport, so a
            // stateful paint leaves the legacy scroll alone.
            if (useExternal)
            {
                _ = Scrollbar.TryPaint(
                    buffer, new Rect(rect.Right, rect.Y, 1, rect.Height),
                    _values.Count, firstVis, rect.Height);
            }
            else
            {
                _ = Scrollbar.TryPaint(buffer, new Rect(rect.Right, rect.Y, 1, rect.Height), _viewport);
            }
        }
    }
}

/// <summary>
/// Radio form primitive ([PRIM4], part of #289): single-row mutually-exclusive
/// option set (the dialog "radio row"). Left/Right (Up/Down are aliases) move
/// with wrap-around — the same cycling idiom dialog buttons use; Enter commits
/// via the host, which reads <see cref="SelectedOption"/>. UI-only state.
/// </summary>
public sealed class DialogRadioGroup
{
    private readonly List<string> _options = new();
    private int _selected;

    /// <summary>Options in host order (defensive copy).</summary>
    public IReadOnlyList<string> Options => _options;

    /// <summary>Number of options.</summary>
    public int Count => _options.Count;

    /// <summary>Selected index (normalized; -1 when empty).</summary>
    public int SelectedIndex => _options.Count == 0 ? -1 : _selected;

    /// <summary>Selected option (empty when none).</summary>
    public string SelectedOption
    {
        get
        {
            int i = SelectedIndex;
            return i < 0 ? string.Empty : _options[i];
        }
    }

    /// <summary>Replaces the options (copied; null entries coerce to empty) and selects <paramref name="selectedIndex"/> (clamped).</summary>
    public void SetOptions(IReadOnlyList<string> options, int selectedIndex = 0)
    {
        Ensure.NotNull(options);
        _options.Clear();
        for (int i = 0; i < options.Count; i++)
        {
            _options.Add(options[i] ?? string.Empty);
        }
        _selected = _options.Count == 0 ? 0 : Math.Clamp(selectedIndex, 0, _options.Count - 1);
    }

    /// <summary>Moves the selection by a signed delta, wrapping around. No-op when empty.</summary>
    public void Move(int delta)
    {
        if (_options.Count == 0 || delta == 0)
        {
            return;
        }
        int n = _options.Count;
        _selected = ((_selected + delta) % n + n) % n;
    }

    /// <summary>Selects an index (clamped). No-op when empty.</summary>
    public void MoveTo(int index)
    {
        if (_options.Count == 0)
        {
            return;
        }
        _selected = Math.Clamp(index, 0, _options.Count - 1);
    }
}

/// <summary>
/// Multiline TextInput form primitive ([PRIM4], part of #289): the
/// <see cref="PromptBuffer"/> editor (same engine as the composer) behind a
/// dialog-owned facade. Holds embedded newlines (multiline prefill, paste,
/// kitty Shift+Enter); plain Enter still submits — the uniform dialog contract
/// (hosts own the commit gesture, as the onboarding controller does) — while cursor
/// keys navigate lines. UI-only state.
/// </summary>
public sealed class DialogMultilineInput
{
    private readonly Func<DialogUiState> _getState;

    /// <summary>Read-only facade over the renderer-neutral dialog editor buffer.</summary>
    public DialogMultilineInput(Func<DialogUiState> getState)
    {
        _getState = getState ?? throw new ArgumentNullException(nameof(getState));
    }

    /// <summary>Current text (may contain embedded newlines).</summary>
    public string Text => _getState().Editor.Text;

    /// <summary>Number of logical lines (1 + embedded newlines).</summary>
    public int LineCount => _getState().Editor.LineCount;

    /// <summary>UTF-16 caret offset.</summary>
    public int Cursor => _getState().Editor.Cursor;
}
