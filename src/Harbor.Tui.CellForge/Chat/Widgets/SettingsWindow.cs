using System.Globalization;
using System.Text;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Tui.CellForge.Mascot;
using Harbor.Tui.CellForge.Panels;

namespace Harbor.Tui.CellForge.Widgets;

/// <summary>
/// Unified editable Settings window: categories on the left, search in the
/// header, inline controls on the right and a detail line for the selected row.
/// Every edit autosaves through <see cref="SettingsController"/>; Esc closes
/// and keeps committed changes. Model, provider and agent edits go through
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
    private const string NormalHints = "↑↓ move · ←→ change · Enter open · / search · r reset · Esc close";
    private const string SearchHints = "type to search · ↑↓ move · Enter open · Esc clear";
    private const string EditHints = "type · ↑↓ select · Enter save · Esc cancel";
    private const string CaptureHints = "press Ctrl/Alt chord · Esc cancel";
    private const int PreviewRows = 4;
    private static readonly CellStyle GroupHeaderStyle = new(ChatPalette.Muted, attrs: StyleAttr.Bold);

    private enum ControlKind : byte
    {
        Value,
        Toggle,
        Choice,
        Number,
        Action,
        Shortcut,
    }

    private enum RowKind : byte
    {
        Header,
        Spacer,
        Control,
    }

    private sealed record Control(
        string Id,
        string Label,
        ControlKind Kind,
        string Description,
        IReadOnlyList<string>? Options = null);

    private sealed record ControlGroup(string Title, Control[] Controls);

    private sealed record Category(string Title, ControlGroup[] Groups);

    private readonly record struct Row(RowKind Kind, int ControlIndex, string Title);

    private static readonly string[] ThemeChoices = [.. UiSettings.ThemeChoices];
    private static readonly string[] TokenChoices = [.. UiSettings.TokenModeChoices];
    private static readonly string[] ShellPresetChoices = [.. UiSettings.ShellPresetChoices];
    private static readonly string[] SidebarSideChoices = [.. UiSettings.SidebarSideChoices];
    private static readonly string[] PanelsPlacementChoices = [.. UiSettings.PanelsPlacementChoices];
    private static readonly string[] PanelSideChoices = [.. UiSettings.PanelSideChoices];
    private static readonly string[] MascotChoices = [.. UiSettings.MascotChoices];
    private static readonly string[] MascotCandidateChoices = [.. MascotPack.CandidateChoices];
    private static readonly string[] QuipChoices = [.. UiSettings.QuipChoices];
    private static readonly string[] QuipLocaleChoices = [.. UiSettings.QuipLocaleChoices];
    private static readonly string[] MascotStyleChoices = [.. UiSettings.MascotStyleChoices];
    private static readonly string[] WelcomeBackdropChoices = [.. UiSettings.WelcomeBackdropChoices];
    private static readonly string[] WelcomeSceneChoices = [.. UiSettings.WelcomeSceneChoices];
    private static readonly string[] WelcomeEffectsChoices = [.. UiSettings.WelcomeEffectsChoices];
    private static readonly string[] WelcomeTransitionChoices = [.. UiSettings.WelcomeTransitionChoices];
    private static readonly string[] PackChoices = [MascotPack.BuiltInId];
    private static readonly Control PanelsPlacementControl = new(
        "panelsPlacement",
        "Placement",
        ControlKind.Choice,
        "Where the single active panel opens: side dock or Full page · stable across resizes",
        PanelsPlacementChoices);

    private static readonly Control PanelSideControl = new(
        "panelSide",
        "Panel side",
        ControlKind.Choice,
        "Dock the active panel on the left or right edge of the workspace · applies live",
        PanelSideChoices);

    private static readonly Control PanelDockWidthControl = new(
        "panelDockWidth",
        "Panel width",
        ControlKind.Number,
        "Panel dock width in columns (22..80, 0 = auto) · Enter edits inline; drag the dock border");

    private static readonly Control[] PanelLayoutControls =
    [
        PanelsPlacementControl,
        PanelSideControl,
        PanelDockWidthControl,
    ];

    private static readonly Category[] CategoryDefinitions =
    [
        new("General", [
            new ControlGroup("Session", [
                new("model", "Model", ControlKind.Value, "Current model · Enter opens the model flow and keeps this row"),
                new("provider", "Provider", ControlKind.Value, "Provider for the session · changing it filters compatible models"),
                new("agent", "Agent", ControlKind.Value, "Active agent · change the profile without restarting"),
            ]),
            new ControlGroup("Behavior", [
                new("resumeCwd", "Resume CWD", ControlKind.Toggle, "Reopen the latest session for this working directory"),
            ]),
        ]),
        new("Appearance", [
            new ControlGroup("Theme", [
                new("theme", "Theme", ControlKind.Choice, "Color palette · arrows preview, Enter applies to config", ThemeChoices),
                new("tokenDetail", "Tokens", ControlKind.Choice, "Token usage detail in the status footer", TokenChoices),
            ]),
            new ControlGroup("Sidebar", [
                new("sidebarPreset", "Sidebar position", ControlKind.Choice, "Where sessions live: Left or Right sidebar, Top strip, icon Rail, or Off (sessions picker only) · applies live", ShellPresetChoices),
                new("sidebarSide", "Sidebar side", ControlKind.Choice, "Dock the expanded sidebar on the left or right edge · applies live", SidebarSideChoices),
                new("sidebarWidth", "Sidebar width", ControlKind.Number, "Expanded sidebar width in columns (22..40) · Enter edits inline"),
                new("contextSidebarWidth", "Context width", ControlKind.Number, "Right context sidebar width in columns (22..40) · Enter edits inline"),
                new("contextSidebarCollapsed", "Context collapsed", ControlKind.Toggle, "Fold the right context sidebar into its compact rail"),
            ]),
            new ControlGroup("Mascot", [
                new("mascot", "Mascot", ControlKind.Choice, "Mascot rendering mode · Auto picks Kitty where supported, otherwise 3D", MascotChoices),
                new("mascotCandidate", "Mascot character", ControlKind.Choice, "Rendered mascot character · applies live; Welcome scene auto follows it", MascotCandidateChoices),
                new("mascotPack", "Mascot pack", ControlKind.Choice, "Built-in or discovered mascot pack", PackChoices),
                new("mascotStyle", "Mascot style", ControlKind.Choice, "Mascot art direction", MascotStyleChoices),
                new("quips", "Quips", ControlKind.Choice, "Local mascot quips", QuipChoices),
                new("quipLocale", "Quip language", ControlKind.Choice, "Language for mascot quips", QuipLocaleChoices),
            ]),
            new ControlGroup("Welcome", [
                new("welcomeScene", "Welcome scene", ControlKind.Choice, "Welcome splash scene · auto follows the selected mascot; a pinned scene wins for the splash", WelcomeSceneChoices),
                new("welcomeBackdrop", "Welcome backdrop", ControlKind.Choice, "Welcome stage backdrop", WelcomeBackdropChoices),
                new("welcomeEffects", "Welcome effects", ControlKind.Choice, "Welcome stage effect intensity", WelcomeEffectsChoices),
                new("welcomeTransition", "Welcome transition", ControlKind.Choice, "Welcome-to-workspace reveal", WelcomeTransitionChoices),
            ]),
            new ControlGroup("Accessibility", [
                new("hints", "Hints", ControlKind.Toggle, "Show keyboard hints at the bottom of overlays and the shell"),
            ]),
        ]),
        new("Panels", []),
        new("Models", [
            new ControlGroup("Model", [
                new("model", "Model", ControlKind.Value, "Current model · Enter opens the model flow and keeps this row"),
                new("provider", "Provider", ControlKind.Value, "Provider · changing it filters compatible models"),
            ]),
        ]),
        new("Providers", [
            new ControlGroup("Provider", [
                new("provider", "Provider", ControlKind.Value, "Current provider · Enter opens the provider flow or selector"),
            ]),
        ]),
        new("Keys", [
            new ControlGroup("API keys", [
                new("providerAuth", "Provider keys", ControlKind.Action, "Open provider auth to add, replace or remove API keys (User scope)"),
            ]),
        ]),
        new("Advanced", [
            new ControlGroup("Input", [
                new("vim", "Vim mode", ControlKind.Toggle, "Start the composer in vim mode"),
            ]),
            new ControlGroup("Plugins", [
                new("autoReloadPlugins", "Auto-reload plugins", ControlKind.Toggle, "Reload changed plugins in the REPL"),
                new("pluginsEnabled", "Plugins enabled", ControlKind.Toggle, "Enable plugin loading for new sessions"),
                new("skillFreshness", "Skill freshness pill", ControlKind.Toggle, "Show the skill freshness pill"),
            ]),
            new ControlGroup("Diagnostics", [
                new("showDiagnostics", "Show diagnostics", ControlKind.Toggle, "Show diagnostics panel entries"),
                new("showTrace", "Show trace section", ControlKind.Toggle, "Show the trace section"),
            ]),
        ]),
    ];

    private static readonly string[] Categories = [.. CategoryDefinitions.Select(category => category.Title)];

    /// <summary>Category titles in sidebar order (used by UI debug scenarios and gallery validation).</summary>
    public static IReadOnlyList<string> CategoryTitles => Categories;
    private static readonly int PanelsCategoryIndex = Array.IndexOf(Categories, "Panels");
    private static readonly Control[][] ControlsByCategory =
        [.. CategoryDefinitions.Select(category => category.Groups.SelectMany(group => group.Controls).ToArray())];
    private static readonly Row[][] RowsByCategory = [.. CategoryDefinitions.Select(BuildRows)];

    private readonly SettingsController _controller;
    private SettingsContext _context;
    private SettingsContext _openContext;
    private int _categoryIndex;
    private int _controlIndex;
    private int _scrollOffset;
    private bool _focusControls;
    private Rect _lastBox;
    private Rect[] _categoryHits = [];
    private Rect[] _controlHits = [];
    private Rect _searchHit;

    private bool _searchActive;
    private string _searchQuery = string.Empty;
    private string? _themePreview;
    private string? _resetConfirmId;

    private Control? _editingControl;
    private string? _editingId;
    private string _editInitial = string.Empty;
    private string _draft = string.Empty;
    private int _draftCursor;
    private int _suggestionIndex;
    private int _editScrollOffset;
    private IReadOnlyList<string> _suggestions = Array.Empty<string>();
    private Rect[] _suggestionHits = [];
    private string _editError = string.Empty;
    private Control[] _panelControls = Array.Empty<Control>();
    private IReadOnlyList<SettingsPanelOption> _cachedPanels = Array.Empty<SettingsPanelOption>();
    private string? _captureShortcutId;
    private Control? _captureShortcutControl;

    /// <summary>Creates the window over a controller.</summary>
    public SettingsWindow(SettingsController controller, SettingsContext? context = null)
    {
        ArgumentNullException.ThrowIfNull(controller);
        _controller = controller;
        _context = context ?? new SettingsContext();
        _openContext = _context;
        RefreshPanelControls();
    }

    /// <summary>True while a panel shortcut row waits for the next chord.</summary>
    public bool IsCapturingShortcut => _captureShortcutId is not null;

    /// <summary>Inline layout schematic for the current settings, one line per reference viewport.</summary>
    public IReadOnlyList<string> PanelPreviewLines => PanelLayoutPreview.Build(_controller.Current);

    /// <summary>True while the window is up.</summary>
    public bool Visible { get; private set; }

    /// <summary>Selected category index.</summary>
    public int CategoryIndex => _categoryIndex;

    /// <summary>Selected category title.</summary>
    public string CategoryTitle => Categories[_categoryIndex];

    /// <summary>Selected control index within the active list.</summary>
    public int ControlIndex => _controlIndex;

    /// <summary>True when keyboard focus is in the right-hand controls.</summary>
    public bool FocusOnControls => _focusControls;

    /// <summary>Settings controller backing the window.</summary>
    public SettingsController Controller => _controller;

    /// <summary>True while a model/provider/agent or inline number editor is open.</summary>
    public bool IsEditing => _editingId is not null;

    /// <summary>Current draft text of the open editor.</summary>
    public string EditDraft => _draft;

    /// <summary>True while the header search input owns printable keys.</summary>
    public bool IsSearching => _searchActive;

    /// <summary>Current search query.</summary>
    public string SearchQuery => _searchQuery;

    /// <summary>True while the selected row awaits a second <c>r</c> to reset.</summary>
    public bool IsResetPending => _resetConfirmId is not null;

    /// <summary>True when the selected row differs from its default.</summary>
    public bool SelectedIsModified => SelectedControl() is { } control && IsModified(control);

    /// <summary>Staged theme preview waiting for Enter, or empty when none is staged.</summary>
    public string ThemePreview => _themePreview ?? string.Empty;

    /// <summary>Updates discovered mascot packs and locales after a catalog reload.</summary>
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

    /// <summary>Updates the model selector choices after the host loads the catalog.</summary>
    public void UpdateModelChoices(IReadOnlyList<string> choices)
    {
        ArgumentNullException.ThrowIfNull(choices);
        _context = _context with { ModelChoices = choices };
        _openContext = _openContext with { ModelChoices = choices };
    }

    /// <summary>Opens the window.</summary>
    public void Open()
    {
        CancelThemePreview();
        Visible = true;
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

    /// <summary>Closes the window, keeping committed autosaved changes.</summary>
    public void Close()
    {
        CancelThemePreview();
        _searchActive = false;
        _resetConfirmId = null;
        Visible = false;
        ResetEdit();
    }

    /// <summary>Routes one key while the window owns focus.</summary>
    public bool HandleKey(in KeyEvent key)
    {
        if (!Visible || key.EventType == KeyEventType.Release)
        {
            return false;
        }

        if (_captureShortcutId is not null)
        {
            return HandleShortcutCaptureKey(in key);
        }

        if (key.Modifiers.IsCommandModifier())
        {
            return false;
        }

        if (_editingId is not null)
        {
            return HandleEditKey(in key);
        }

        if (_searchActive)
        {
            return HandleSearchKey(in key);
        }

        switch (key.Key)
        {
            case KeyCode.Escape:
                if (_resetConfirmId is not null)
                {
                    _resetConfirmId = null;
                    return true;
                }

                if (_searchQuery.Length > 0)
                {
                    ClearSearch();
                    return true;
                }

                Close();
                return true;

            case KeyCode.Tab:
                _focusControls = !_focusControls;
                return true;

            case KeyCode.Up:
                if (_focusControls)
                {
                    MoveControl(-1);
                }
                else
                {
                    SetCategory(_categoryIndex - 1);
                }

                return true;

            case KeyCode.Down:
                if (_focusControls)
                {
                    MoveControl(1);
                }
                else
                {
                    SetCategory(_categoryIndex + 1);
                }

                return true;

            case KeyCode.Left:
                if (!_focusControls)
                {
                    SetCategory(_categoryIndex - 1);
                    return true;
                }

                return SelectedControl() is { } leftControl && Cycle(leftControl, -1);

            case KeyCode.Right:
                if (!_focusControls)
                {
                    _focusControls = true;
                    return true;
                }

                return SelectedControl() is { } rightControl && Cycle(rightControl, 1);

            case KeyCode.Enter:
                if (!_focusControls)
                {
                    _focusControls = true;
                    return true;
                }

                return SelectedControl() is { } enterControl && Activate(enterControl);

            case KeyCode.Char when key.Modifiers.AcceptsTypedChar() && key.Character.Value == '/':
                BeginSearch();
                return true;

            case KeyCode.Char when _focusControls && key.Modifiers.AcceptsTypedChar():
                if (key.Character.Value == ' ')
                {
                    return SelectedControl() is { } spaceControl && Activate(spaceControl);
                }

                if (key.Character.Value == 'r')
                {
                    return HandleResetKey();
                }

                return false;

            case KeyCode.Backspace when _focusControls:
                _focusControls = false;
                return true;

            case KeyCode.Home when !_focusControls:
                SetCategory(0);
                return true;

            case KeyCode.End when !_focusControls:
                SetCategory(Categories.Length - 1);
                return true;

            default:
                return false;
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

        Control? control = _captureShortcutControl;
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

    private bool BeginShortcutCapture(Control control)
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

    /// <summary>
    /// Left-click at screen cell (<paramref name="column" />, <paramref name="row" />):
    /// selects a category or control, opens a value editor, flips a toggle or
    /// cycles a choice/number (left half backward, right half forward).
    /// </summary>
    public bool TryHandleMouse(int column, int row)
    {
        if (!Visible)
        {
            return false;
        }

        for (int i = 0; i < _categoryHits.Length && i < Categories.Length; i++)
        {
            if (_categoryHits[i].Contains(column, row))
            {
                CancelThemePreview();
                _searchActive = false;
                _searchQuery = string.Empty;
                SetCategory(i);
                _focusControls = false;
                return true;
            }
        }

        if (_searchHit.Width > 0 && _searchHit.Contains(column, row))
        {
            _captureShortcutId = null;
            _captureShortcutControl = null;
            _searchActive = true;
            _focusControls = true;
            return true;
        }

        if (_editingId is not null)
        {
            for (int i = 0; i < _suggestionHits.Length && i < _suggestions.Count; i++)
            {
                if (!_suggestionHits[i].Contains(column, row))
                {
                    continue;
                }

                _suggestionIndex = i;
                _draft = _suggestions[i];
                _draftCursor = _draft.Length;
                CommitEdit();
                return true;
            }

            return _lastBox.Contains(column, row);
        }

        if (_searchActive)
        {
            _searchActive = false;
            _focusControls = true;
        }

        Control[] controls = ActiveControls();
        for (int i = 0; i < _controlHits.Length && i < controls.Length; i++)
        {
            if (!_controlHits[i].Contains(column, row))
            {
                continue;
            }

            _focusControls = true;
            if (_controlIndex != i)
            {
                CancelThemePreview();
            }

            _controlIndex = i;
            _resetConfirmId = null;
            _captureShortcutId = null;
            _captureShortcutControl = null;
            Control control = controls[i];
            if (control.Kind == ControlKind.Toggle)
            {
                _ = Activate(control);
            }
            else if (control.Kind == ControlKind.Value)
            {
                _ = Activate(control);
            }
            else if (control.Kind == ControlKind.Action)
            {
                _ = Activate(control);
            }
            else if (control.Kind == ControlKind.Shortcut)
            {
                _ = Activate(control);
            }
            else if (control.Kind == ControlKind.Number)
            {
                Rect hit = _controlHits[i];
                _ = Cycle(control, column < hit.X + (hit.Width / 2) ? -1 : 1);
            }
            else if (control.Kind == ControlKind.Choice)
            {
                Rect hit = _controlHits[i];
                _ = Cycle(control, column < hit.X + (hit.Width / 2) ? -1 : 1);
            }

            return true;
        }

        return _lastBox.Contains(column, row);
    }

    private void SetCategory(int next)
    {
        CancelThemePreview();
        ResetEdit();
        _resetConfirmId = null;
        _categoryIndex = Math.Clamp(next, 0, Categories.Length - 1);
        Control[] active = ActiveControls();
        _controlIndex = active.Length > 0 ? 0 : -1;
        _scrollOffset = 0;
    }

    private static Row[] BuildRows(Category category) => BuildRows(category.Groups);

    private static Row[] BuildRows(ControlGroup[] groups)
    {
        var rows = new List<Row>();
        bool grouped = groups.Length > 1;
        int controlIndex = 0;
        for (int g = 0; g < groups.Length; g++)
        {
            if (g > 0)
            {
                rows.Add(new Row(RowKind.Spacer, -1, string.Empty));
            }

            if (grouped)
            {
                rows.Add(new Row(RowKind.Header, -1, groups[g].Title));
            }

            foreach (Control _ in groups[g].Controls)
            {
                rows.Add(new Row(RowKind.Control, controlIndex++, string.Empty));
            }
        }

        return [.. rows];
    }

    private void RefreshPanelControls()
    {
        _cachedPanels = _context.Panels;
        var controls = new List<Control>(PanelLayoutControls.Length + (_cachedPanels.Count * 2));
        controls.AddRange(PanelLayoutControls);
        foreach (SettingsPanelOption panel in _cachedPanels)
        {
            controls.Add(new Control(
                "panelEnabled:" + panel.Id,
                "Enable " + panel.Title,
                ControlKind.Toggle,
                "Show " + panel.Title + " in Ctrl+P, the Panels picker and its shortcut"));
        }

        foreach (SettingsPanelOption panel in _cachedPanels)
        {
            controls.Add(new Control(
                "panelShortcut:" + panel.Id,
                panel.Title,
                ControlKind.Shortcut,
                "Shortcut for " + panel.Title + " · Enter captures a new chord · r resets the default"));
        }

        _panelControls = [.. controls];
    }

    private ControlGroup[] PanelGroups()
    {
        if (!ReferenceEquals(_cachedPanels, _context.Panels))
        {
            RefreshPanelControls();
        }

        if (_cachedPanels.Count == 0)
        {
            return [new ControlGroup("Layout", PanelLayoutControls)];
        }

        int count = _cachedPanels.Count;
        int layoutCount = PanelLayoutControls.Length;
        return
        [
            new ControlGroup("Layout", PanelLayoutControls),
            new ControlGroup("Panels", _panelControls[layoutCount..(layoutCount + count)]),
            new ControlGroup("Shortcuts", _panelControls[(layoutCount + count)..]),
        ];
    }

    private Control[] ControlsForCategory(int index)
    {
        if (index != PanelsCategoryIndex)
        {
            return ControlsByCategory[index];
        }

        if (!ReferenceEquals(_cachedPanels, _context.Panels))
        {
            RefreshPanelControls();
        }

        return _panelControls;
    }

    private Row[] RowsForCategory(int index) =>
        index == PanelsCategoryIndex ? BuildRows(PanelGroups()) : RowsByCategory[index];

    private Control? SelectedControl()
    {
        Control[] controls = ActiveControls();
        return _controlIndex >= 0 && _controlIndex < controls.Length ? controls[_controlIndex] : null;
    }

    private Control[] ActiveControls()
    {
        if (_searchQuery.Length == 0)
        {
            return ControlsForCategory(_categoryIndex);
        }

        var matches = new List<Control>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string query = _searchQuery;
        for (int c = 0; c < CategoryDefinitions.Length; c++)
        {
            string title = Categories[c];
            foreach (Control control in ControlsForCategory(c))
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

    private static bool Matches(Control control, string categoryTitle, string query) =>
        control.Label.Contains(query, StringComparison.OrdinalIgnoreCase)
        || control.Id.Contains(query, StringComparison.OrdinalIgnoreCase)
        || control.Description.Contains(query, StringComparison.OrdinalIgnoreCase)
        || categoryTitle.Contains(query, StringComparison.OrdinalIgnoreCase);

    private Row[] ActiveRows(Control[] controls)
    {
        if (_searchQuery.Length == 0)
        {
            return RowsForCategory(_categoryIndex);
        }

        var rows = new Row[controls.Length];
        for (int i = 0; i < controls.Length; i++)
        {
            rows[i] = new Row(RowKind.Control, i, string.Empty);
        }

        return rows;
    }

    private void MoveControl(int delta)
    {
        Control[] controls = ActiveControls();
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

    private bool Activate(Control control)
    {
        UiSettings current = _controller.Current;
        if (control.Kind == ControlKind.Toggle)
        {
            return SetValue(control, ValueOf(current, control.Id, _context) == "1" ? "0" : "1");
        }

        if (control.Kind == ControlKind.Value)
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

        if (control.Kind == ControlKind.Action)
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

        if (control.Kind == ControlKind.Shortcut)
        {
            return BeginShortcutCapture(control);
        }

        if (control.Kind == ControlKind.Number)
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

    private bool Cycle(Control control, int delta)
    {
        if (control.Kind == ControlKind.Action)
        {
            return false;
        }

        if (control.Kind == ControlKind.Value)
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

        if (control.Kind == ControlKind.Number)
        {
            int currentWidth = control.Id == "contextSidebarWidth"
                ? _controller.Current.ContextSidebarWidth
                : _controller.Current.SidebarWidth;
            int nextWidth = Math.Clamp(currentWidth + (delta * SideBarLayout.ResizeStep), ShellChromeConfig.MinWidth, ShellChromeConfig.MaxWidth);
            return nextWidth != currentWidth && SetValue(control, nextWidth.ToString(CultureInfo.InvariantCulture));
        }

        if (control.Kind != ControlKind.Choice)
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

    private void CancelThemePreview()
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
        Control? control = SelectedControl();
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

    private void ResetControl(Control control)
    {
        if (control.Kind == ControlKind.Action)
        {
            _editError = control.Label + " has no default";
            return;
        }

        CancelThemePreview();
        if (control.Kind == ControlKind.Value)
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

        if (!SetValue(control, DefaultWireValue(control.Id)))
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

    private IReadOnlyList<string> OptionsOf(Control control)
    {
        if (control.Id == "mascotPack")
        {
            var packs = new List<string>(1 + _context.MascotPacks.Count) { MascotPack.BuiltInId };
            foreach (string pack in _context.MascotPacks)
            {
                if (!string.IsNullOrWhiteSpace(pack) && !packs.Contains(pack, StringComparer.OrdinalIgnoreCase))
                {
                    packs.Add(pack);
                }
            }
            return packs;
        }

        if (control.Id == "mascotCandidate")
        {
            var candidates = new List<string>(MascotCandidateChoices.Length + _context.MascotPacks.Count);
            candidates.AddRange(MascotCandidateChoices);
            foreach (string pack in _context.MascotPacks)
            {
                if (string.IsNullOrWhiteSpace(pack))
                    continue;
                string custom = "custom:" + pack;
                if (!candidates.Contains(custom, StringComparer.OrdinalIgnoreCase))
                {
                    candidates.Add(custom);
                }
            }
            string current = NormalizeCandidate(_controller.Current.MascotCandidate);
            if (current.Length > 0 && !candidates.Contains(current, StringComparer.OrdinalIgnoreCase))
            {
                candidates.Add(current);
            }
            return candidates;
        }

        if (control.Id == "quipLocale" && _context.QuipLocales.Count > 0)
        {
            var locales = new List<string>(QuipLocaleChoices);
            foreach (string locale in _context.QuipLocales)
            {
                if (!string.IsNullOrWhiteSpace(locale) && !locales.Contains(locale, StringComparer.OrdinalIgnoreCase))
                {
                    locales.Add(locale);
                }
            }
            return locales;
        }

        return control.Options ?? Array.Empty<string>();
    }

    private IReadOnlyList<string> OptionsForValue(Control control) => control.Id switch
    {
        "model" => ModelOptions(),
        "provider" => _context.ProviderChoices,
        "agent" => _context.AgentChoices,
        _ => Array.Empty<string>(),
    };

    private IReadOnlyList<string> ModelOptions()
    {
        IReadOnlyList<string> all = _context.ModelChoices;
        if (all.Count == 0 || string.IsNullOrWhiteSpace(_context.Provider))
        {
            return all;
        }

        var compatible = new List<string>();
        foreach (string choice in all)
        {
            if (string.IsNullOrWhiteSpace(choice)
                || ModelRef.TryParse(choice) is not { IsSuccess: true, Value: var reference })
            {
                continue;
            }

            if (string.Equals(reference.ProviderId.Value, _context.Provider, StringComparison.OrdinalIgnoreCase))
            {
                compatible.Add(choice);
            }
        }

        return compatible.Count > 0 ? compatible : all;
    }

    private void BeginEdit(Control control)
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
        _controlHits = [];
        _suggestionHits = [];
        _suggestions = control.Kind == ControlKind.Number
            ? Array.Empty<string>()
            : FilterSuggestions(control, keepAll: true);
        int match = FindOptionIndex(_suggestions, control.Id, draft);
        _suggestionIndex = match >= 0 ? match : 0;
    }

    private IReadOnlyList<string> FilterSuggestions(Control control, bool keepAll)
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
        if (_editingControl is null || _editingControl.Kind == ControlKind.Number)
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
        if (_editingControl is null || _editingControl.Kind == ControlKind.Number)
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

        if (_editingControl.Kind == ControlKind.Number)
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

    private void ResetEdit()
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
        _suggestionHits = [];
        _controlHits = [];
        _editError = string.Empty;
    }

    private bool ApplySessionValue(Control control, string value)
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

    private Result ValidateSessionValue(Control control, string trimmed)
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

    private Result<SettingsContext> ApplyLocalValue(Control control, string trimmed)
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

    private bool SetValue(Control control, string value)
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
                        : ShellChromeConfig.ClampPanelWidth(parsedPanelWidth)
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
            "mascotCandidate" => NormalizeCandidate(settings.MascotCandidate),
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

    private string ActiveValue(Control control)
    {
        if (control.Id == "theme" && _themePreview is not null)
        {
            return _themePreview;
        }

        if (_editingId == control.Id && control.Kind == ControlKind.Number)
        {
            return _draft;
        }

        return ValueOf(_controller.Current, control.Id, _context);
    }

    private bool IsModified(Control control)
    {
        if (control.Kind == ControlKind.Action)
        {
            return false;
        }

        if (control.Kind == ControlKind.Value)
        {
            string current = ValueOf(_controller.Current, control.Id, _context);
            string initial = ValueOf(_controller.Current, control.Id, _openContext);
            return !string.Equals(current, initial, StringComparison.Ordinal);
        }

        string active = ActiveValue(control);
        string defaultValue = DefaultWireValue(control.Id);
        return !string.Equals(active, defaultValue, StringComparison.OrdinalIgnoreCase);
    }

    private static string DefaultWireValue(string id)
    {
        if (id.StartsWith("panelEnabled:", StringComparison.Ordinal))
        {
            return "1";
        }

        if (id.StartsWith("panelShortcut:", StringComparison.Ordinal))
        {
            return PanelShortcuts.DefaultFor(id["panelShortcut:".Length..]);
        }

        return id switch
        {
            "theme" => UiSettings.Default.Theme,
            "tokenDetail" => UiSettings.ToWire(UiSettings.Default.TokenMode),
            "sidebarPreset" => UiSettings.Default.ShellPreset,
            "sidebarSide" => UiSettings.ToWire(UiSettings.Default.SidebarSide),
            "sidebarWidth" => UiSettings.Default.SidebarWidth.ToString(CultureInfo.InvariantCulture),
            "contextSidebarWidth" => UiSettings.Default.ContextSidebarWidth.ToString(CultureInfo.InvariantCulture),
            "contextSidebarCollapsed" => UiSettings.Default.ContextSidebarCollapsed ? "1" : "0",
            "panelsPlacement" => UiSettings.ToWire(UiSettings.Default.Panels),
            "panelSide" => UiSettings.ToWire(UiSettings.Default.PanelSide),
            "panelDockWidth" => UiSettings.Default.PanelWidth.ToString(CultureInfo.InvariantCulture),
            "mascot" => UiSettings.ToWire(UiSettings.Default.Mascot),
            "mascotCandidate" => NormalizeCandidate(UiSettings.Default.MascotCandidate),
            "quips" => UiSettings.ToWire(UiSettings.Default.Quips),
            "quipLocale" => UiSettings.Default.QuipLocale,
            "mascotPack" => UiSettings.Default.MascotPack,
            "resumeCwd" => UiSettings.Default.ResumeCwd ? "1" : "0",
            "mascotStyle" => UiSettings.ToWire(UiSettings.Default.MascotStyle),
            "welcomeBackdrop" => UiSettings.ToWire(UiSettings.Default.WelcomeBackdrop),
            "welcomeScene" => UiSettings.ToWireWelcomeScene(UiSettings.Default.WelcomeScene),
            "welcomeEffects" => UiSettings.ToWire(UiSettings.Default.WelcomeEffects),
            "welcomeTransition" => UiSettings.ToWire(UiSettings.Default.WelcomeTransition),
            "hints" => UiSettings.Default.Hints ? "1" : "0",
            "vim" => UiSettings.Default.VimEnabled ? "1" : "0",
            "autoReloadPlugins" => UiSettings.Default.AutoReloadPlugins ? "1" : "0",
            "pluginsEnabled" => UiSettings.Default.PluginsEnabled ? "1" : "0",
            "skillFreshness" => UiSettings.Default.SkillFreshnessPill ? "1" : "0",
            "showDiagnostics" => UiSettings.Default.ShowDiagnostics ? "1" : "0",
            "showTrace" => UiSettings.Default.ShowTrace ? "1" : "0",
            _ => string.Empty,
        };
    }

    private string DefaultValueOf(Control control) => control.Id switch
    {
        "model" => _openContext.Model,
        "provider" => _openContext.Provider,
        "agent" => _openContext.Agent,
        _ => string.Empty,
    };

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

        int rows = Math.Max(RowsForCategory(_categoryIndex).Length + 1, Categories.Length) + 5;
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
        if (!Visible)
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
        _categoryHits = new Rect[Categories.Length];
        _controlHits = [];
        _suggestionHits = [];
        _searchHit = default;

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

        for (int i = 0; i < Categories.Length && contentY + 1 + i <= contentBottom; i++)
        {
            bool active = i == _categoryIndex;
            bool focused = active && !_focusControls && !_searchActive;
            string text = (active ? "› " : "  ") + Categories[i];
            CellStyle style = focused
                ? PanelChrome.FocusRingStyle
                : active ? new CellStyle(ChatPalette.Text, attrs: StyleAttr.Bold) : ChatPalette.Dim;
            buffer.SetText(contentX, contentY + 1 + i, PanelChrome.FitOverlayText(text, LeftWidth - 1), style);
            _categoryHits[i] = new Rect(contentX, contentY + 1 + i, LeftWidth - 1, 1);
        }

        int scopeY = contentY + Categories.Length + 3;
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

        if (_editingControl is not null && _editingControl.Kind != ControlKind.Number)
        {
            PaintEditor(buffer, box, contentY, contentBottom, rightX, rightW);
            PaintFooter(buffer, contentX, contentBottom, innerW, CurrentError,
                _controller.Current.Hints ? EditHints : string.Empty);
            return;
        }

        Control[] controls = ActiveControls();
        if (_controlIndex >= controls.Length)
        {
            _controlIndex = controls.Length > 0 ? controls.Length - 1 : -1;
        }

        Row[] rows = ActiveRows(controls);
        int listTop = contentY + 2;
        int detailY = box.Bottom - 3;
        bool showPreview = _categoryIndex == PanelsCategoryIndex && _searchQuery.Length == 0 && _editingControl is null;
        int previewTop = detailY - (showPreview ? PreviewRows : 0);
        int listRows = Math.Max(0, previewTop - listTop);
        ScrollSelectedIntoView(rows, listRows);
        _controlHits = new Rect[controls.Length];
        for (int i = 0; i < listRows && _scrollOffset + i < rows.Length; i++)
        {
            Row row = rows[_scrollOffset + i];
            int y = listTop + i;
            if (row.Kind == RowKind.Spacer)
            {
                continue;
            }

            if (row.Kind == RowKind.Header)
            {
                buffer.SetText(rightX, y, PanelChrome.FitOverlayText(row.Title, rightW), GroupHeaderStyle);
                continue;
            }

            int controlIndex = row.ControlIndex;
            if (controlIndex < 0 || controlIndex >= controls.Length)
            {
                continue;
            }

            Control control = controls[controlIndex];
            bool selected = _focusControls && controlIndex == _controlIndex;
            bool editingThis = selected && _editingId == control.Id && control.Kind == ControlKind.Number;
            string text = FormatRow(control, selected, editingThis, rightW);
            CellStyle style = selected ? PanelChrome.FocusRingStyle : ChatPalette.ToolArgs;
            buffer.SetText(rightX, y, text, style);
            _controlHits[controlIndex] = new Rect(rightX, y, rightW, 1);
        }

        if (listRows > 0)
        {
            _ = Scrollbar.TryPaint(buffer, new Rect(box.Right - 1, listTop, 1, listRows), rows.Length, _scrollOffset, listRows);
        }

        if (showPreview && previewTop >= listTop && previewTop < detailY)
        {
            buffer.SetText(rightX, previewTop, PanelChrome.FitOverlayText("Preview (active panel)", rightW), GroupHeaderStyle);
            IReadOnlyList<string> preview = PanelLayoutPreview.Build(_controller.Current);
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
            Control? selectedControl = SelectedControl();
            string detail = DetailText(selectedControl);
            CellStyle detailStyle = _resetConfirmId is not null
                ? new CellStyle(ChatPalette.Warning)
                : ChatPalette.Dim;
            if (detail.Length > 0)
            {
                buffer.SetText(rightX, detailY, PanelChrome.FitOverlayText(detail, rightW), detailStyle);
            }
        }

        string hints = !_controller.Current.Hints
            ? string.Empty
            : _searchActive
                ? SearchHints
                : _captureShortcutId is not null
                    ? CaptureHints
                    : _editingId is not null ? EditHints : NormalHints;
        PaintFooter(buffer, contentX, contentBottom, innerW, CurrentError, hints);
    }

    private void PaintHeader(ScreenBuffer buffer, Rect box, int contentX, int contentY, int innerW)
    {
        buffer.SetText(contentX, contentY, PanelChrome.FitOverlayText("SETTINGS", innerW), PanelChrome.TitleStyle);
        int titleWidth = UnicodeWidth.Width("SETTINGS");
        int searchX = contentX + titleWidth + 2;
        string status = "● autosaved";
        int statusWidth = UnicodeWidth.Width(status);
        int statusX = box.Right - Padding - 1 - statusWidth;
        int searchBudget = Math.Max(0, statusX - searchX - 1);
        if (searchBudget > 0)
        {
            string searchText = _searchActive
                ? "Search: " + _searchQuery + "▌"
                : _searchQuery.Length > 0
                    ? "Search: " + _searchQuery
                    : "Search settings…  /";
            CellStyle searchStyle = _searchActive ? PanelChrome.FocusRingStyle : ChatPalette.Dim;
            buffer.SetText(searchX, contentY, PanelChrome.FitOverlayText(searchText, searchBudget), searchStyle);
            _searchHit = new Rect(searchX, contentY, searchBudget, 1);
        }

        if (string.IsNullOrEmpty(_controller.LastError))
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

    private string FormatRow(Control control, bool selected, bool editingNumber, int width)
    {
        string marker = selected ? "› " : "  ";
        string label = control.Label + (IsModified(control) ? "*" : string.Empty);
        string labelCell = PadRight(PanelChrome.FitOverlayText(label, LabelWidth, ellipsis: false), LabelWidth);
        string value = ActiveValue(control);
        string displayValue = control.Id switch
        {
            "panelsPlacement" => UiSettings.PanelsPlacementLabel(value, _controller.Current.PanelSide),
            "panelDockWidth" => value == "0" ? "auto" : value,
            "mascotCandidate" => MascotCandidateLabel(value),
            _ => value,
        };
        string controlText = control.Kind switch
        {
            ControlKind.Toggle => value == "1" ? "[x] On" : "[ ] Off",
            ControlKind.Choice => "‹ " + displayValue + " ›",
            ControlKind.Number => editingNumber
                ? "‹ " + _draft.Insert(Math.Clamp(_draftCursor, 0, _draft.Length), "▌") + " ›"
                : "‹ " + value + " ›",
            ControlKind.Value => value + " ›",
            ControlKind.Action => "Open ›",
            ControlKind.Shortcut => ShortcutDisplay(control, value),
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

    private string ShortcutDisplay(Control control, string value)
    {
        string panelId = control.Id["panelShortcut:".Length..];
        if (string.Equals(_captureShortcutId, panelId, StringComparison.Ordinal))
        {
            return "‹ press chord… ›";
        }

        string text = value.Length == 0 ? "(none)" : value;
        return _controller.Current.IsPanelEnabled(panelId) ? text : text + " (off)";
    }

    private static string PadRight(string text, int width)
    {
        int current = UnicodeWidth.Width(text);
        return current >= width ? text : text + new string(' ', width - current);
    }

    private string DetailText(Control? control)
    {
        if (control is null)
        {
            return _searchQuery.Length > 0 ? "No settings match \"" + _searchQuery + "\"" : string.Empty;
        }

        if (_resetConfirmId == control.Id)
        {
            return "Reset " + control.Label + " to default? press r again · Esc cancel";
        }

        if (_captureShortcutId is not null
            && string.Equals(control.Id, "panelShortcut:" + _captureShortcutId, StringComparison.Ordinal))
        {
            return "Press a new chord (Ctrl or Alt plus key) · Esc cancel";
        }

        if (control.Id == "theme" && _themePreview is not null)
        {
            return "preview " + _themePreview + " · Enter apply · Esc cancel · " + control.Description;
        }

        return control.Description;
    }

    private void PaintEditor(ScreenBuffer buffer, Rect box, int contentY, int contentBottom, int rightX, int rightW)
    {
        Control? control = _editingControl;
        if (control is null)
        {
            return;
        }

        buffer.SetText(rightX, contentY, PanelChrome.FitOverlayText("Edit " + control.Label, rightW), PanelChrome.TitleStyle);
        int cursor = Math.Clamp(_draftCursor, 0, _draft.Length);
        string draftText = "> " + _draft.Insert(cursor, "▌");
        buffer.SetText(rightX, contentY + 1, PanelChrome.FitOverlayText(draftText, rightW), PanelChrome.FocusRingStyle);

        string header = _editingId switch
        {
            "model" => "Models",
            "provider" => "Providers",
            "agent" => "Agents",
            _ => "Values",
        };
        buffer.SetText(rightX, contentY + 2, PanelChrome.FitOverlayText(header, rightW), GroupHeaderStyle);

        int listTop = contentY + 3;
        int listRows = Math.Max(0, contentBottom - listTop);
        if (_suggestions.Count == 0)
        {
            if (listRows > 0)
            {
                string empty = OptionsForValue(control).Count == 0 ? "Type a value and press Enter" : "(no matches)";
                buffer.SetText(rightX, listTop, PanelChrome.FitOverlayText(empty, rightW), ChatPalette.Dim);
            }

            return;
        }

        if (_suggestionIndex < _editScrollOffset)
        {
            _editScrollOffset = _suggestionIndex;
        }
        else if (_suggestionIndex >= _editScrollOffset + listRows && listRows > 0)
        {
            _editScrollOffset = _suggestionIndex - listRows + 1;
        }

        _editScrollOffset = Math.Clamp(_editScrollOffset, 0, Math.Max(0, _suggestions.Count - Math.Max(1, listRows)));
        _suggestionHits = new Rect[_suggestions.Count];
        for (int i = 0; i < listRows && _editScrollOffset + i < _suggestions.Count; i++)
        {
            int index = _editScrollOffset + i;
            int y = listTop + i;
            bool selected = index == _suggestionIndex;
            string text = PanelChrome.FitOverlayText((selected ? "› " : "  ") + _suggestions[index], rightW);
            buffer.SetText(rightX, y, text, selected ? PanelChrome.FocusRingStyle : ChatPalette.ToolArgs);
            _suggestionHits[index] = new Rect(rightX, y, rightW, 1);
        }

        if (listRows > 0)
        {
            _ = Scrollbar.TryPaint(buffer, new Rect(box.Right - 1, listTop, 1, listRows),
                _suggestions.Count, _editScrollOffset, listRows);
        }
    }

    private string CurrentError => string.IsNullOrEmpty(_editError) ? _controller.LastError : _editError;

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

    private void ScrollSelectedIntoView(Row[] rows, int listRows)
    {
        if (listRows <= 0)
        {
            _scrollOffset = 0;
            return;
        }

        int selectedRow = -1;
        for (int i = 0; i < rows.Length; i++)
        {
            if (rows[i].Kind == RowKind.Control && rows[i].ControlIndex == _controlIndex)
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

    private static string NormalizeCandidate(string? candidate) =>
        UiSettings.NormalizeMascotCandidate(candidate);

    private static UiSettings ApplyCandidate(UiSettings current, string value)
    {
        string normalized = NormalizeCandidate(value);
        if (normalized.StartsWith("custom:", StringComparison.OrdinalIgnoreCase))
        {
            string id = normalized["custom:".Length..];
            return current with { MascotCandidate = normalized, MascotPack = id };
        }
        return current with { MascotCandidate = normalized, MascotPack = MascotPack.BuiltInId };
    }

    private static UiSettings ApplyPack(UiSettings current, string value)
    {
        string pack = string.IsNullOrWhiteSpace(value) ? MascotPack.BuiltInId : value.Trim();
        if (string.Equals(pack, MascotPack.BuiltInId, StringComparison.OrdinalIgnoreCase))
        {
            string candidate = NormalizeCandidate(current.MascotCandidate);
            if (candidate.StartsWith("custom:", StringComparison.OrdinalIgnoreCase))
                candidate = "portopus";
            return current with { MascotPack = MascotPack.BuiltInId, MascotCandidate = candidate };
        }
        return current with { MascotPack = pack, MascotCandidate = "custom:" + pack };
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
