using System.Globalization;
using System.Text;
using CSharpFunctionalExtensions;
using Harbor.Tui.CellForge.Generic.Widgets;
using Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Widgets;

/// <summary>
///     Unified model picker: provider rail with live counts on the left, a flat
///     model table on the right, and a free-only toggle and search in the
///     header. Global (all providers) is always the first view; provider,
///     recent and favorite scopes narrow it without hiding the provider
///     column. Selection + application stay with the host callbacks.
/// </summary>
public sealed class ModelPickerOverlay
{
    /// <summary>Modal width floor; narrower terminals promote the picker to a full page.</summary>
    public const int MinModalWidth = 100;

    /// <summary>Maximum modal width.</summary>
    public const int MaxWidth = 124;

    /// <summary>Minimum viewport height for a centered modal.</summary>
    public const int MinModalHeight = 14;

    private const int Padding = 1;
    private static readonly string[] SpinnerFrames = ["⠋", "⠙", "⠹", "⠸", "⠼", "⠴", "⠦", "⠧", "⠇", "⠏"];

    private readonly ModelPickerCatalogState _state = new();
    private readonly List<(Rect Rect, int Index)> _railHits = [];
    private readonly List<(Rect Rect, int Index)> _rowHits = [];

    private Rect _lastBox;
    private Rect _freeToggleHit;

    internal ModelPickerCatalogState State => _state;

    /// <summary>True while the picker is up.</summary>
    public bool Visible { get; private set; }

    /// <summary>Whether the footer keyboard hints are painted.</summary>
    public bool ShowHints { get; set; } = true;

    /// <summary>Raised after a row is chosen and the picker closes.</summary>
    public Action<ModelPickerModel> OnSelect { get; set; } = static _ => { };

    /// <summary>Raised when the picker closes without a selection.</summary>
    public Action OnClose { get; set; } = static () => { };

    /// <summary>Raised from the error state when the user asks to retry.</summary>
    public Action OnRetry { get; set; } = static () => { };

    /// <summary>Opens the picker in the global view while the catalogue is loading.</summary>
    public void ShowLoading(
        IReadOnlyList<ModelPickerProviderInfo>? providers,
        string currentProviderId = "",
        string currentModelId = "")
    {
        Visible = true;
        _state.ShowLoading(providers, currentProviderId, currentModelId);
    }

    /// <summary>Opens the picker in the global view over a loaded catalogue.</summary>
    public void Show(
        IReadOnlyList<ModelPickerModel> models,
        IReadOnlyList<ModelPickerProviderInfo>? providers,
        string currentProviderId = "",
        string currentModelId = "")
    {
        ArgumentNullException.ThrowIfNull(models);
        Visible = true;
        _state.Show(models, providers, currentProviderId, currentModelId);
    }

    /// <summary>Opens the picker in the global view with a catalogue load error.</summary>
    public void ShowError(
        string error,
        IReadOnlyList<ModelPickerProviderInfo>? providers,
        string currentProviderId = "",
        string currentModelId = "")
    {
        Visible = true;
        _state.ShowError(error, providers, currentProviderId, currentModelId);
    }

    /// <summary>Closes the picker without firing <see cref="OnClose" />.</summary>
    public void Hide()
    {
        Visible = false;
        _state.Hide();
        _rowHits.Clear();
        _railHits.Clear();
    }

    private void CommitSelected(int? visibleRowIndex = null)
    {
        Maybe<ModelPickerModel> chosen = _state.CommitSelected(visibleRowIndex);
        if (chosen.HasNoValue)
        {
            return;
        }

        Visible = false;
        _rowHits.Clear();
        _railHits.Clear();
        OnSelect(chosen.Value);
    }

    private void Dismiss()
    {
        Hide();
        OnClose();
    }

