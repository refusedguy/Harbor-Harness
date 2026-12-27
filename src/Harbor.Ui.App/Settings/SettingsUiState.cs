using System.Globalization;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Ui.Framework.Rendering.Input;

namespace Harbor.Ui.App.Settings;

public readonly record struct SettingsKeyOutcome(bool Handled, bool CloseWindow)
{
    public static readonly SettingsKeyOutcome NotHandled = new(false, false);
    public static readonly SettingsKeyOutcome HandledResult = new(true, false);
    public static readonly SettingsKeyOutcome CloseRequested = new(true, true);
}

/// <summary>
///     Owns the settings window's edit session: selected category/control,
///     search, focus, staged theme preview, reset confirmation, inline edit
///     draft/suggestions/cursor/error, shortcut capture and session-value
///     validation. The window only forwards input and paints from this state.
/// </summary>
public sealed class SettingsUiState
{
    private readonly SettingsController _controller;
    private readonly SettingsCatalog _catalog;
    private SettingsContext _context;
    private SettingsContext _openContext;
    private int _categoryIndex;
    private int _controlIndex;
    private int _scrollOffset;
    private bool _focusControls;
    private bool _searchActive;
    private string _searchQuery = string.Empty;
    private string? _themePreview;
    private string? _resetConfirmId;
    private SettingsControl? _editingControl;
    private string? _editingId;
    private string _editInitial = string.Empty;
    private string _draft = string.Empty;
    private int _draftCursor;
    private int _suggestionIndex;
    private int _editScrollOffset;
    private IReadOnlyList<string> _suggestions = Array.Empty<string>();
    private string _editError = string.Empty;
    private string? _captureShortcutId;
    private SettingsControl? _captureShortcutControl;

    public SettingsUiState(SettingsController controller, SettingsContext? context = null)
    {
        ArgumentNullException.ThrowIfNull(controller);
        _controller = controller;
        _context = context ?? new SettingsContext();
        _openContext = _context;
        _catalog = new SettingsCatalog(_context.Panels);
    }

    public SettingsController Controller => _controller;

    /// <summary>True while the settings dialog is open.</summary>
    public bool IsOpen { get; private set; }

    public int HitResetEpoch { get; private set; }

    public int CategoryIndex => _categoryIndex;

    public string CategoryTitle => SettingsCatalog.CategoryTitles[_categoryIndex];

    public int ControlIndex => _controlIndex;

    public bool FocusOnControls => _focusControls;

    public int ScrollOffset => _scrollOffset;

    public int EditScrollOffset => _editScrollOffset;

    public bool IsEditing => _editingId is not null;

    public string EditDraft => _draft;

    public int DraftCursor => _draftCursor;

    public string? EditingId => _editingId;

    public SettingsControl? EditingControl => _editingControl;

    public bool IsSearching => _searchActive;

    public string SearchQuery => _searchQuery;

    public bool IsResetPending => _resetConfirmId is not null;

    public string? ResetConfirmId => _resetConfirmId;

    public bool SelectedIsModified => SelectedControl() is { } control && IsModified(control);

    public string ThemePreview => _themePreview ?? string.Empty;

    public string? ThemePreviewValue => _themePreview;

    public bool IsCapturingShortcut => _captureShortcutId is not null;

    public string? CaptureShortcutId => _captureShortcutId;

    public IReadOnlyList<string> Suggestions => _suggestions;

    public int SuggestionIndex => _suggestionIndex;

    public string CurrentError => string.IsNullOrEmpty(_editError) ? _controller.LastError : _editError;

    public void UpdateContext(SettingsContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
        _openContext = _openContext with
        {
            Model = context.Model,
            Provider = context.Provider,
            Agent = context.Agent,
            ModelChoices = context.ModelChoices,
            ProviderChoices = context.ProviderChoices,
            AgentChoices = context.AgentChoices,
            ApplySessionValue = context.ApplySessionValue,
            OpenModelPicker = context.OpenModelPicker,
            OpenProviderAuth = context.OpenProviderAuth,
            Panels = context.Panels,
        };
        RefreshPanelControls();
    }

    public void UpdateModelChoices(IReadOnlyList<string> choices)
    {
        ArgumentNullException.ThrowIfNull(choices);
        _context = _context with { ModelChoices = choices };
        _openContext = _openContext with { ModelChoices = choices };
    }

    public void Open()
    {
        IsOpen = true;
        CancelThemePreview();
        _categoryIndex = 0;
        _focusControls = false;
        _controlIndex = 0;
        _scrollOffset = 0;
        _searchActive = false;
        _searchQuery = string.Empty;
        _resetConfirmId = null;
        _openContext = _context;
        ResetEdit();
    }

    public void Close()
    {
        IsOpen = false;
        CancelThemePreview();
        _searchActive = false;
        _resetConfirmId = null;
        ResetEdit();
    }

