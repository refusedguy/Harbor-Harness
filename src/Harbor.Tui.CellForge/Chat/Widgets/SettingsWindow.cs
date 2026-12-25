using System.Text;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Tui.CellForge.Mascot;

namespace Harbor.Tui.CellForge.Widgets;

/// <summary>
/// Two-column Settings window: categories on the left, real controls on the
/// right. Every edit goes through <see cref="SettingsController"/> and is
/// persisted immediately through the host's <see cref="ISettingsStore"/>.
/// Model, provider and agent edits go through the host callback in
/// <see cref="SettingsContext"/> so they also update the live runtime.
/// </summary>
public sealed class SettingsWindow
{
    public const int MinWidth = 48;
    public const int MaxWidth = 84;
    public const int MinHeight = 10;
    public const int MaxHeight = 28;
    public const string Shortcut = "Ctrl+,";
    public const string SlashCommand = "/settings";

    private const int LeftWidth = 19;
    private const int Padding = 1;
    private const string NormalHints = "Tab column · ↑↓ move · ←→ change · Enter edit · Esc close";
    private const string EditHints = "type to filter · ↑↓ select · Enter save · Esc cancel";
    private static readonly CellStyle GroupHeaderStyle = new(ChatPalette.Muted, attrs: StyleAttr.Bold);

    private enum ControlKind : byte
    {
        Value,
        Toggle,
        Choice,
        Number,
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
        IReadOnlyList<string>? Options = null);

    private sealed record ControlGroup(string Title, Control[] Controls);

    private sealed record Category(string Title, ControlGroup[] Groups);

    private readonly record struct Row(RowKind Kind, int ControlIndex, string Title);

    private static readonly string[] ThemeChoices = [.. UiSettings.ThemeChoices];
    private static readonly string[] TokenChoices = [.. UiSettings.TokenModeChoices];
    private static readonly string[] SidebarChoices = [.. UiSettings.SidebarChoices];
    private static readonly string[] SidebarSideChoices = [.. UiSettings.SidebarSideChoices];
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

    private static readonly Category[] CategoryDefinitions =
    [
        new("General", [
            new ControlGroup("Session", [
                new("model", "Model", ControlKind.Value),
                new("provider", "Provider", ControlKind.Value),
                new("agent", "Agent", ControlKind.Value),
            ]),
            new ControlGroup("Behavior", [
                new("resumeCwd", "Resume working directory", ControlKind.Toggle),
            ]),
        ]),
        new("Appearance", [
            new ControlGroup("Theme", [
                new("theme", "Theme", ControlKind.Choice, ThemeChoices),
                new("tokenDetail", "Tokens", ControlKind.Choice, TokenChoices),
            ]),
            new ControlGroup("Sidebar", [
                new("sidebar", "Sidebar", ControlKind.Choice, SidebarChoices),
                new("sidebarSide", "Sidebar side", ControlKind.Choice, SidebarSideChoices),
                new("sidebarWidth", "Sidebar width", ControlKind.Number),
            ]),
            new ControlGroup("Mascot", [
                new("mascot", "Mascot", ControlKind.Choice, MascotChoices),
                new("mascotCandidate", "Mascot candidate", ControlKind.Choice, MascotCandidateChoices),
                new("mascotPack", "Mascot pack", ControlKind.Choice, PackChoices),
                new("mascotStyle", "Mascot style", ControlKind.Choice, MascotStyleChoices),
                new("quips", "Quips", ControlKind.Choice, QuipChoices),
                new("quipLocale", "Quip language", ControlKind.Choice, QuipLocaleChoices),
            ]),
            new ControlGroup("Welcome", [
                new("welcomeScene", "Welcome scene", ControlKind.Choice, WelcomeSceneChoices),
                new("welcomeBackdrop", "Welcome backdrop", ControlKind.Choice, WelcomeBackdropChoices),
                new("welcomeEffects", "Welcome effects", ControlKind.Choice, WelcomeEffectsChoices),
                new("welcomeTransition", "Welcome transition", ControlKind.Choice, WelcomeTransitionChoices),
            ]),
        ]),
        new("Input & Keys", [
            new ControlGroup("Editing", [
                new("vim", "Vim mode", ControlKind.Toggle),
            ]),
        ]),
        new("Skills & Plugins", [
            new ControlGroup("Plugins", [
                new("autoReloadPlugins", "Auto-reload plugins", ControlKind.Toggle),
                new("pluginsEnabled", "Plugins enabled", ControlKind.Toggle),
                new("skillFreshness", "Skill freshness pill", ControlKind.Toggle),
            ]),
        ]),
        new("Diagnostics", [
            new ControlGroup("Diagnostics", [
                new("showDiagnostics", "Show diagnostics", ControlKind.Toggle),
                new("showTrace", "Show trace section", ControlKind.Toggle),
            ]),
        ]),
    ];

