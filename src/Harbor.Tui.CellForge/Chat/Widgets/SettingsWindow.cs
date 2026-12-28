using System.Text;
using Harbor.Tui.CellForge.Mascot;

namespace Harbor.Tui.CellForge.Widgets;

/// <summary>
/// Unified editable Settings window: categories on the left, search in the
/// header, inline controls on the right and a detail line for the selected row.
/// Every edit autosaves through <see cref="SettingsController"/>; Esc cancels
/// active edits/previews, then returns from controls to the category list, then
/// closes on the next Esc while keeping committed changes. Model, provider and agent edits go through
/// <see cref="SettingsContext"/> so they also update the live runtime.
/// </summary>
public sealed class SettingsWindow
{
    public const int MinWidth = 48;
    public const int MaxWidth = 96;
    public const int MinHeight = 12;
    public const int MaxHeight = 30;
    public const int FullPageBelowWidth = 100;
    public const string Shortcut = "Ctrl+,";
    public const string SlashCommand = "/settings";

    private const int LeftWidth = 19;
    private const int LabelWidth = 22;
    private const int Padding = 1;
    private const int PreviewRows = 4;
    private static CellStyle GroupHeaderStyle => new(ChatPalette.Muted, attrs: StyleAttr.Bold);

    private readonly SettingsUiState _editor;
    private Rect _lastBox;
    private Rect[] _categoryHits = [];
    private Rect[] _controlHits = [];
    private Rect _searchHit;
    private Rect[] _suggestionHits = [];
    private int _hitEpoch;

    /// <summary>Creates the window over a controller.</summary>
    public SettingsWindow(SettingsController controller, SettingsContext? context = null)
    {
        ArgumentNullException.ThrowIfNull(controller);
        _editor = new SettingsUiState(controller, context);
    }

    internal SettingsUiState Editor => _editor;

    /// <summary>Inline layout schematic for the current settings, one line per reference viewport.</summary>
    public IReadOnlyList<string> PanelPreviewLines => PanelLayoutPreview.Build(_editor.Controller.Current);

    /// <summary>True while the window is up; owned by the app-layer settings state.</summary>
    public bool Visible => _editor.IsOpen;

    /// <summary>Opens the window.</summary>
    public void Open() => _editor.Open();

    /// <summary>Closes the window, keeping committed autosaved changes.</summary>
    public void Close() => _editor.Close();

    /// <summary>Routes one key while the window owns focus.</summary>
    public bool HandleKey(in KeyEvent key)
    {
        if (!_editor.IsOpen)
        {
            return false;
        }

        SettingsKeyOutcome outcome = _editor.HandleKey(in key);
        if (outcome.CloseWindow)
        {
            _editor.Close();
        }

        return outcome.Handled;
    }

    /// <summary>
    /// Left-click at screen cell (<paramref name="column" />, <paramref name="row" />):
    /// selects a category or control, opens a value editor, flips a toggle or
    /// cycles a choice/number (left half backward, right half forward).
    /// </summary>
    public bool TryHandleMouse(int column, int row)
    {
        if (!_editor.IsOpen)
        {
            return false;
        }

        SyncHitEpoch();

        for (int i = 0; i < _categoryHits.Length && i < SettingsCatalog.CategoryTitles.Count; i++)
        {
            if (_categoryHits[i].Contains(column, row))
            {
                _editor.SelectCategoryFromMouse(i);
                return true;
            }
        }

        if (_searchHit.Width > 0 && _searchHit.Contains(column, row))
        {
            _editor.FocusSearchFromMouse();
            return true;
        }

        if (_editor.IsEditing)
        {
            for (int i = 0; i < _suggestionHits.Length && i < _editor.Suggestions.Count; i++)
            {
                if (!_suggestionHits[i].Contains(column, row))
                {
                    continue;
                }

                _editor.ClickSuggestion(i);
                return true;
            }

            return _lastBox.Contains(column, row);
        }

        _editor.DismissSearchForControlClick();
        SettingsControl[] controls = _editor.ActiveControls();
        for (int i = 0; i < _controlHits.Length && i < controls.Length; i++)
        {
            if (!_controlHits[i].Contains(column, row))
            {
                continue;
            }

            int cycleDelta = column < _controlHits[i].X + (_controlHits[i].Width / 2) ? -1 : 1;
            _editor.ClickControl(i, cycleDelta);
            return true;
        }

        return _lastBox.Contains(column, row);
    }