    public SettingsKeyOutcome HandleKey(in KeyEvent key)
    {
        if (key.EventType == KeyEventType.Release)
        {
            return SettingsKeyOutcome.NotHandled;
        }

        if (_captureShortcutId is not null)
        {
            return HandleShortcutCaptureKey(in key)
                ? SettingsKeyOutcome.HandledResult
                : SettingsKeyOutcome.NotHandled;
        }

        if (key.Modifiers.IsCommandModifier())
        {
            return SettingsKeyOutcome.NotHandled;
        }

        if (_editingId is not null)
        {
            return HandleEditKey(in key)
                ? SettingsKeyOutcome.HandledResult
                : SettingsKeyOutcome.NotHandled;
        }

        if (_searchActive)
        {
            return HandleSearchKey(in key)
                ? SettingsKeyOutcome.HandledResult
                : SettingsKeyOutcome.NotHandled;
        }

        switch (key.Key)
        {
            case KeyCode.Escape:
                if (_resetConfirmId is not null)
                {
                    _resetConfirmId = null;
                    return SettingsKeyOutcome.HandledResult;
                }

                if (_searchQuery.Length > 0)
                {
                    ClearSearch();
                    return SettingsKeyOutcome.HandledResult;
                }

                if (_themePreview is not null)
                {
                    CancelThemePreview();
                    return SettingsKeyOutcome.HandledResult;
                }

                if (_focusControls)
                {
                    _focusControls = false;
                    return SettingsKeyOutcome.HandledResult;
                }

                return SettingsKeyOutcome.CloseRequested;

            case KeyCode.Tab:
                _focusControls = !_focusControls;
                return SettingsKeyOutcome.HandledResult;

            case KeyCode.Up:
                if (_focusControls)
                {
                    MoveControl(-1);
                }
                else
                {
                    SetCategory(_categoryIndex - 1);
                }

                return SettingsKeyOutcome.HandledResult;

            case KeyCode.Down:
                if (_focusControls)
                {
                    MoveControl(1);
                }
                else
                {
                    SetCategory(_categoryIndex + 1);
                }

                return SettingsKeyOutcome.HandledResult;

            case KeyCode.Left:
                if (!_focusControls)
                {
                    SetCategory(_categoryIndex - 1);
                    return SettingsKeyOutcome.HandledResult;
                }

                return SelectedControl() is { } leftControl && Cycle(leftControl, -1)
                    ? SettingsKeyOutcome.HandledResult
                    : SettingsKeyOutcome.NotHandled;

            case KeyCode.Right:
                if (!_focusControls)
                {
                    _focusControls = true;
                    return SettingsKeyOutcome.HandledResult;
                }

                return SelectedControl() is { } rightControl && Cycle(rightControl, 1)
                    ? SettingsKeyOutcome.HandledResult
                    : SettingsKeyOutcome.NotHandled;

            case KeyCode.Enter:
                if (!_focusControls)
                {
                    _focusControls = true;
                    return SettingsKeyOutcome.HandledResult;
                }

                return SelectedControl() is { } enterControl && Activate(enterControl)
                    ? SettingsKeyOutcome.HandledResult
                    : SettingsKeyOutcome.NotHandled;

            case KeyCode.Char when key.Modifiers.AcceptsTypedChar() && key.Character.Value == '/':
                BeginSearch();
                return SettingsKeyOutcome.HandledResult;

            case KeyCode.Char when _focusControls && key.Modifiers.AcceptsTypedChar():
                if (key.Character.Value == ' ')
                {
                    return SelectedControl() is { } spaceControl && Activate(spaceControl)
                        ? SettingsKeyOutcome.HandledResult
                        : SettingsKeyOutcome.NotHandled;
                }

                if (key.Character.Value == 'r')
                {
                    return HandleResetKey()
                        ? SettingsKeyOutcome.HandledResult
                        : SettingsKeyOutcome.NotHandled;
                }

                return SettingsKeyOutcome.NotHandled;

            case KeyCode.Backspace when _focusControls:
                _focusControls = false;
                return SettingsKeyOutcome.HandledResult;

            case KeyCode.Home when !_focusControls:
                SetCategory(0);
                return SettingsKeyOutcome.HandledResult;

            case KeyCode.End when !_focusControls:
                SetCategory(SettingsCatalog.CategoryTitles.Count - 1);
                return SettingsKeyOutcome.HandledResult;

            default:
                return SettingsKeyOutcome.NotHandled;
        }
    }

    private bool HandleShortcutCaptureKey(in KeyEvent key)
    {
        if (key.Key == KeyCode.Escape)
        {
            _captureShortcutId = null;
            _captureShortcutControl = null;
            _editError = string.Empty;
            return true;
        }

        if (key.EventType != KeyEventType.Press)
        {
            return true;
        }

        if (!PanelShortcuts.TryFormatKeyEvent(key, out string chord))
        {
            _editError = "Shortcut needs Ctrl or Alt plus a key";
            return true;
        }

        string reserved = PanelShortcuts.ReservedReason(chord);
        if (reserved.Length > 0)
        {
            _editError = chord + " is reserved for " + reserved;
            return true;
        }

        string panelId = _captureShortcutId!;
        foreach (SettingsPanelOption other in _context.Panels)
        {
            if (string.Equals(other.Id, panelId, StringComparison.Ordinal))
            {
                continue;
            }

            if (string.Equals(_controller.Current.ShortcutForPanel(other.Id), chord, StringComparison.Ordinal))
            {
                _editError = chord + " is already used by " + other.Title;
                return true;
            }
        }

        SettingsControl? control = _captureShortcutControl;
        _captureShortcutId = null;
        _captureShortcutControl = null;
        if (control is null)
        {
            return true;
        }

        if (!SetValue(control, chord))
        {
            if (string.IsNullOrEmpty(_editError))
            {
                _editError = _controller.LastError;
            }

            return true;
        }

        _editError = string.Empty;
        return true;
    }

    private bool BeginShortcutCapture(SettingsControl control)
    {
        string panelId = control.Id["panelShortcut:".Length..];
        if (!_controller.Current.IsPanelEnabled(panelId))
        {
            string title = PanelTitle(panelId);
            _editError = "Enable " + title + " before assigning a shortcut";
            return true;
        }

        CancelThemePreview();
        _resetConfirmId = null;
        _editError = string.Empty;
        _captureShortcutId = panelId;
        _captureShortcutControl = control;
        return true;
    }

    private string PanelTitle(string panelId)
    {
        foreach (SettingsPanelOption panel in _context.Panels)
        {
            if (string.Equals(panel.Id, panelId, StringComparison.Ordinal))
            {
                return panel.Title;
            }
        }

        return panelId;
    }