    private static readonly string[] Categories = [.. CategoryDefinitions.Select(category => category.Title)];
    private static readonly Control[][] ControlsByCategory =
        [.. CategoryDefinitions.Select(category => category.Groups.SelectMany(group => group.Controls).ToArray())];
    private static readonly Row[][] RowsByCategory = [.. CategoryDefinitions.Select(BuildRows)];

    private readonly SettingsController _controller;
    private SettingsContext _context;
    private int _categoryIndex;
    private int _controlIndex;
    private int _scrollOffset;
    private bool _focusControls;
    private Rect _lastBox;
    private Rect[] _categoryHits = [];
    private Rect[] _controlHits = [];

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

    /// <summary>Creates the window over a controller.</summary>
    public SettingsWindow(SettingsController controller, SettingsContext? context = null)
    {
        ArgumentNullException.ThrowIfNull(controller);
        _controller = controller;
        _context = context ?? new SettingsContext();
    }

    /// <summary>True while the window is up.</summary>
    public bool Visible { get; private set; }

    /// <summary>Selected category index.</summary>
    public int CategoryIndex => _categoryIndex;

    /// <summary>Selected category title.</summary>
    public string CategoryTitle => Categories[_categoryIndex];

    /// <summary>Selected control index within the category.</summary>
    public int ControlIndex => _controlIndex;

    /// <summary>True when keyboard focus is in the right-hand controls.</summary>
    public bool FocusOnControls => _focusControls;

    /// <summary>Settings controller backing the window.</summary>
    public SettingsController Controller => _controller;

    /// <summary>True while a model/provider/agent value editor is open.</summary>
    public bool IsEditing => _editingId is not null;

    /// <summary>Current draft text of the open value editor.</summary>
    public string EditDraft => _draft;

    /// <summary>Updates the discovered mascot packs and locales after a catalog reload.</summary>
    public void UpdateContext(SettingsContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
    }

    /// <summary>Updates the model selector choices after the host loads the catalog.</summary>
    public void UpdateModelChoices(IReadOnlyList<string> choices)
    {
        ArgumentNullException.ThrowIfNull(choices);
        _context = _context with { ModelChoices = choices };
    }

    /// <summary>Opens the window.</summary>
    public void Open()
    {
        Visible = true;
        _focusControls = false;
        _controlIndex = 0;
        _scrollOffset = 0;
        ResetEdit();
    }