    private void SyncHitEpoch()
    {
        if (_hitEpoch == _editor.HitResetEpoch)
        {
            return;
        }

        _hitEpoch = _editor.HitResetEpoch;
        _controlHits = [];
        _suggestionHits = [];
    }

    /// <summary>Centered box for <paramref name="viewport"/>; promotes to a full page below 100 columns.</summary>
    public Rect ComputeBox(Rect viewport)
    {
        if (viewport.Width < MinWidth || viewport.Height < MinHeight)
        {
            return default;
        }

        if (viewport.Width < FullPageBelowWidth)
        {
            return new Rect(viewport.X, viewport.Y, viewport.Width, viewport.Height);
        }

        int rows = Math.Max(_editor.RowsForCategory(_editor.CategoryIndex).Length + 1, SettingsCatalog.CategoryTitles.Count) + 5;
        int width = Math.Min(MaxWidth, Math.Max(MinWidth, viewport.Width - 4));
        int height = Math.Min(MaxHeight, Math.Max(MinHeight, Math.Min(viewport.Height - 2, rows)));
        if (((viewport.Width - width) & 1) != 0 && width > MinWidth)
        {
            width--;
        }

        int x = viewport.X + Math.Max(0, (viewport.Width - width) / 2);
        int y = viewport.Y + Math.Max(0, (viewport.Height - height) / 2);
        return new Rect(x, y, width, height);
    }

    /// <summary>Paints the settings window centered in <paramref name="viewport"/>.</summary>
    public void Paint(ScreenBuffer buffer, Rect viewport)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        if (!_editor.IsOpen)
        {
            return;
        }

        Rect box = ComputeBox(viewport);
        if (box.Width <= 0 || box.Height <= 0 || box.X >= buffer.Cols || box.Y >= buffer.Rows)
        {
            return;
        }

        OverlayBackdrop.DimOutside(buffer, viewport, box);
        PanelChrome.PaintBorderBox(buffer, box);
        _lastBox = box;
        _categoryHits = new Rect[SettingsCatalog.CategoryTitles.Count];
        _controlHits = [];
        _suggestionHits = [];
        _searchHit = default;
        _hitEpoch = _editor.HitResetEpoch;

        int contentX = box.X + Padding + 1;
        int contentY = box.Y + Padding;
        int innerW = Math.Max(0, box.Width - (2 * (Padding + 1)));
        int separatorX = contentX + LeftWidth;
        if (innerW < LeftWidth + 8)
        {
            return;
        }

        int contentBottom = box.Bottom - 2;
        var vertical = new CellStyle(ChatPalette.Border, ChatPalette.Panel);
        for (int y = contentY + 1; y <= contentBottom; y++)
        {
            buffer.SetRune(separatorX, y, new Rune('│'), in vertical);
        }

        PaintHeader(buffer, box, contentX, contentY, innerW);

        for (int i = 0; i < SettingsCatalog.CategoryTitles.Count && contentY + 1 + i <= contentBottom; i++)
        {
            bool active = i == _editor.CategoryIndex;
            bool focused = active && !_editor.FocusOnControls && !_editor.IsSearching;
            string text = (active ? "› " : "  ") + SettingsCatalog.CategoryTitles[i];
            CellStyle style = focused
                ? PanelChrome.FocusRingStyle
                : active ? new CellStyle(ChatPalette.Text, attrs: StyleAttr.Bold) : ChatPalette.Dim;
            buffer.SetText(contentX, contentY + 1 + i, PanelChrome.FitOverlayText(text, LeftWidth - 1), style);
            _categoryHits[i] = new Rect(contentX, contentY + 1 + i, LeftWidth - 1, 1);
        }

        int scopeY = contentY + SettingsCatalog.CategoryTitles.Count + 3;
        if (scopeY + 1 <= contentBottom)
        {
            buffer.SetText(contentX, scopeY, PanelChrome.FitOverlayText("Scope", LeftWidth - 1), ChatPalette.Dim);
            buffer.SetText(contentX, scopeY + 1, PanelChrome.FitOverlayText("  User", LeftWidth - 1),
                new CellStyle(ChatPalette.Text, attrs: StyleAttr.Bold));
        }

        int rightX = separatorX + 2;
        int rightW = Math.Max(0, box.Right - Padding - 1 - rightX);
        if (rightW <= 0)
        {
            return;
        }