    /// <summary>Routes one key while the picker is visible.</summary>
    public bool HandleKey(in KeyEvent key)
    {
        if (!Visible || key.EventType == KeyEventType.Release)
        {
            return false;
        }

        if (_state.Phase == ModelPickerPhase.Loading)
        {
            if (key.Key == KeyCode.Escape)
            {
                Dismiss();
            }

            return true;
        }

        if (_state.Phase == ModelPickerPhase.Error)
        {
            if (key.Key == KeyCode.Escape)
            {
                Dismiss();
                return true;
            }

            if (key.Key == KeyCode.Enter
                || (key.Key == KeyCode.Char && key.Character.Value == 'R'))
            {
                OnRetry();
            }

            return true;
        }

        if (key.Modifiers.IsCommandModifier())
        {
            return false;
        }

        switch (key.Key)
        {
            case KeyCode.Escape:
                if (_state.Query.Length > 0)
                {
                    _state.ClearQuery();
                }
                else if (_state.FreeOnly)
                {
                    _state.ClearFreeOnly();
                }
                else if (_state.Scope != ModelPickerScope.All)
                {
                    _state.SelectRailAt(0);
                }
                else
                {
                    Dismiss();
                }

                return true;

            case KeyCode.Enter:
                CommitSelected();
                return true;

            case KeyCode.Up:
                _state.MoveSelection(-1);
                return true;

            case KeyCode.Down:
                _state.MoveSelection(1);
                return true;

            case KeyCode.PageUp:
                _state.MoveSelectionPage(-1);
                return true;

            case KeyCode.PageDown:
                _state.MoveSelectionPage(1);
                return true;

            case KeyCode.Home:
                _state.MoveSelectionTo(0);
                return true;

            case KeyCode.End:
                _state.MoveSelectionTo(_state.VisibleCount - 1);
                return true;

            case KeyCode.Left:
                _state.MoveRail(-1);
                return true;

            case KeyCode.Right:
                _state.MoveRail(1);
                return true;

            case KeyCode.Backspace:
                _state.RemoveLastQueryChar();
                return true;

            case KeyCode.Char when key.Modifiers.AcceptsTypedChar():
                if (key.Character.Value == 'F')
                {
                    _state.ToggleFreeOnly();
                    return true;
                }

                if (key.Character.Value < ' ')
                {
                    return false;
                }

                _state.AppendQuery(key.Character);
                return true;

            default:
                return false;
        }
    }

    /// <summary>Handles a left click inside the picker (free toggle, rail, or row).</summary>
    public bool TryHandleMouse(int column, int row)
    {
        if (!Visible || !_lastBox.Contains(column, row))
        {
            return false;
        }

        if (_freeToggleHit.Width > 0 && _freeToggleHit.Contains(column, row))
        {
            _state.ToggleFreeOnly();
            return true;
        }

        for (int i = 0; i < _railHits.Count; i++)
        {
            if (_railHits[i].Rect.Contains(column, row))
            {
                int index = _railHits[i].Index;
                if (index >= 0 && index < _state.RailCount)
                {
                    _state.SelectRailAt(index);
                }

                return true;
            }
        }

        for (int i = 0; i < _rowHits.Count; i++)
        {
            if (_rowHits[i].Rect.Contains(column, row))
            {
                CommitSelected(_rowHits[i].Index);
                return true;
            }
        }

        return true;
    }

    /// <summary>Centered modal box, or the full viewport on narrow terminals.</summary>
    public Rect ComputeBox(Rect viewport)
    {
        if (viewport.Width <= 0 || viewport.Height <= 0)
        {
            return default;
        }

        if (viewport.Width < MinModalWidth || viewport.Height < MinModalHeight)
        {
            return new Rect(viewport.X, viewport.Y, viewport.Width, viewport.Height);
        }

        int width = Math.Min(MaxWidth, Math.Max(40, viewport.Width - 4));
        int height = Math.Max(10, viewport.Height - 2);
        int x = viewport.X + Math.Max(0, (viewport.Width - width) / 2);
        int y = viewport.Y + Math.Max(0, (viewport.Height - height) / 2);
        return new Rect(x, y, width, height);
    }