    /// <summary>Closes the window.</summary>
    public void Close()
    {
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

        if (key.Modifiers.IsCommandModifier())
        {
            return false;
        }

        if (_editingId is not null)
        {
            return HandleEditKey(in key);
        }

        Control[] controls = ControlsByCategory[_categoryIndex];
        switch (key.Key)
        {
            case KeyCode.Escape:
                Close();
                return true;

            case KeyCode.Tab:
                _focusControls = !_focusControls;
                return true;

            case KeyCode.Up:
                if (_focusControls)
                {
                    _controlIndex = Math.Clamp(_controlIndex - 1, 0, controls.Length - 1);
                }
                else
                {
                    SetCategory(_categoryIndex - 1);
                }

                return true;

            case KeyCode.Down:
                if (_focusControls)
                {
                    _controlIndex = Math.Clamp(_controlIndex + 1, 0, controls.Length - 1);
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

                return Cycle(controls[_controlIndex], -1);

            case KeyCode.Right:
                if (!_focusControls)
                {
                    _focusControls = true;
                    return true;
                }

                return Cycle(controls[_controlIndex], 1);

            case KeyCode.Enter:
                if (!_focusControls)
                {
                    _focusControls = true;
                    return true;
                }

                return Activate(controls[_controlIndex]);

            case KeyCode.Char when _focusControls && key.Modifiers.AcceptsTypedChar() && key.Character.Value == ' ':
                return Activate(controls[_controlIndex]);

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
                SetCategory(i);
                _focusControls = false;
                return true;
            }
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

        Control[] controls = ControlsByCategory[_categoryIndex];
        for (int i = 0; i < _controlHits.Length && i < controls.Length; i++)
        {
            if (!_controlHits[i].Contains(column, row))
            {
                continue;
            }

            _focusControls = true;
            _controlIndex = i;
            Control control = controls[i];
            if (control.Kind == ControlKind.Toggle)
            {
                _ = Activate(control);
            }
            else if (control.Kind == ControlKind.Value)
            {
                BeginEdit(control);
            }
            else if (control.Kind is ControlKind.Choice or ControlKind.Number)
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
        ResetEdit();
        _categoryIndex = Math.Clamp(next, 0, Categories.Length - 1);
        _controlIndex = ControlsByCategory[_categoryIndex].Length > 0 ? 0 : -1;
        _scrollOffset = 0;
    }

    private static Row[] BuildRows(Category category)
    {
        var rows = new List<Row>();
        bool grouped = category.Groups.Length > 1;
        int controlIndex = 0;
        for (int g = 0; g < category.Groups.Length; g++)
        {
            if (g > 0)
            {
                rows.Add(new Row(RowKind.Spacer, -1, string.Empty));
            }

            if (grouped)
            {
                rows.Add(new Row(RowKind.Header, -1, category.Groups[g].Title));
            }

            foreach (Control _ in category.Groups[g].Controls)
            {
                rows.Add(new Row(RowKind.Control, controlIndex++, string.Empty));
            }
        }

        return [.. rows];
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
            BeginEdit(control);
            return true;
        }

        return Cycle(control, 1);
    }

    private bool Cycle(Control control, int delta)
    {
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
            int currentWidth = _controller.Current.SidebarWidth;
            int nextWidth = Math.Clamp(currentWidth + (delta * SideBarLayout.ResizeStep), SideBarLayout.MinWidth, SideBarLayout.MaxWidth);
            return nextWidth != currentWidth && SetValue(control, nextWidth.ToString(System.Globalization.CultureInfo.InvariantCulture));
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

        string current = ValueOf(_controller.Current, control.Id, _context);
        int index2 = FindOptionIndex(options, control.Id, current);
        int next2 = index2 < 0 ? 0 : ((index2 + delta) % options.Count + options.Count) % options.Count;
        return SetValue(control, options[next2]);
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
        "model" => _context.ModelChoices,
        "provider" => _context.ProviderChoices,
        "agent" => _context.AgentChoices,
        _ => Array.Empty<string>(),
    };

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
        _suggestions = FilterSuggestions(control, keepAll: true);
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
        if (_editingControl is null)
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

    private Result<SettingsContext> ApplyLocalValue(Control control, string trimmed)
    {
        if (string.Equals(control.Id, "provider", StringComparison.Ordinal))
        {
            Result<ProviderId> provider = ProviderId.TryCreate(trimmed);
            if (provider.IsFailure)
            {
                return provider.ConvertFailure<SettingsContext>();
            }

            return Result.Success(_context with { Provider = provider.Value.Value });
        }

        if (string.Equals(control.Id, "agent", StringComparison.Ordinal))
        {
            Result<AgentName> agent = AgentName.TryCreate(trimmed);
            if (agent.IsFailure)
            {
                return agent.ConvertFailure<SettingsContext>();
            }

            return Result.Success(_context with { Agent = agent.Value.Value });
        }

        if (string.Equals(control.Id, "model", StringComparison.Ordinal))
        {
            Result<ModelRef> model = ResolveModelRef(trimmed);
            if (model.IsFailure)
            {
                return model.ConvertFailure<SettingsContext>();
            }

            ModelRef reference = model.Value;
            return Result.Success(_context with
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
        UiSettings next = control.Id switch
        {
            "theme" => current with { Theme = value },
            "tokenDetail" => current with { TokenMode = UiSettings.ParseTokenMode(value) },
            "sidebar" => current with { Sidebar = UiSettings.ParseSidebar(value) },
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
            "sidebarSide" => current with { SidebarSide = UiSettings.ParseSidebarSide(value) },
            "welcomeTransition" => current with { WelcomeTransition = UiSettings.ParseWelcomeTransition(value) },
            "sidebarWidth" => current with
            {
                SidebarWidth = int.TryParse(value, System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture, out int parsed)
                    ? Math.Clamp(parsed, SideBarLayout.MinWidth, SideBarLayout.MaxWidth)
                    : current.SidebarWidth,
            },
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

    private static string ValueOf(UiSettings settings, string id, SettingsContext context) => id switch
    {
        "model" => string.IsNullOrEmpty(context.Model) ? "(not set)" : context.Model,
        "provider" => string.IsNullOrEmpty(context.Provider) ? "(not set)" : context.Provider,
        "agent" => string.IsNullOrEmpty(context.Agent) ? "(not set)" : context.Agent,
        "theme" => settings.Theme,
        "tokenDetail" => UiSettings.ToWire(settings.TokenMode),
        "sidebar" => UiSettings.ToWire(settings.Sidebar),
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
        "sidebarSide" => UiSettings.ToWire(settings.SidebarSide),
        "sidebarWidth" => settings.SidebarWidth.ToString(System.Globalization.CultureInfo.InvariantCulture),
        "welcomeTransition" => UiSettings.ToWire(settings.WelcomeTransition),
        "vim" => settings.VimEnabled ? "1" : "0",
        "autoReloadPlugins" => settings.AutoReloadPlugins ? "1" : "0",
        "pluginsEnabled" => settings.PluginsEnabled ? "1" : "0",
        "skillFreshness" => settings.SkillFreshnessPill ? "1" : "0",
        "showDiagnostics" => settings.ShowDiagnostics ? "1" : "0",
        "showTrace" => settings.ShowTrace ? "1" : "0",
        _ => string.Empty,
    };

    /// <summary>Centered box for <paramref name="viewport"/>; default when too small.</summary>
    public Rect ComputeBox(Rect viewport)
    {
        if (viewport.Width < MinWidth || viewport.Height < MinHeight)
        {
            return default;
        }

        int rows = Math.Max(RowsByCategory[_categoryIndex].Length + 1, Categories.Length) + 5;
        int width = Math.Min(MaxWidth, Math.Max(MinWidth, viewport.Width - 4));
        int height = Math.Min(MaxHeight, Math.Max(MinHeight, Math.Min(viewport.Height - 2, rows)));
        if (((viewport.Height - height) & 1) != 0 && height > MinHeight)
        {
            height--;
        }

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
        for (int y = contentY; y <= contentBottom; y++)
        {
            buffer.SetRune(separatorX, y, new Rune('│'), in vertical);
        }

        buffer.SetText(contentX, contentY, PanelChrome.FitOverlayText("SETTINGS", innerW), PanelChrome.TitleStyle);
        for (int i = 0; i < Categories.Length && contentY + 1 + i <= contentBottom; i++)
        {
            bool active = i == _categoryIndex;
            bool focused = active && !_focusControls;
            string text = (active ? "› " : "  ") + Categories[i];
            CellStyle style = focused
                ? PanelChrome.FocusRingStyle
                : active ? new CellStyle(ChatPalette.Text, attrs: StyleAttr.Bold) : ChatPalette.Dim;
            buffer.SetText(contentX, contentY + 1 + i, PanelChrome.FitOverlayText(text, LeftWidth - 1), style);
            _categoryHits[i] = new Rect(contentX, contentY + 1 + i, LeftWidth - 1, 1);
        }

        int rightX = separatorX + 2;
        int rightW = Math.Max(0, box.Right - Padding - 1 - rightX);
        if (rightW <= 0)
        {
            return;
        }

        if (_editingControl is not null)
        {
            PaintEditor(buffer, box, contentY, contentBottom, rightX, rightW);
            PaintFooter(buffer, contentX, contentBottom, innerW, CurrentError, EditHints);
            return;
        }

        buffer.SetText(rightX, contentY, PanelChrome.FitOverlayText(Categories[_categoryIndex], rightW),
            PanelChrome.TitleStyle);

        Control[] controls = ControlsByCategory[_categoryIndex];
        Row[] rows = RowsByCategory[_categoryIndex];
        UiSettings settings = _controller.Current;
        int listTop = contentY + 2;
        int listRows = Math.Max(0, contentBottom - listTop);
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
            Control control = controls[controlIndex];
            bool selected = _focusControls && controlIndex == _controlIndex;
            string marker = selected ? "› " : "  ";
            string label = FormatControl(control, settings);
            string text = PanelChrome.FitOverlayText(marker + label, rightW);
            CellStyle style = selected ? PanelChrome.FocusRingStyle : ChatPalette.ToolArgs;
            buffer.SetText(rightX, y, text, style);
            _controlHits[controlIndex] = new Rect(rightX, y, rightW, 1);
        }

        if (listRows > 0)
        {
            _ = Scrollbar.TryPaint(buffer, new Rect(box.Right - 1, listTop, 1, listRows), rows.Length, _scrollOffset, listRows);
        }

        PaintFooter(buffer, contentX, contentBottom, innerW, CurrentError, NormalHints);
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

    private string FormatControl(Control control, UiSettings settings)
    {
        string value = ValueOf(settings, control.Id, _context);
        return control.Kind switch
        {
            ControlKind.Toggle => (value == "1" ? "[x] " : "[ ] ") + control.Label,
            ControlKind.Choice or ControlKind.Number or ControlKind.Value => control.Label + ": < " + value + " >",
            _ => control.Label + ": " + value,
        };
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
