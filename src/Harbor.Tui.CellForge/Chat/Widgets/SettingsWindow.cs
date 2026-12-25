using System.Text;
using Harbor.Tui.CellForge.Mascot;

namespace Harbor.Tui.CellForge.Widgets;

/// <summary>
/// Two-column Settings window: categories on the left, real controls on the
/// right. Every edit goes through <see cref="SettingsController"/> and is
/// persisted immediately through the host's <see cref="ISettingsStore"/>.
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

    /// <summary>Updates the discovered mascot packs and locales after a catalog reload.</summary>
    public void UpdateContext(SettingsContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
    }

    /// <summary>Opens the window.</summary>
    public void Open()
    {
        Visible = true;
        _focusControls = false;
        _controlIndex = 0;
        _scrollOffset = 0;
    }

    /// <summary>Closes the window.</summary>
    public void Close() => Visible = false;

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

            case KeyCode.Backspace when _focusControls:
                _focusControls = false;
                return true;

            default:
                return false;
        }
    }

    /// <summary>
    /// Left-click at screen cell (<paramref name="column" />, <paramref name="row" />):
    /// selects a category, selects a right-column control and flips a toggle
    /// or cycles a choice (left half backward, right half forward).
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
                _categoryIndex = i;
                _controlIndex = 0;
                _focusControls = false;
                return true;
            }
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
        if (control.Kind == ControlKind.Value)
        {
            return false;
        }

        if (control.Kind == ControlKind.Toggle)
        {
            return SetValue(control, ValueOf(current, control.Id, _context) == "1" ? "0" : "1");
        }

        return Cycle(control, 1);
    }

    private bool Cycle(Control control, int delta)
    {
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
        int index = -1;
        for (int i = 0; i < options.Count; i++)
        {
            if (string.Equals(options[i], current, StringComparison.OrdinalIgnoreCase))
            {
                index = i;
                break;
            }
        }

        int next = index < 0 ? 0 : ((index + delta) % options.Count + options.Count) % options.Count;
        return SetValue(control, options[next]);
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

        buffer.SetText(rightX, contentY, PanelChrome.FitOverlayText(Categories[_categoryIndex], rightW),
            new CellStyle(ChatPalette.Accent, attrs: StyleAttr.Bold));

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
                PanelChrome.PaintTitleRow(buffer, rightX, y, rightW, row.Title);
                continue;
            }

            int controlIndex = row.ControlIndex;
            Control control = controls[controlIndex];
            bool selected = _focusControls && controlIndex == _controlIndex;
            string marker = selected ? "› " : "  ";
            string label = FormatControl(control, settings);
            string text = PanelChrome.FitOverlayText(marker + label, rightW);
            CellStyle style = selected
                ? PanelChrome.FocusRingStyle
                : control.Kind == ControlKind.Value ? ChatPalette.Dim : ChatPalette.ToolArgs;
            buffer.SetText(rightX, y, text, style);
            _controlHits[controlIndex] = new Rect(rightX, y, rightW, 1);
        }

        string hints = "Tab column · ↑↓ move · ←→ change · Esc close";
        string footer = string.IsNullOrEmpty(_controller.LastError)
            ? hints
            : _controller.LastError + " · " + hints;
        buffer.SetText(contentX, box.Bottom - 2, PanelChrome.FitOverlayText(footer, innerW),
            string.IsNullOrEmpty(_controller.LastError) ? ChatPalette.Dim : new CellStyle(ChatPalette.Error));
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
            ControlKind.Choice => control.Label + ": < " + value + " >",
            ControlKind.Number => control.Label + ": < " + value + " >",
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