    private bool HandleSearchKey(in KeyEvent key)
    {
        switch (key.Key)
        {
            case KeyCode.Escape:
                ClearSearch();
                _searchActive = false;
                return true;

            case KeyCode.Enter:
                _searchActive = false;
                if (SelectedControl() is { } control)
                {
                    _ = Activate(control);
                }

                return true;

            case KeyCode.Tab:
                _searchActive = false;
                _focusControls = !_focusControls;
                return true;

            case KeyCode.Up:
                MoveControl(-1);
                return true;

            case KeyCode.Down:
                MoveControl(1);
                return true;

            case KeyCode.Left:
                return SelectedControl() is { } leftControl && Cycle(leftControl, -1);

            case KeyCode.Right:
                return SelectedControl() is { } rightControl && Cycle(rightControl, 1);

            case KeyCode.Backspace:
                if (_searchQuery.Length > 0)
                {
                    _searchQuery = _searchQuery[..^1];
                    OnSearchChanged();
                }

                return true;

            case KeyCode.Char when key.Modifiers.AcceptsTypedChar():
                _searchQuery += key.Character.ToString();
                OnSearchChanged();
                return true;

            default:
                return false;
        }
    }

    private void BeginSearch()
    {
        CancelThemePreview();
        _resetConfirmId = null;
        _captureShortcutId = null;
        _captureShortcutControl = null;
        _searchActive = true;
        _focusControls = true;
        _searchQuery = string.Empty;
        _controlIndex = 0;
        _scrollOffset = 0;
    }

    private void ClearSearch()
    {
        _searchQuery = string.Empty;
        _searchActive = false;
        _controlIndex = ActiveControls().Length > 0 ? 0 : -1;
        _scrollOffset = 0;
        _resetConfirmId = null;
    }

    private void OnSearchChanged()
    {
        CancelThemePreview();
        _resetConfirmId = null;
        _controlIndex = ActiveControls().Length > 0 ? 0 : -1;
        _scrollOffset = 0;
    }

    private bool HandleEditKey(in KeyEvent key)
    {
        switch (key.Key)
        {
            case KeyCode.Escape:
                ResetEdit();
                return true;

            case KeyCode.Enter:
                CommitEdit();
                return true;

            case KeyCode.Tab:
                if (_suggestions.Count > 0)
                {
                    _draft = _suggestions[Math.Clamp(_suggestionIndex, 0, _suggestions.Count - 1)];
                    _draftCursor = _draft.Length;
                }

                return true;

            case KeyCode.Up:
                MoveSuggestion(-1);
                return true;

            case KeyCode.Down:
                MoveSuggestion(1);
                return true;

            case KeyCode.Left:
                if (_draftCursor > 0)
                {
                    _draftCursor--;
                }

                return true;

            case KeyCode.Right:
                if (_draftCursor < _draft.Length)
                {
                    _draftCursor++;
                }

                return true;

            case KeyCode.Home:
                _draftCursor = 0;
                return true;

            case KeyCode.End:
                _draftCursor = _draft.Length;
                return true;

            case KeyCode.Backspace:
                if (_draftCursor > 0)
                {
                    _draft = _draft.Remove(_draftCursor - 1, 1);
                    _draftCursor--;
                    RefreshSuggestionsFromDraft();
                }

                return true;

            case KeyCode.Delete:
                if (_draftCursor < _draft.Length)
                {
                    _draft = _draft.Remove(_draftCursor, 1);
                    RefreshSuggestionsFromDraft();
                }

                return true;

            case KeyCode.Char when key.Modifiers.AcceptsTypedChar():
                string inserted = key.Character.ToString();
                _draft = _draft.Insert(_draftCursor, inserted);
                _draftCursor += inserted.Length;
                RefreshSuggestionsFromDraft();
                return true;

            default:
                return false;
        }
    }

    public void SelectCategoryFromMouse(int index)
    {
        CancelThemePreview();
        _searchActive = false;
        _searchQuery = string.Empty;
        SetCategory(index);
        _focusControls = false;
    }

    public void FocusSearchFromMouse()
    {
        _captureShortcutId = null;
        _captureShortcutControl = null;
        _searchActive = true;
        _focusControls = true;
    }

    public void ClickSuggestion(int index)
    {
        _suggestionIndex = index;
        _draft = _suggestions[index];
        _draftCursor = _draft.Length;
        CommitEdit();
    }

    public void DismissSearchForControlClick()
    {
        if (_searchActive)
        {
            _searchActive = false;
            _focusControls = true;
        }
    }

    public void ClickControl(int index, int cycleDelta)
    {
        SettingsControl[] controls = ActiveControls();
        if (index < 0 || index >= controls.Length)
        {
            return;
        }

        _focusControls = true;
        if (_controlIndex != index)
        {
            CancelThemePreview();
        }

        _controlIndex = index;
        _resetConfirmId = null;
        _captureShortcutId = null;
        _captureShortcutControl = null;
        SettingsControl control = controls[index];
        if (control.Kind is SettingsControlKind.Toggle
            or SettingsControlKind.Value
            or SettingsControlKind.Action
            or SettingsControlKind.Shortcut)
        {
            _ = Activate(control);
        }
        else if (control.Kind is SettingsControlKind.Number or SettingsControlKind.Choice)
        {
            _ = Cycle(control, cycleDelta);
        }
    }

    private void SetCategory(int next)
    {
        CancelThemePreview();
        ResetEdit();
        _resetConfirmId = null;
        _categoryIndex = Math.Clamp(next, 0, SettingsCatalog.CategoryTitles.Count - 1);
        SettingsControl[] active = ActiveControls();
        _controlIndex = active.Length > 0 ? 0 : -1;
        _scrollOffset = 0;
    }

    private void RefreshPanelControls() => _catalog.RefreshPanels(_context.Panels);

