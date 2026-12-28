using Harbor.Tui.CellForge.Layout;
using Harbor.Tui.CellForge.Mascot;
using Harbor.Ui.App.Settings;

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

    private readonly SettingsUiState _editor;
    private readonly SettingsWindowComponent _component = new();
    private CellLayout<SettingsWindowAction>? _lastLayout;
    private int _lastLayoutX;
    private int _lastLayoutY;
    private int _lastLayoutEpoch;
    private Rect _lastBox;

    internal int LayoutBuildsForTests => _component.LayoutBuilds;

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

        bool staleHits = _lastLayoutEpoch != _editor.HitResetEpoch;
        SettingsWindowAction action = default;
        bool hasHit = _lastLayout is not null
            && _lastLayout.TryHit(column - _lastLayoutX, row - _lastLayoutY, out action);
        if (hasHit && action.Kind == SettingsWindowActionKind.Category)
        {
            _editor.SelectCategoryFromMouse(action.Index);
            return true;
        }

        if (hasHit && action.Kind == SettingsWindowActionKind.Search)
        {
            _editor.FocusSearchFromMouse();
            return true;
        }

        if (_editor.IsEditing)
        {
            if (hasHit && action.Kind == SettingsWindowActionKind.Suggestion && !staleHits)
            {
                _editor.ClickSuggestion(action.Index);
                return true;
            }

            return _lastBox.Contains(column, row);
        }

        _editor.DismissSearchForControlClick();
        if (hasHit && action.Kind == SettingsWindowActionKind.Control && !staleHits)
        {
            _editor.ClickControl(action.Index, action.Delta);
            return true;
        }

        return _lastBox.Contains(column, row);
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

        SettingsWindowSnapshot snapshot = BuildSnapshot(box);
        var props = new SettingsWindowProps(snapshot);
        CellLayout<SettingsWindowAction> layout = _component.Layout(in props, box.Width);
        layout.Paint(buffer, box);
        _lastLayout = layout;
        _lastLayoutX = box.X;
        _lastLayoutY = box.Y;
        _lastLayoutEpoch = _editor.HitResetEpoch;
        PaintScrollbar(buffer, box, snapshot);
    }

    private SettingsWindowSnapshot BuildSnapshot(Rect box)
    {
        int height = box.Height;
        bool isEditing = _editor.IsEditing;
        SettingsControl? editingControl = _editor.EditingControl;
        bool showEditor = editingControl is { } editing && editing.Kind != SettingsControlKind.Number;
        int contentYLocal = Padding;
        int contentBottomLocal = height - 2;
        bool showPreview = false;
        SettingsRow[] rows = Array.Empty<SettingsRow>();
        string[] rowLabels = Array.Empty<string>();
        string[] rowControlTexts = Array.Empty<string>();
        string detailText = string.Empty;
        int scrollOffset = _editor.ScrollOffset;
        string footerHints = string.Empty;
        string editingLabel = showEditor && editingControl is not null ? editingControl.Label : string.Empty;
        string editDraft = showEditor ? _editor.EditDraft : string.Empty;
        int draftCursor = showEditor ? _editor.DraftCursor : 0;
        string editorHeader = string.Empty;
        bool editorHasSuggestions = false;
        string editorEmptyText = string.Empty;
        string[] suggestions = Array.Empty<string>();
        int suggestionIndex = showEditor ? _editor.SuggestionIndex : 0;
        int editScrollOffset = showEditor ? _editor.EditScrollOffset : 0;

        if (showEditor)
        {
            int listTop = contentYLocal + 3;
            int listRows = Math.Max(0, contentBottomLocal - listTop);
            _editor.UpdateSuggestionScroll(listRows);
            editScrollOffset = _editor.EditScrollOffset;
            suggestions = [.. _editor.Suggestions];
            editorHasSuggestions = suggestions.Length > 0;
            if (!editorHasSuggestions)
            {
                editorEmptyText = editingControl is not null && _editor.OptionsForValue(editingControl).Count == 0
                    ? "Type a value and press Enter"
                    : "(no matches)";
            }

            editorHeader = _editor.EditingId switch
            {
                "model" => "Models",
                "provider" => "Providers",
                "agent" => "Agents",
                _ => "Values",
            };
            footerHints = _editor.Controller.Current.Hints ? SettingsCatalog.EditHints : string.Empty;
        }
        else
        {
            SettingsControl[] controls = _editor.ActiveControls();
            _editor.ClampControlIndex(controls.Length);
            rows = _editor.ActiveRows(controls);
            showPreview = _editor.CategoryIndex == SettingsCatalog.PanelsCategoryIndex
                && _editor.SearchQuery.Length == 0
                && editingControl is null;
            int listTop = contentYLocal + 2;
            int detailY = height - 3;
            int previewTop = detailY - (showPreview ? PreviewRows : 0);
            int listRows = Math.Max(0, previewTop - listTop);
            _editor.ScrollSelectedIntoView(rows, listRows);
            scrollOffset = _editor.ScrollOffset;
            if (detailY >= listTop && detailY < height - 1)
            {
                detailText = DetailText(_editor.SelectedControl());
            }

            rowLabels = new string[controls.Length];
            rowControlTexts = new string[controls.Length];
            UiSettings current = _editor.Controller.Current;
            for (int i = 0; i < controls.Length; i++)
            {
                SettingsControl control = controls[i];
                bool selected = _editor.FocusOnControls && i == _editor.ControlIndex;
                rowLabels[i] = control.Label + (_editor.IsModified(control) ? "*" : string.Empty);
                string value = _editor.ActiveValue(control);
                string displayValue = control.Id switch
                {
                    "panelsPlacement" => UiSettings.PanelsPlacementLabel(value, current.PanelSide),
                    "panelDockWidth" => value == "0" ? "auto" : value,
                    "mascotCandidate" => MascotCandidateLabel(value),
                    _ => value,
                };
                bool editingNumber = selected
                    && _editor.EditingId == control.Id
                    && control.Kind == SettingsControlKind.Number;
                rowControlTexts[i] = control.Kind switch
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
            }

            footerHints = !current.Hints
                ? string.Empty
                : SettingsCatalog.FooterHints(
                    _editor.IsSearching,
                    _editor.IsCapturingShortcut,
                    _editor.IsEditing,
                    _editor.FocusOnControls);
        }

        string[] previewLines = Array.Empty<string>();
        if (showPreview)
        {
            previewLines = [.. PanelLayoutPreview.Build(_editor.Controller.Current)];
        }

        return new SettingsWindowSnapshot
        {
            Height = height,
            Heading = "SETTINGS › " + _editor.CategoryTitle,
            IsEditing = isEditing,
            IsSearching = _editor.IsSearching,
            SearchQuery = _editor.SearchQuery,
            ControllerHasError = !string.IsNullOrEmpty(_editor.Controller.LastError),
            CategoryTitles = SettingsCatalog.CategoryTitles,
            CategoryIndex = _editor.CategoryIndex,
            FocusOnControls = _editor.FocusOnControls,
            ControlIndex = _editor.ControlIndex,
            ControlCount = rowLabels.Length,
            RowLabels = rowLabels,
            RowControlTexts = rowControlTexts,
            Rows = rows,
            ScrollOffset = scrollOffset,
            ShowPreview = showPreview,
            PreviewLines = previewLines,
            DetailText = detailText,
            IsResetPending = _editor.IsResetPending,
            FooterHintsText = footerHints,
            CurrentError = _editor.CurrentError,
            ShowEditor = showEditor,
            EditingLabel = editingLabel,
            EditDraft = editDraft,
            DraftCursor = draftCursor,
            EditorHeader = editorHeader,
            EditorHasSuggestions = editorHasSuggestions,
            EditorEmptyText = editorEmptyText,
            Suggestions = suggestions,
            SuggestionIndex = suggestionIndex,
            EditScrollOffset = editScrollOffset,
        };
    }

    private static void PaintScrollbar(ScreenBuffer buffer, Rect box, SettingsWindowSnapshot s)
    {
        int innerW = box.Width - (2 * (Padding + 1));
        if (innerW < LeftWidth + 8)
        {
            return;
        }

        int rightX = box.X + Padding + 1 + LeftWidth + 2;
        int rightW = box.Right - Padding - 1 - rightX;
        if (rightW <= 0)
        {
            return;
        }

        if (s.ShowEditor)
        {
            if (!s.EditorHasSuggestions)
            {
                return;
            }

            int listTop = box.Y + Padding + 3;
            int listRows = Math.Max(0, (box.Bottom - 2) - listTop);
            if (listRows > 0)
            {
                _ = Scrollbar.TryPaint(
                    buffer,
                    new Rect(box.Right - 1, listTop, 1, listRows),
                    s.Suggestions.Length,
                    s.EditScrollOffset,
                    listRows);
            }

            return;
        }

        int controlsTop = box.Y + Padding + 2;
        int detailY = box.Bottom - 3;
        int previewTop = detailY - (s.ShowPreview ? PreviewRows : 0);
        int controlsRows = Math.Max(0, previewTop - controlsTop);
        if (controlsRows > 0)
        {
            _ = Scrollbar.TryPaint(
                buffer,
                new Rect(box.Right - 1, controlsTop, 1, controlsRows),
                s.Rows.Length,
                s.ScrollOffset,
                controlsRows);
        }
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