        if (_editor.EditingControl is { } editingControl && editingControl.Kind != SettingsControlKind.Number)
        {
            PaintEditor(buffer, box, contentY, contentBottom, rightX, rightW);
            PaintFooter(buffer, contentX, contentBottom, innerW, _editor.CurrentError,
                _editor.Controller.Current.Hints ? SettingsCatalog.EditHints : string.Empty);
            return;
        }

        SettingsControl[] controls = _editor.ActiveControls();
        _editor.ClampControlIndex(controls.Length);
        SettingsRow[] rows = _editor.ActiveRows(controls);
        int listTop = contentY + 2;
        int detailY = box.Bottom - 3;
        bool showPreview = _editor.CategoryIndex == SettingsCatalog.PanelsCategoryIndex
            && _editor.SearchQuery.Length == 0
            && _editor.EditingControl is null;
        int previewTop = detailY - (showPreview ? PreviewRows : 0);
        int listRows = Math.Max(0, previewTop - listTop);
        _editor.ScrollSelectedIntoView(rows, listRows);
        _controlHits = new Rect[controls.Length];
        for (int i = 0; i < listRows && _editor.ScrollOffset + i < rows.Length; i++)
        {
            SettingsRow row = rows[_editor.ScrollOffset + i];
            int y = listTop + i;
            if (row.Kind == SettingsRowKind.Spacer)
            {
                continue;
            }

            if (row.Kind == SettingsRowKind.Header)
            {
                buffer.SetText(rightX, y, PanelChrome.FitOverlayText(row.Title, rightW), GroupHeaderStyle);
                continue;
            }

            int controlIndex = row.ControlIndex;
            if (controlIndex < 0 || controlIndex >= controls.Length)
            {
                continue;
            }

            SettingsControl control = controls[controlIndex];
            bool selected = _editor.FocusOnControls && controlIndex == _editor.ControlIndex;
            bool editingThis = selected && _editor.EditingId == control.Id && control.Kind == SettingsControlKind.Number;
            string text = FormatRow(control, selected, editingThis, rightW);
            CellStyle style = selected ? PanelChrome.FocusRingStyle : ChatPalette.ToolArgs;
            buffer.SetText(rightX, y, text, style);
            _controlHits[controlIndex] = new Rect(rightX, y, rightW, 1);
        }

        if (listRows > 0)
        {
            _ = Scrollbar.TryPaint(buffer, new Rect(box.Right - 1, listTop, 1, listRows), rows.Length, _editor.ScrollOffset, listRows);
        }

        if (showPreview && previewTop >= listTop && previewTop < detailY)
        {
            buffer.SetText(rightX, previewTop, PanelChrome.FitOverlayText("Preview (active panel)", rightW), GroupHeaderStyle);
            IReadOnlyList<string> preview = PanelLayoutPreview.Build(_editor.Controller.Current);
            for (int i = 0; i < preview.Count && previewTop + 1 + i < detailY; i++)
            {
                buffer.SetText(
                    rightX,
                    previewTop + 1 + i,
                    PanelChrome.FitOverlayText(preview[i], rightW),
                    ChatPalette.ToolArgs);
            }
        }

        if (detailY >= listTop && detailY < box.Bottom - 1)
        {
            SettingsControl? selectedControl = _editor.SelectedControl();
            string detail = DetailText(selectedControl);
            CellStyle detailStyle = _editor.IsResetPending
                ? new CellStyle(ChatPalette.Warning)
                : ChatPalette.Dim;
            if (detail.Length > 0)
            {
                buffer.SetText(rightX, detailY, PanelChrome.FitOverlayText(detail, rightW), detailStyle);
            }
        }