    public SettingsControl[] ControlsForCategory(int index)
    {
        if (index != SettingsCatalog.PanelsCategoryIndex)
        {
            return _catalog.ControlsForCategory(index);
        }

        if (!_catalog.PanelsMatch(_context.Panels))
        {
            RefreshPanelControls();
        }

        return _catalog.ControlsForCategory(index);
    }

    public SettingsRow[] RowsForCategory(int index)
    {
        if (index != SettingsCatalog.PanelsCategoryIndex)
        {
            return _catalog.RowsForCategory(index);
        }

        if (!_catalog.PanelsMatch(_context.Panels))
        {
            RefreshPanelControls();
        }

        return _catalog.RowsForCategory(index);
    }

    public SettingsControl? SelectedControl()
    {
        SettingsControl[] controls = ActiveControls();
        return _controlIndex >= 0 && _controlIndex < controls.Length ? controls[_controlIndex] : null;
    }

    public SettingsControl[] ActiveControls()
    {
        if (_searchQuery.Length == 0)
        {
            return ControlsForCategory(_categoryIndex);
        }

        var matches = new List<SettingsControl>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string query = _searchQuery;
        for (int c = 0; c < SettingsCatalog.Categories.Count; c++)
        {
            string title = SettingsCatalog.CategoryTitles[c];
            foreach (SettingsControl control in ControlsForCategory(c))
            {
                if (!seen.Add(control.Id))
                {
                    continue;
                }

                if (Matches(control, title, query))
                {
                    matches.Add(control);
                }
                else
                {
                    _ = seen.Remove(control.Id);
                }
            }
        }

        return [.. matches];
    }

    private static bool Matches(SettingsControl control, string categoryTitle, string query) =>
        control.Label.Contains(query, StringComparison.OrdinalIgnoreCase)
        || control.Id.Contains(query, StringComparison.OrdinalIgnoreCase)
        || control.Description.Contains(query, StringComparison.OrdinalIgnoreCase)
        || categoryTitle.Contains(query, StringComparison.OrdinalIgnoreCase);

    public SettingsRow[] ActiveRows(SettingsControl[] controls)
    {
        if (_searchQuery.Length == 0)
        {
            return RowsForCategory(_categoryIndex);
        }

        var rows = new SettingsRow[controls.Length];
        for (int i = 0; i < controls.Length; i++)
        {
            rows[i] = new SettingsRow(SettingsRowKind.Control, i, string.Empty);
        }

        return rows;
    }

    private void MoveControl(int delta)
    {
        SettingsControl[] controls = ActiveControls();
        if (controls.Length == 0)
        {
            _controlIndex = -1;
            return;
        }

        int next = Math.Clamp((_controlIndex < 0 ? 0 : _controlIndex) + delta, 0, controls.Length - 1);
        if (next != _controlIndex)
        {
            CancelThemePreview();
        }

        _controlIndex = next;
        _resetConfirmId = null;
    }

    private bool Activate(SettingsControl control)
    {
        UiSettings current = _controller.Current;
        if (control.Kind == SettingsControlKind.Toggle)
        {
            return SetValue(control, ValueOf(current, control.Id, _context) == "1" ? "0" : "1");
        }

        if (control.Kind == SettingsControlKind.Value)
        {
            if (control.Id == "model" && _context.OpenModelPicker is { } openModel && openModel())
            {
                return true;
            }

            if (control.Id == "provider" && _context.OpenProviderAuth is { } openProvider && openProvider())
            {
                return true;
            }

            BeginEdit(control);
            return true;
        }

        if (control.Kind == SettingsControlKind.Action)
        {
            if (control.Id == "providerAuth")
            {
                if (_context.OpenProviderAuth is { } openAuth && openAuth())
                {
                    return true;
                }

                _editError = "Provider auth is unavailable in this host";
                return true;
            }

            _editError = "Action is unavailable";
            return true;
        }

        if (control.Kind == SettingsControlKind.Shortcut)
        {
            return BeginShortcutCapture(control);
        }

        if (control.Kind == SettingsControlKind.Number)
        {
            BeginEdit(control);
            return true;
        }

        if (control.Id == "theme")
        {
            if (_themePreview is not null)
            {
                string staged = _themePreview;
                if (SetValue(control, staged))
                {
                    _themePreview = null;
                    return true;
                }

                return false;
            }

            IReadOnlyList<string> options = OptionsOf(control);
            if (options.Count == 0)
            {
                return false;
            }

            int index = FindOptionIndex(options, control.Id, ValueOf(current, control.Id, _context));
            int next = index < 0 ? 0 : (index + 1) % options.Count;
            return SetValue(control, options[next]);
        }

        return Cycle(control, 1);
    }

    private bool Cycle(SettingsControl control, int delta)
    {
        if (control.Kind == SettingsControlKind.Action)
        {
            return false;
        }

        if (control.Kind == SettingsControlKind.Value)
        {
            IReadOnlyList<string> choices = OptionsForValue(control);
            if (choices.Count == 0)
            {
                return false;
            }

            string currentValue = ValueOf(_controller.Current, control.Id, _context);
            int index = FindOptionIndex(choices, control.Id, currentValue);
            int next = index < 0 ? 0 : ((index + delta) % choices.Count + choices.Count) % choices.Count;
            return ApplySessionValue(control, choices[next]);
        }

        if (control.Kind == SettingsControlKind.Number)
        {
            int currentWidth = control.Id == "contextSidebarWidth"
                ? _controller.Current.ContextSidebarWidth
                : _controller.Current.SidebarWidth;
            int nextWidth = Math.Clamp(currentWidth + (delta * ShellChromeLayout.ResizeStep), ShellChromeConfig.MinWidth, ShellChromeConfig.MaxWidth);
            return nextWidth != currentWidth && SetValue(control, nextWidth.ToString(CultureInfo.InvariantCulture));
        }

        if (control.Kind != SettingsControlKind.Choice)
        {
            return false;
        }

        IReadOnlyList<string> options = OptionsOf(control);
        if (options.Count == 0)
        {
            return false;
        }

        string current = control.Id == "theme" && _themePreview is not null
            ? _themePreview
            : ValueOf(_controller.Current, control.Id, _context);
        int index2 = FindOptionIndex(options, control.Id, current);
        int next2 = index2 < 0 ? 0 : ((index2 + delta) % options.Count + options.Count) % options.Count;
        if (control.Id == "theme")
        {
            StageTheme(options[next2]);
            return true;
        }

        return SetValue(control, options[next2]);
    }