    /// <summary>Paints the picker centered in <paramref name="viewport" />.</summary>
    public void Paint(ScreenBuffer buffer, Rect viewport)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        if (!Visible)
        {
            return;
        }

        Rect box = ComputeBox(viewport);
        if (box.Width < 8 || box.Height < 8 || box.X >= buffer.Cols || box.Y >= buffer.Rows)
        {
            return;
        }

        OverlayBackdrop.DimOutside(buffer, viewport, box);
        PanelChrome.PaintBorderBox(buffer, box);
        _lastBox = box;
        _railHits.Clear();
        _rowHits.Clear();
        _freeToggleHit = default;

        int innerX = box.X + Padding + 1;
        int innerW = box.Width - (2 * (Padding + 1));
        if (innerW <= 0)
        {
            return;
        }

        int contentTop = box.Y + Padding;
        int footerY = box.Bottom - 2;
        int footerRuleY = box.Bottom - 3;
        if (footerRuleY <= contentTop)
        {
            return;
        }

        int railW = innerW >= 40 ? Math.Clamp(innerW / 4, 14, 22) : 0;
        int separatorX = innerX + railW;
        int tableX = railW > 0 ? separatorX + 2 : innerX;
        int tableW = Math.Max(0, innerX + innerW - tableX);
        if (tableW < 12)
        {
            return;
        }