        string hints = !_editor.Controller.Current.Hints
            ? string.Empty
            : SettingsCatalog.FooterHints(
                _editor.IsSearching,
                _editor.IsCapturingShortcut,
                _editor.IsEditing,
                _editor.FocusOnControls);
        PaintFooter(buffer, contentX, contentBottom, innerW, _editor.CurrentError, hints);
    }

    private void PaintHeader(ScreenBuffer buffer, Rect box, int contentX, int contentY, int innerW)
    {
        string heading = "SETTINGS › " + _editor.CategoryTitle;
        buffer.SetText(contentX, contentY, PanelChrome.FitOverlayText(heading, innerW), PanelChrome.TitleStyle);
        if (_editor.IsEditing)
        {
            return;
        }

        int titleWidth = UnicodeWidth.Width(heading);
        int searchX = contentX + titleWidth + 2;
        string status = "● autosaved";
        int statusWidth = UnicodeWidth.Width(status);
        int statusX = box.Right - Padding - 1 - statusWidth;
        int searchBudget = Math.Max(0, statusX - searchX - 1);
        if (searchBudget > 0)
        {
            string searchText = _editor.IsSearching
                ? "Search: " + _editor.SearchQuery + "▌"
                : _editor.SearchQuery.Length > 0
                    ? "Search: " + _editor.SearchQuery
                    : "Search settings…  /";
            CellStyle searchStyle = _editor.IsSearching ? PanelChrome.FocusRingStyle : ChatPalette.Dim;
            buffer.SetText(searchX, contentY, PanelChrome.FitOverlayText(searchText, searchBudget), searchStyle);
            _searchHit = new Rect(searchX, contentY, searchBudget, 1);
        }

        if (string.IsNullOrEmpty(_editor.Controller.LastError))
        {
            if (statusX > contentX + titleWidth)
            {
                buffer.SetText(statusX, contentY, status, new CellStyle(ChatPalette.Success));
            }
        }
        else
        {
            string error = "! save failed";
            int errorWidth = UnicodeWidth.Width(error);
            int errorX = box.Right - Padding - 1 - errorWidth;
            if (errorX > contentX + titleWidth)
            {
                buffer.SetText(errorX, contentY, error, new CellStyle(ChatPalette.Error));
            }
        }
    }

    private string FormatRow(SettingsControl control, bool selected, bool editingNumber, int width)
    {
        string marker = selected ? "› " : "  ";
        string label = control.Label + (_editor.IsModified(control) ? "*" : string.Empty);
        string labelCell = PadRight(PanelChrome.FitOverlayText(label, LabelWidth, ellipsis: false), LabelWidth);
        string value = _editor.ActiveValue(control);
        string displayValue = control.Id switch
        {
            "panelsPlacement" => UiSettings.PanelsPlacementLabel(value, _editor.Controller.Current.PanelSide),
            "panelDockWidth" => value == "0" ? "auto" : value,
            "mascotCandidate" => MascotCandidateLabel(value),
            _ => value,
        };
        string controlText = control.Kind switch
        {
            SettingsControlKind.Toggle => value == "1" ? "[x] On" : "[ ] Off",
            SettingsControlKind.Choice => "‹ " + displayValue + " ›",
            SettingsControlKind.Number => editingNumber
                ? "‹ " + _editor.EditDraft.Insert(Math.Clamp(_editor.DraftCursor, 0, _editor.EditDraft.Length), "▌") + " ›"
                : "‹ " + value + " ›",
            SettingsControlKind.Value => value + " ›",
            SettingsControlKind.Action => "Open ›",
            SettingsControlKind.Shortcut => ShortcutDisplay(control, value),
            _ => value,
        };
        return PanelChrome.FitOverlayText(marker + labelCell + controlText, width);
    }

    private static string MascotCandidateLabel(string value)
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.StartsWith("custom:", StringComparison.OrdinalIgnoreCase))
        {
            return value;
        }

        MascotPack pack = MascotPack.ForCandidateName(value);
        return string.Equals(pack.Name, value, StringComparison.OrdinalIgnoreCase)
            ? value
            : $"{pack.Name} ({value})";
    }

    private string ShortcutDisplay(SettingsControl control, string value)
    {
        string panelId = control.Id["panelShortcut:".Length..];
        if (string.Equals(_editor.CaptureShortcutId, panelId, StringComparison.Ordinal))
        {
            return "‹ press chord… ›";
        }

        string text = value.Length == 0 ? "(none)" : value;
        return _editor.Controller.Current.IsPanelEnabled(panelId) ? text : text + " (off)";
    }

    private static string PadRight(string text, int width)
    {
        int current = UnicodeWidth.Width(text);
        return current >= width ? text : text + new string(' ', width - current);
    }

    private string DetailText(SettingsControl? control)
    {
        if (control is null)
        {
            return _editor.SearchQuery.Length > 0 ? "No settings match \"" + _editor.SearchQuery + "\"" : string.Empty;
        }

        if (_editor.ResetConfirmId == control.Id)
        {
            return "Reset " + control.Label + " to default? press r again · Esc cancel";
        }

        if (_editor.CaptureShortcutId is not null
            && string.Equals(control.Id, "panelShortcut:" + _editor.CaptureShortcutId, StringComparison.Ordinal))
        {
            return "Press a new chord (Ctrl or Alt plus key) · Esc cancel";
        }

        if (control.Id == "theme" && _editor.ThemePreviewValue is not null)
        {
            return "preview " + _editor.ThemePreviewValue + " · Enter apply · Esc cancel · " + control.Description;
        }

        return control.Description;
    }

    private void PaintEditor(ScreenBuffer buffer, Rect box, int contentY, int contentBottom, int rightX, int rightW)
    {
        SettingsControl? control = _editor.EditingControl;
        if (control is null)
        {
            return;
        }

        buffer.SetText(rightX, contentY, PanelChrome.FitOverlayText("Edit " + control.Label, rightW), PanelChrome.TitleStyle);
        string draft = _editor.EditDraft;
        int cursor = Math.Clamp(_editor.DraftCursor, 0, draft.Length);
        string draftText = "> " + draft.Insert(cursor, "▌");
        buffer.SetText(rightX, contentY + 1, PanelChrome.FitOverlayText(draftText, rightW), PanelChrome.FocusRingStyle);

        string header = _editor.EditingId switch
        {
            "model" => "Models",
            "provider" => "Providers",
            "agent" => "Agents",
            _ => "Values",
        };
        buffer.SetText(rightX, contentY + 2, PanelChrome.FitOverlayText(header, rightW), GroupHeaderStyle);

        int listTop = contentY + 3;
        int listRows = Math.Max(0, contentBottom - listTop);
        if (_editor.Suggestions.Count == 0)
        {
            if (listRows > 0)
            {
                string empty = _editor.OptionsForValue(control).Count == 0 ? "Type a value and press Enter" : "(no matches)";
                buffer.SetText(rightX, listTop, PanelChrome.FitOverlayText(empty, rightW), ChatPalette.Dim);
            }

            return;
        }

        _editor.UpdateSuggestionScroll(listRows);
        _suggestionHits = new Rect[_editor.Suggestions.Count];
        for (int i = 0; i < listRows && _editor.EditScrollOffset + i < _editor.Suggestions.Count; i++)
        {
            int index = _editor.EditScrollOffset + i;
            int y = listTop + i;
            bool selected = index == _editor.SuggestionIndex;
            string text = PanelChrome.FitOverlayText((selected ? "› " : "  ") + _editor.Suggestions[index], rightW);
            buffer.SetText(rightX, y, text, selected ? PanelChrome.FocusRingStyle : ChatPalette.ToolArgs);
            _suggestionHits[index] = new Rect(rightX, y, rightW, 1);
        }

        if (listRows > 0)
        {
            _ = Scrollbar.TryPaint(buffer, new Rect(box.Right - 1, listTop, 1, listRows),
                _editor.Suggestions.Count, _editor.EditScrollOffset, listRows);
        }
    }

    private static void PaintFooter(ScreenBuffer buffer, int x, int y, int width, string error, string hints)
    {
        int hintsWidth = UnicodeWidth.Width(hints);
        if (string.IsNullOrEmpty(error))
        {
            if (hintsWidth == 0)
            {
                return;
            }

            if (hintsWidth <= width)
            {
                buffer.SetText(x + width - hintsWidth, y, hints, ChatPalette.Dim);
            }
            else
            {
                buffer.SetText(x, y, PanelChrome.FitOverlayText(hints, width), ChatPalette.Dim);
            }

            return;
        }

        int errorWidth = width;
        if (hintsWidth > 0 && width > hintsWidth + 4)
        {
            errorWidth = width - hintsWidth - 2;
        }

        if (UnicodeWidth.Width(error) > errorWidth)
        {
            buffer.SetText(x, y, PanelChrome.FitOverlayText(error, width), new CellStyle(ChatPalette.Error));
            return;
        }

        buffer.SetText(x, y, PanelChrome.FitOverlayText(error, errorWidth), new CellStyle(ChatPalette.Error));
        if (errorWidth + 2 + hintsWidth <= width)
        {
            buffer.SetText(x + width - hintsWidth, y, hints, ChatPalette.Dim);
        }
    }
}

/// <summary>Seats <see cref="SettingsWindow"/> on the overlay stack as a modal.</summary>
public sealed class SettingsWindowLayer : OverlayLayerBase<SettingsWindow>
{
    /// <summary>Stable layer id.</summary>
    public const string LayerId = "settings";

    /// <summary>Wraps a settings window.</summary>
    public SettingsWindowLayer(SettingsWindow window)
        : base(window, LayerId, opaque: true, hitTransparent: false, isModal: true)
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