    private void StageTheme(string theme)
    {
        _themePreview = theme;
        _controller.PreviewTheme(theme);
        _resetConfirmId = null;
    }

    public void CancelThemePreview()
    {
        if (_themePreview is null)
        {
            return;
        }

        _themePreview = null;
        _controller.CancelThemePreview();
    }

    private bool HandleResetKey()
    {
        SettingsControl? control = SelectedControl();
        if (control is null)
        {
            return false;
        }

        if (_resetConfirmId != control.Id)
        {
            CancelThemePreview();
            _resetConfirmId = control.Id;
            _editError = string.Empty;
            return true;
        }

        _resetConfirmId = null;
        ResetControl(control);
        return true;
    }

    private void ResetControl(SettingsControl control)
    {
        if (control.Kind == SettingsControlKind.Action)
        {
            _editError = control.Label + " has no default";
            return;
        }

        CancelThemePreview();
        if (control.Kind == SettingsControlKind.Value)
        {
            string defaultValue = DefaultValueOf(control);
            if (string.IsNullOrWhiteSpace(defaultValue))
            {
                _editError = control.Label + " has no default";
                return;
            }

            _ = ApplySessionValue(control, defaultValue);
            return;
        }

        if (!SetValue(control, SettingsCatalog.DefaultWireValue(control.Id)))
        {
            _editError = _controller.LastError;
        }
        else
        {
            _editError = string.Empty;
        }
    }