        PaintRail(buffer, innerX, contentTop, railW, separatorX, footerY);
        PaintHeader(buffer, tableX, contentTop, tableW);
        PaintTable(buffer, tableX, contentTop + 4, tableW, footerRuleY - (contentTop + 4));
        PaintFooter(buffer, tableX, footerRuleY, footerY, tableW);
    }

    private void PaintRail(ScreenBuffer buffer, int x, int top, int width, int separatorX, int footerY)
    {
        if (width <= 0)
        {
            return;
        }

        var separatorStyle = PanelChrome.BorderStyle;
        for (int y = top; y < footerY; y++)
        {
            buffer.SetRune(separatorX, y, new Rune('│'), in separatorStyle);
        }

        buffer.SetText(x, top, PanelChrome.FitOverlayText("PROVIDERS", width), new CellStyle(ChatPalette.Muted, attrs: StyleAttr.Bold));
        int rows = Math.Max(0, footerY - 1 - (top + 1));
        if (rows <= 0 || _state.RailCount == 0)
        {
            return;
        }

        _state.EnsureRailVisible(rows);
        int railOffset = _state.RailOffset;
        for (int i = 0; i < rows && railOffset + i < _state.RailCount; i++)
        {
            int railIndex = railOffset + i;
            ModelPickerRailItem item = _state.Rail[railIndex];
            int y = top + 1 + i;
            bool active = railIndex == _state.ActiveRailIndex;
            string marker = active ? "▌ " : "  ";
            string count = item.Count.ToString(CultureInfo.InvariantCulture);
            int countWidth = Math.Min(4, Math.Max(1, UnicodeWidth.Width(count)));
            int labelWidth = Math.Max(1, width - 2 - countWidth - 1);
            string label = PanelChrome.FitOverlayText(item.Label, labelWidth);
            CellStyle style = active ? PanelChrome.FocusRingStyle : ChatPalette.ToolArgs;
            buffer.SetText(x, y, PanelChrome.FitOverlayText(marker + label, width - countWidth - 1), style);
            if (width > countWidth + 1)
            {
                string countText = new string(' ', Math.Max(0, countWidth - UnicodeWidth.Width(count))) + count;
                buffer.SetText(x + width - countWidth, y, countText, ChatPalette.Dim);
            }

            _railHits.Add((new Rect(x, y, width, 1), railIndex));
        }
    }

    private void PaintHeader(ScreenBuffer buffer, int x, int top, int tableW)
    {
        string searchText = _state.Query.Length == 0
            ? "Search models  ❯ ▌"
            : "Search models  ❯ " + _state.Query + "▌";
        CellStyle searchStyle = _state.Query.Length == 0
            ? ChatPalette.Dim
            : new CellStyle(ChatPalette.Accent, attrs: StyleAttr.Bold);
        buffer.SetText(x, top, PanelChrome.FitOverlayText(searchText, tableW), searchStyle);

        string summary = _state.SummaryText;
        int summaryWidth = UnicodeWidth.Width(summary);
        int searchWidth = UnicodeWidth.Width(PanelChrome.FitOverlayText(searchText, tableW));
        if (summaryWidth > 0 && summaryWidth + 2 < tableW && searchWidth + 2 + summaryWidth <= tableW)
        {
            buffer.SetText(x + tableW - summaryWidth, top, summary, ChatPalette.Dim);
        }

        int filterY = top + 1;
        const string filterPrefix = "Filter  ";
        const string toggleChecked = "[x] Free only";
        const string toggleUnchecked = "[ ] Free only";
        string toggle = _state.FreeOnly ? toggleChecked : toggleUnchecked;
        CellStyle prefixStyle = ChatPalette.Dim;
        buffer.SetText(x, filterY, PanelChrome.FitOverlayText(filterPrefix, tableW), prefixStyle);
        int prefixWidth = UnicodeWidth.Width(filterPrefix);
        int toggleWidth = Math.Min(UnicodeWidth.Width(toggle), Math.Max(0, tableW - prefixWidth));
        if (toggleWidth > 0)
        {
            CellStyle toggleStyle = _state.FreeOnly ? PanelChrome.FocusRingStyle : ChatPalette.ToolArgs;
            buffer.SetText(x + prefixWidth, filterY, PanelChrome.FitOverlayText(toggle, toggleWidth), toggleStyle);
            _freeToggleHit = new Rect(x + prefixWidth, filterY, toggleWidth, 1);
        }

        int metaX = x + prefixWidth + UnicodeWidth.Width(toggle) + 3;
        if (metaX < x + tableW)
        {
            string meta = "· click or F  · Provider: " + _state.ScopeLabel;
            buffer.SetText(metaX, filterY, PanelChrome.FitOverlayText(meta, x + tableW - metaX), ChatPalette.Dim);
        }
    }

    private void PaintTable(ScreenBuffer buffer, int x, int top, int tableW, int listRows)
    {
        int columnsTop = top - 2;
        int ruleY = top - 1;
        ColumnLayout layout = ComputeColumns(tableW);

        var headerStyle = new CellStyle(ChatPalette.Muted, attrs: StyleAttr.Bold);
        buffer.SetText(x + layout.NameX, columnsTop, PanelChrome.FitOverlayText("MODEL", layout.NameW), headerStyle);
        buffer.SetText(x + layout.ProviderX, columnsTop, PanelChrome.FitOverlayText("PROVIDER", layout.ProviderW), headerStyle);
        buffer.SetText(x + layout.CtxX, columnsTop, PanelChrome.FitOverlayText(RightAlign("CTX", layout.CtxW), layout.CtxW), headerStyle);
        buffer.SetText(x + layout.PriceX, columnsTop, PanelChrome.FitOverlayText(RightAlign("PRICE/1M", layout.PriceW), layout.PriceW), headerStyle);
        buffer.SetText(x + layout.AccessX, columnsTop, PanelChrome.FitOverlayText("ACCESS", layout.AccessW), headerStyle);
        buffer.SetText(x, ruleY, new string('─', tableW), PanelChrome.BorderStyle);

        int visibleRows = Math.Max(0, listRows);
        _state.SetViewportRows(visibleRows);
        if (_state.VisibleCount == 0)
        {
            PaintEmptyState(buffer, x, top, tableW, Math.Max(1, visibleRows));
            return;
        }

        _state.EnsureVisible();
        int offset = _state.Offset;
        int selectedIndex = _state.SelectedIndex;
        IReadOnlyList<ModelPickerEntry> visible = _state.VisibleEntries;
        string currentProviderId = _state.CurrentProviderId;
        string currentModelId = _state.CurrentModelId;
        int painted = 0;
        for (int i = offset; i < visible.Count && painted < visibleRows; i++, painted++)
        {
            int rowY = top + painted;
            ModelPickerEntry entry = visible[i];
            bool focused = i == selectedIndex;
            bool current = !string.IsNullOrEmpty(currentProviderId)
                && string.Equals(entry.Model.ProviderId, currentProviderId, StringComparison.OrdinalIgnoreCase)
                && string.Equals(entry.Model.ModelId, currentModelId, StringComparison.OrdinalIgnoreCase);
            CellStyle primary = focused ? PanelChrome.FocusRingStyle : ChatPalette.ToolArgs;
            CellStyle dim = ChatPalette.Dim;

            buffer.SetText(x, rowY, focused ? "▌" : " ", focused ? PanelChrome.FocusRingStyle : dim);
            buffer.SetText(x + 1, rowY, current ? "●" : " ", current ? new CellStyle(ChatPalette.Success, attrs: StyleAttr.Bold) : dim);
            buffer.SetText(x + layout.NameX, rowY,
                PanelChrome.FitOverlayText(entry.DisplayName, layout.NameW), primary);
            buffer.SetText(x + layout.ProviderX, rowY,
                PanelChrome.FitOverlayText(entry.Model.ProviderId, layout.ProviderW), dim);
            buffer.SetText(x + layout.CtxX, rowY,
                PanelChrome.FitOverlayText(RightAlign(entry.ContextText, layout.CtxW), layout.CtxW), dim);
            buffer.SetText(x + layout.PriceX, rowY,
                PanelChrome.FitOverlayText(RightAlign(entry.PriceText, layout.PriceW), layout.PriceW), dim);
            buffer.SetText(x + layout.AccessX, rowY,
                PanelChrome.FitOverlayText(entry.AccessText, layout.AccessW),
                entry.IsFree ? new CellStyle(ChatPalette.Success, attrs: StyleAttr.Bold) : dim);

            _rowHits.Add((new Rect(x, rowY, tableW, 1), i));
        }

        if (visibleRows > 0)
        {
            _ = Scrollbar.TryPaint(
                buffer,
                new Rect(x + tableW - 1, top, 1, visibleRows),
                visible.Count,
                offset,
                visibleRows);
        }
    }

    private void PaintEmptyState(ScreenBuffer buffer, int x, int top, int tableW, int rows)
    {
        string title = _state.EmptyTitle;
        string hint = _state.EmptyHint;
        int y = top + Math.Max(0, Math.Min(2, (rows - 2) / 2));
        CellStyle titleStyle = _state.Phase == ModelPickerPhase.Error
            ? new CellStyle(ChatPalette.Error, attrs: StyleAttr.Bold)
            : ChatPalette.ToolArgs;
        if (_state.Phase == ModelPickerPhase.Loading)
        {
            string frame = SpinnerFrames[(int)((Environment.TickCount64 / 120) % SpinnerFrames.Length)];
            title = frame + " " + title;
        }

        buffer.SetText(x + 1, y, PanelChrome.FitOverlayText(title, Math.Max(0, tableW - 2)), titleStyle);
        if (hint.Length > 0 && y + 1 < top + rows)
        {
            buffer.SetText(x + 1, y + 1, PanelChrome.FitOverlayText(hint, Math.Max(0, tableW - 2)), ChatPalette.Dim);
        }
    }

    private void PaintFooter(ScreenBuffer buffer, int x, int ruleY, int hintsY, int tableW)
    {
        string position = _state.PositionText;
        int visibleCount = _state.VisibleCount;
        int offset = _state.Offset;
        int lastVisibleRows = _state.LastVisibleRows;
        if (visibleCount > 0)
        {
            string arrows = (offset > 0 ? "↑ " : "  ") + position + (offset + Math.Max(1, lastVisibleRows) < visibleCount ? " ↓" : "  ");
            int arrowsWidth = UnicodeWidth.Width(arrows);
            if (arrowsWidth + 2 < tableW)
            {
                buffer.SetText(x + tableW - arrowsWidth, ruleY, arrows, ChatPalette.Dim);
                int ruleWidth = Math.Max(0, tableW - arrowsWidth - 1);
                if (ruleWidth > 0)
                {
                    buffer.SetText(x, ruleY, new string('─', ruleWidth), PanelChrome.BorderStyle);
                }
            }
            else
            {
                buffer.SetText(x, ruleY, new string('─', tableW), PanelChrome.BorderStyle);
            }
        }
        else
        {
            buffer.SetText(x, ruleY, new string('─', tableW), PanelChrome.BorderStyle);
        }

        if (ShowHints)
        {
            string hints = _state.Phase == ModelPickerPhase.Loading
                ? "Esc close"
                : _state.Phase == ModelPickerPhase.Error
                    ? "Enter or R retry · Esc close"
                    : "↑↓ move · ←→ provider · F free-only · Enter pick · Esc back";
            buffer.SetText(x, hintsY, PanelChrome.FitOverlayText(hints, tableW), ChatPalette.Dim);
        }
    }

    private readonly record struct ColumnLayout(
        int NameX,
        int NameW,
        int ProviderX,
        int ProviderW,
        int CtxX,
        int CtxW,
        int PriceX,
        int PriceW,
        int AccessX,
        int AccessW);

    private static ColumnLayout ComputeColumns(int tableW)
    {
        int providerW = Math.Clamp(tableW / 7, 8, 11);
        int ctxW = 5;
        int priceW = tableW >= 55 ? 15 : 13;
        int accessW = 6;
        int fixedW = 3 + 1 + providerW + 1 + ctxW + 2 + priceW + 2 + accessW;
        if (fixedW + 6 > tableW)
        {
            providerW = 8;
            ctxW = 4;
            priceW = 13;
            accessW = 4;
            fixedW = 3 + 1 + providerW + 1 + ctxW + 2 + priceW + 2 + accessW;
        }

        int nameW = Math.Max(4, tableW - fixedW);
        int nameX = 3;
        int providerX = nameX + nameW + 1;
        int ctxX = providerX + providerW + 1;
        int priceX = ctxX + ctxW + 2;
        int accessX = priceX + priceW + 2;
        return new ColumnLayout(nameX, nameW, providerX, providerW, ctxX, ctxW, priceX, priceW, accessX, accessW);
    }

    private static string RightAlign(string text, int width)
    {
        if (width <= 0)
        {
            return string.Empty;
        }

        string fitted = PanelChrome.FitOverlayText(text, width, ellipsis: false);
        int cells = UnicodeWidth.Width(fitted);
        return cells >= width ? fitted : new string(' ', width - cells) + fitted;
    }
}

/// <summary>Seats <see cref="ModelPickerOverlay" /> on the overlay stack as a modal.</summary>
public sealed class ModelPickerOverlayLayer : OverlayLayerBase<ModelPickerOverlay>
{
    /// <summary>Stable layer id.</summary>
    public const string LayerId = "model-picker";

    /// <summary>Wraps a model picker.</summary>
    public ModelPickerOverlayLayer(ModelPickerOverlay overlay)
        : base(overlay, LayerId, opaque: true, hitTransparent: false, isModal: true)
    {
    }

    /// <inheritdoc />
    public override bool OnKey(in KeyEvent key) => Overlay.HandleKey(key);

    /// <inheritdoc />
    protected override Rect ComputeBoundsCore(Rect viewport) => Overlay.ComputeBox(viewport);

    /// <inheritdoc />
    protected override bool IsShownCore => Overlay.Visible;

    /// <inheritdoc />
    protected override void PaintCore(ScreenBuffer buffer, Rect box) => Overlay.Paint(buffer, Viewport);
}