    private static int FindOptionIndex(IReadOnlyList<string> options, string id, string current)
    {
        for (int i = 0; i < options.Count; i++)
        {
            if (string.Equals(options[i], current, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        if (string.Equals(id, "model", StringComparison.Ordinal))
        {
            string suffix = "/" + current;
            for (int i = 0; i < options.Count; i++)
            {
                if (options[i].EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                {
                    return i;
                }
            }
        }

        return -1;
    }

    private IReadOnlyList<string> OptionsOf(SettingsControl control) =>
        SettingsCatalog.OptionsOf(control, _controller.Current, _context);

    public IReadOnlyList<string> OptionsForValue(SettingsControl control) =>
        SettingsCatalog.OptionsForValue(control, _context);

    private void BeginEdit(SettingsControl control)
    {
        string current = ValueOf(_controller.Current, control.Id, _context);
        string draft = current == "(not set)" ? string.Empty : current;
        _editingControl = control;
        _editingId = control.Id;
        _editInitial = draft;
        _draft = draft;
        _draftCursor = draft.Length;
        _editError = string.Empty;
        _editScrollOffset = 0;
        _suggestionIndex = 0;
        HitResetEpoch++;
        _suggestions = control.Kind == SettingsControlKind.Number
            ? Array.Empty<string>()
            : FilterSuggestions(control, keepAll: true);
        int match = FindOptionIndex(_suggestions, control.Id, draft);
        _suggestionIndex = match >= 0 ? match : 0;
    }

    private IReadOnlyList<string> FilterSuggestions(SettingsControl control, bool keepAll)
    {
        IReadOnlyList<string> options = OptionsForValue(control);
        if (options.Count == 0)
        {
            return Array.Empty<string>();
        }

        if (keepAll || string.IsNullOrEmpty(_draft))
        {
            var all = new List<string>(options.Count);
            foreach (string option in options)
            {
                if (!string.IsNullOrWhiteSpace(option) && !all.Contains(option, StringComparer.OrdinalIgnoreCase))
                {
                    all.Add(option);
                }
            }

            return all;
        }

        var filtered = new List<string>(options.Count);
        foreach (string option in options)
        {
            if (!string.IsNullOrWhiteSpace(option)
                && option.Contains(_draft, StringComparison.OrdinalIgnoreCase)
                && !filtered.Contains(option, StringComparer.OrdinalIgnoreCase))
            {
                filtered.Add(option);
            }
        }

        return filtered;
    }

    private void RefreshSuggestionsFromDraft()
    {
        if (_editingControl is null || _editingControl.Kind == SettingsControlKind.Number)
        {
            return;
        }

        _suggestions = FilterSuggestions(_editingControl, keepAll: string.Equals(_draft, _editInitial, StringComparison.OrdinalIgnoreCase));
        int match = FindOptionIndex(_suggestions, _editingControl.Id, _draft);
        _suggestionIndex = match >= 0 ? match : 0;
        _editScrollOffset = 0;
    }

    private void MoveSuggestion(int delta)
    {
        if (_editingControl is null || _editingControl.Kind == SettingsControlKind.Number)
        {
            return;
        }

        if (_suggestions.Count == 0)
        {
            return;
        }

        _suggestionIndex = Math.Clamp(_suggestionIndex + delta, 0, _suggestions.Count - 1);
        _draft = _suggestions[_suggestionIndex];
        _draftCursor = _draft.Length;
    }

    private void CommitEdit()
    {
        if (_editingControl is null)
        {
            ResetEdit();
            return;
        }

        if (_editingControl.Kind == SettingsControlKind.Number)
        {
            string numberText = _draft.Trim();
            bool panelWidth = _editingControl.Id == "panelDockWidth";
            int min = panelWidth ? 0 : ShellChromeConfig.MinWidth;
            int max = panelWidth ? ShellChromeConfig.MaxPanelWidth : ShellChromeConfig.MaxWidth;
            if (!int.TryParse(numberText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int width)
                || width < min
                || width > max
                || (panelWidth && width is > 0 and < ShellChromeConfig.MinPanelWidth))
            {
                _editError = panelWidth
                    ? "Panel width must be 0 (auto) or between " +
                      ShellChromeConfig.MinPanelWidth.ToString(CultureInfo.InvariantCulture) + " and " +
                      ShellChromeConfig.MaxPanelWidth.ToString(CultureInfo.InvariantCulture)
                    : _editingControl.Label + " must be between " +
                      ShellChromeConfig.MinWidth.ToString(CultureInfo.InvariantCulture) + " and " +
                      ShellChromeConfig.MaxWidth.ToString(CultureInfo.InvariantCulture);
                return;
            }

            if (SetValue(_editingControl, width.ToString(CultureInfo.InvariantCulture)))
            {
                _editError = string.Empty;
                ResetEdit();
            }
            else
            {
                _editError = _controller.LastError;
            }

            return;
        }

        string value = _draft.Trim();
        if (value.Length == 0 && _suggestions.Count > 0)
        {
            value = _suggestions[Math.Clamp(_suggestionIndex, 0, _suggestions.Count - 1)];
        }

        if (ApplySessionValue(_editingControl, value))
        {
            ResetEdit();
        }
    }

    public void ResetEdit()
    {
        _captureShortcutId = null;
        _captureShortcutControl = null;
        _editingControl = null;
        _editingId = null;
        _editInitial = string.Empty;
        _draft = string.Empty;
        _draftCursor = 0;
        _suggestionIndex = 0;
        _editScrollOffset = 0;
        _suggestions = Array.Empty<string>();
        _editError = string.Empty;
        HitResetEpoch++;
    }

    private bool ApplySessionValue(SettingsControl control, string value)
    {
        string trimmed = value.Trim();
        if (trimmed.Length == 0)
        {
            _editError = control.Label + " cannot be empty";
            return false;
        }

        Result validation = ValidateSessionValue(control, trimmed);
        if (validation.IsFailure)
        {
            _editError = validation.Error;
            return false;
        }

        if (_context.ApplySessionValue is { } apply)
        {
            Result<SettingsSessionValues> applied = apply(control.Id, trimmed);
            if (applied.IsFailure)
            {
                _editError = applied.Error;
                return false;
            }

            SettingsSessionValues values = applied.Value;
            _context = _context with
            {
                Model = values.Model,
                Provider = values.Provider,
                Agent = values.Agent,
            };
            _editError = string.Empty;
            return true;
        }

        Result<SettingsContext> local = ApplyLocalValue(control, trimmed);
        if (local.IsFailure)
        {
            _editError = local.Error;
            return false;
        }

        _context = local.Value;
        _editError = string.Empty;
        return true;
    }

    private Result ValidateSessionValue(SettingsControl control, string trimmed)
    {
        if (string.Equals(control.Id, "provider", StringComparison.Ordinal))
        {
            Result<ProviderId> parsed = ProviderId.TryCreate(trimmed);
            if (parsed.IsFailure)
            {
                return parsed.ConvertFailure();
            }

            if (_context.ProviderChoices.Count > 0 && !ContainsChoice(_context.ProviderChoices, trimmed))
            {
                return Result.Failure("Unknown provider '" + trimmed + "'");
            }

            return Result.Success();
        }

        if (string.Equals(control.Id, "agent", StringComparison.Ordinal))
        {
            Result<AgentName> parsed = AgentName.TryCreate(trimmed);
            if (parsed.IsFailure)
            {
                return parsed.ConvertFailure();
            }

            if (_context.AgentChoices.Count > 0 && !ContainsChoice(_context.AgentChoices, trimmed))
            {
                return Result.Failure("Unknown agent '" + trimmed + "'");
            }

            return Result.Success();
        }

        if (string.Equals(control.Id, "model", StringComparison.Ordinal)
            && _context.ModelChoices.Count > 0
            && !IsKnownModel(trimmed))
        {
            return Result.Failure("Unknown model '" + trimmed + "'");
        }

        return Result.Success();
    }

    private bool IsKnownModel(string trimmed)
    {
        foreach (string choice in _context.ModelChoices)
        {
            if (string.Equals(choice, trimmed, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        if (!string.IsNullOrWhiteSpace(_context.Provider)
            && ModelRef.Qualify(_context.Provider, trimmed) is { IsSuccess: true, Value: var qualified }
            && ContainsChoice(_context.ModelChoices, qualified.ToString()))
        {
            return true;
        }

        return false;
    }

    private static bool ContainsChoice(IReadOnlyList<string> choices, string value)
    {
        for (int i = 0; i < choices.Count; i++)
        {
            if (string.Equals(choices[i], value, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private Result<SettingsContext> ApplyLocalValue(SettingsControl control, string trimmed)
    {
        if (string.Equals(control.Id, "provider", StringComparison.Ordinal))
        {
            return ProviderId.TryCreate(trimmed)
                .Map(provider => _context with { Provider = provider.Value });
        }

        if (string.Equals(control.Id, "agent", StringComparison.Ordinal))
        {
            return AgentName.TryCreate(trimmed)
                .Map(agent => _context with { Agent = agent.Value });
        }

        if (string.Equals(control.Id, "model", StringComparison.Ordinal))
        {
            return ResolveModelRef(trimmed)
                .Map(reference => _context with
                {
                    Provider = reference.ProviderId.Value,
                    Model = reference.ModelId,
                });
        }

        return Result.Failure<SettingsContext>("Unknown setting");
    }

    private Result<ModelRef> ResolveModelRef(string trimmed)
    {
        bool knownProvider = false;
        if (ModelRef.TryParse(trimmed) is { IsSuccess: true, Value: var parsed })
        {
            knownProvider = IsKnownProvider(parsed.ProviderId.Value);
            if (knownProvider || (_context.ProviderChoices.Count == 0 && string.IsNullOrEmpty(_context.Provider)))
            {
                return Result.Success(parsed);
            }
        }

        return ModelRef.Qualify(_context.Provider, trimmed);
    }

    private bool IsKnownProvider(string providerId)
    {
        if (string.Equals(providerId, _context.Provider, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        foreach (string choice in _context.ProviderChoices)
        {
            if (string.Equals(choice, providerId, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private bool SetValue(SettingsControl control, string value)
    {
        UiSettings current = _controller.Current;
        if (control.Id.StartsWith("panelEnabled:", StringComparison.Ordinal))
        {
            string panelId = control.Id["panelEnabled:".Length..];
            return _controller.Update(current.WithPanelEnabled(panelId, value == "1"));
        }

        if (control.Id.StartsWith("panelShortcut:", StringComparison.Ordinal))
        {
            string panelId = control.Id["panelShortcut:".Length..];
            string trimmed = value.Trim();
            if (trimmed.Length == 0)
            {
                return _controller.Update(current.WithPanelShortcut(panelId, null));
            }

            if (!PanelShortcuts.TryNormalize(trimmed, out string normalized))
            {
                _editError = "Shortcut needs Ctrl or Alt plus a key";
                return false;
            }

            return _controller.Update(current.WithPanelShortcut(panelId, normalized));
        }

        UiSettings next = control.Id switch
        {
            "theme" => current with { Theme = value },
            "tokenDetail" => current with { TokenMode = UiSettings.ParseTokenMode(value) },
            "sidebarPreset" => current.WithShellPreset(value),
            "sidebarSide" => current with { SidebarSide = UiSettings.ParseSidebarSide(value) },
            "panelsPlacement" => current with { Panels = UiSettings.ParsePanelsPlacement(value) },
            "panelSide" => current with { PanelSide = UiSettings.ParsePanelSide(value) },
            "panelDockWidth" => current with
            {
                PanelWidth = int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedPanelWidth)
                    ? parsedPanelWidth <= 0
                        ? 0
                        : ShellChromeLayout.ClampPanelWidth(parsedPanelWidth)
                    : current.PanelWidth,
            },
            "mascot" => current with { Mascot = UiSettings.ParseMascot(value) },
            "mascotCandidate" => ApplyCandidate(current, value),
            "quips" => current with { Quips = UiSettings.ParseQuips(value) },
            "quipLocale" => current with { QuipLocale = value },
            "mascotPack" => ApplyPack(current, value),
            "resumeCwd" => current with { ResumeCwd = value == "1" },
            "mascotStyle" => current with { MascotStyle = UiSettings.ParseMascotStyle(value) },
            "welcomeBackdrop" => current with { WelcomeBackdrop = UiSettings.ParseWelcomeBackdrop(value) },
            "welcomeScene" => current with { WelcomeScene = UiSettings.ParseWelcomeScene(value) },
            "welcomeEffects" => current with { WelcomeEffects = UiSettings.ParseWelcomeEffects(value) },
            "welcomeTransition" => current with { WelcomeTransition = UiSettings.ParseWelcomeTransition(value) },
            "hints" => current with { Hints = value == "1" },
            "sidebarWidth" => current with
            {
                SidebarWidth = int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed)
                    ? Math.Clamp(parsed, ShellChromeConfig.MinWidth, ShellChromeConfig.MaxWidth)
                    : current.SidebarWidth,
            },
            "contextSidebarWidth" => current with
            {
                ContextSidebarWidth = int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed)
                    ? Math.Clamp(parsed, ShellChromeConfig.MinWidth, ShellChromeConfig.MaxWidth)
                    : current.ContextSidebarWidth,
            },
            "contextSidebarCollapsed" => current with { ContextSidebarCollapsed = value == "1" },
            "vim" => current with { VimEnabled = value == "1" },
            "autoReloadPlugins" => current with { AutoReloadPlugins = value == "1" },
            "pluginsEnabled" => current with { PluginsEnabled = value == "1" },
            "skillFreshness" => current with { SkillFreshnessPill = value == "1" },
            "showDiagnostics" => current with { ShowDiagnostics = value == "1" },
            "showTrace" => current with { ShowTrace = value == "1" },
            _ => current,
        };
        return _controller.Update(next);
    }

    private static string ValueOf(UiSettings settings, string id, SettingsContext context)
    {
        if (id.StartsWith("panelEnabled:", StringComparison.Ordinal))
        {
            return settings.IsPanelEnabled(id["panelEnabled:".Length..]) ? "1" : "0";
        }

        if (id.StartsWith("panelShortcut:", StringComparison.Ordinal))
        {
            return settings.ShortcutForPanel(id["panelShortcut:".Length..]);
        }

        return id switch
        {
            "model" => string.IsNullOrEmpty(context.Model) ? "(not set)" : context.Model,
            "provider" => string.IsNullOrEmpty(context.Provider) ? "(not set)" : context.Provider,
            "agent" => string.IsNullOrEmpty(context.Agent) ? "(not set)" : context.Agent,
            "theme" => settings.Theme,
            "tokenDetail" => UiSettings.ToWire(settings.TokenMode),
            "sidebarPreset" => settings.ShellPreset,
            "sidebarSide" => UiSettings.ToWire(settings.SidebarSide),
            "sidebarWidth" => settings.SidebarWidth.ToString(CultureInfo.InvariantCulture),
            "contextSidebarWidth" => settings.ContextSidebarWidth.ToString(CultureInfo.InvariantCulture),
            "contextSidebarCollapsed" => settings.ContextSidebarCollapsed ? "1" : "0",
            "panelsPlacement" => UiSettings.ToWire(settings.Panels),
            "panelSide" => UiSettings.ToWire(settings.PanelSide),
            "panelDockWidth" => settings.PanelWidth.ToString(CultureInfo.InvariantCulture),
            "mascot" => UiSettings.ToWire(settings.Mascot),
            "mascotCandidate" => UiSettings.NormalizeMascotCandidate(settings.MascotCandidate),
            "quips" => UiSettings.ToWire(settings.Quips),
            "quipLocale" => settings.QuipLocale,
            "mascotPack" => settings.MascotPack,
            "resumeCwd" => settings.ResumeCwd ? "1" : "0",
            "mascotStyle" => UiSettings.ToWire(settings.MascotStyle),
            "welcomeBackdrop" => UiSettings.ToWire(settings.WelcomeBackdrop),
            "welcomeScene" => UiSettings.ToWireWelcomeScene(settings.WelcomeScene),
            "welcomeEffects" => UiSettings.ToWire(settings.WelcomeEffects),
            "welcomeTransition" => UiSettings.ToWire(settings.WelcomeTransition),
            "hints" => settings.Hints ? "1" : "0",
            "vim" => settings.VimEnabled ? "1" : "0",
            "autoReloadPlugins" => settings.AutoReloadPlugins ? "1" : "0",
            "pluginsEnabled" => settings.PluginsEnabled ? "1" : "0",
            "skillFreshness" => settings.SkillFreshnessPill ? "1" : "0",
            "showDiagnostics" => settings.ShowDiagnostics ? "1" : "0",
            "showTrace" => settings.ShowTrace ? "1" : "0",
            "providerAuth" => string.Empty,
            _ => string.Empty,
        };
    }

    public string ActiveValue(SettingsControl control)
    {
        if (control.Id == "theme" && _themePreview is not null)
        {
            return _themePreview;
        }

        if (_editingId == control.Id && control.Kind == SettingsControlKind.Number)
        {
            return _draft;
        }

        return ValueOf(_controller.Current, control.Id, _context);
    }

    public bool IsModified(SettingsControl control)
    {
        if (control.Kind == SettingsControlKind.Action)
        {
            return false;
        }

        if (control.Kind == SettingsControlKind.Value)
        {
            string current = ValueOf(_controller.Current, control.Id, _context);
            string initial = ValueOf(_controller.Current, control.Id, _openContext);
            return !string.Equals(current, initial, StringComparison.Ordinal);
        }

        string active = ActiveValue(control);
        string defaultValue = SettingsCatalog.DefaultWireValue(control.Id);
        return !string.Equals(active, defaultValue, StringComparison.OrdinalIgnoreCase);
    }

    private string DefaultValueOf(SettingsControl control) => control.Id switch
    {
        "model" => _openContext.Model,
        "provider" => _openContext.Provider,
        "agent" => _openContext.Agent,
        _ => string.Empty,
    };

    public void ClampControlIndex(int controlCount)
    {
        if (_controlIndex >= controlCount)
        {
            _controlIndex = controlCount > 0 ? controlCount - 1 : -1;
        }
    }

    public void ScrollSelectedIntoView(SettingsRow[] rows, int listRows)
    {
        if (listRows <= 0)
        {
            _scrollOffset = 0;
            return;
        }

        int selectedRow = -1;
        for (int i = 0; i < rows.Length; i++)
        {
            if (rows[i].Kind == SettingsRowKind.Control && rows[i].ControlIndex == _controlIndex)
            {
                selectedRow = i;
                break;
            }
        }

        if (selectedRow >= 0)
        {
            if (selectedRow < _scrollOffset)
            {
                _scrollOffset = selectedRow;
            }
            else if (selectedRow >= _scrollOffset + listRows)
            {
                _scrollOffset = selectedRow - listRows + 1;
            }
        }

        _scrollOffset = Math.Clamp(_scrollOffset, 0, Math.Max(0, rows.Length - listRows));
    }

    public void UpdateSuggestionScroll(int listRows)
    {
        if (_suggestionIndex < _editScrollOffset)
        {
            _editScrollOffset = _suggestionIndex;
        }
        else if (_suggestionIndex >= _editScrollOffset + listRows && listRows > 0)
        {
            _editScrollOffset = _suggestionIndex - listRows + 1;
        }

        _editScrollOffset = Math.Clamp(_editScrollOffset, 0, Math.Max(0, _suggestions.Count - Math.Max(1, listRows)));
    }

    private static UiSettings ApplyCandidate(UiSettings current, string value)
    {
        string normalized = UiSettings.NormalizeMascotCandidate(value);
        if (normalized.StartsWith("custom:", StringComparison.OrdinalIgnoreCase))
        {
            string id = normalized["custom:".Length..];
            return current with { MascotCandidate = normalized, MascotPack = id };
        }
        return current with { MascotCandidate = normalized, MascotPack = UiSettings.BuiltInMascotPackId };
    }

    private static UiSettings ApplyPack(UiSettings current, string value)
    {
        string pack = string.IsNullOrWhiteSpace(value) ? UiSettings.BuiltInMascotPackId : value.Trim();
        if (string.Equals(pack, UiSettings.BuiltInMascotPackId, StringComparison.OrdinalIgnoreCase))
        {
            string candidate = UiSettings.NormalizeMascotCandidate(current.MascotCandidate);
            if (candidate.StartsWith("custom:", StringComparison.OrdinalIgnoreCase))
                candidate = "portopus";
            return current with { MascotPack = UiSettings.BuiltInMascotPackId, MascotCandidate = candidate };
        }
        return current with { MascotPack = pack, MascotCandidate = "custom:" + pack };
    }
}
