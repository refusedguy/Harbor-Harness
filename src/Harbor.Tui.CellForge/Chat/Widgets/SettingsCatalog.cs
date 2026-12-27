using System.Globalization;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Tui.CellForge.Mascot;
using Harbor.Tui.CellForge.Panels;

namespace Harbor.Tui.CellForge.Widgets;

internal enum SettingsControlKind : byte
{
    Value,
    Toggle,
    Choice,
    Number,
    Action,
    Shortcut,
}

internal enum SettingsRowKind : byte
{
    Header,
    Spacer,
    Control,
}

internal sealed record SettingsControl(
    string Id,
    string Label,
    SettingsControlKind Kind,
    string Description,
    IReadOnlyList<string>? Options = null);

internal sealed record SettingsControlGroup(string Title, SettingsControl[] Controls);

internal sealed record SettingsCategory(string Title, SettingsControlGroup[] Groups);

internal readonly record struct SettingsRow(SettingsRowKind Kind, int ControlIndex, string Title);

/// <summary>
///     Owns the settings window's category, control and row definitions, choice
///     lists, labels, footer hints and default wire values. The Panels category
///     rebuilds its dynamic controls from the host's registered panel list.
/// </summary>
internal sealed class SettingsCatalog
{
    internal const string NormalHints = "↑↓ category · →/Enter controls · / search · Esc close";
    internal const string ControlHints = "↑↓ move · ←→ change · Enter open · / search · r reset · Tab/Esc back";
    internal const string SearchHints = "type to search · ↑↓ move · Enter open · Esc clear";
    internal const string EditHints = "type · ↑↓ select · Enter save · Esc cancel";
    internal const string CaptureHints = "press Ctrl/Alt chord · Esc cancel";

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

    private static readonly SettingsControl PanelsPlacementControl = new(
        "panelsPlacement",
        "Placement",
        SettingsControlKind.Choice,
        "Where the single active panel opens: side dock or Full page · stable across resizes",
        PanelsPlacementChoices);

    private static readonly SettingsControl PanelSideControl = new(
        "panelSide",
        "Panel side",
        SettingsControlKind.Choice,
        "Dock the active panel on the left or right edge of the workspace · applies live",
        PanelSideChoices);

    private static readonly SettingsControl PanelDockWidthControl = new(
        "panelDockWidth",
        "Panel width",
        SettingsControlKind.Number,
        "Panel dock width in columns (22..80, 0 = auto) · Enter edits inline; drag the dock border");

    internal static readonly SettingsControl[] PanelLayoutControls =
    [
        PanelsPlacementControl,
        PanelSideControl,
        PanelDockWidthControl,
    ];

    private static readonly SettingsCategory[] CategoryDefinitions =
    [
        new("General", [
            new SettingsControlGroup("Session", [
                new("model", "Model", SettingsControlKind.Value, "Current model · Enter opens the model flow and keeps this row"),
                new("provider", "Provider", SettingsControlKind.Value, "Provider for the session · changing it filters compatible models"),
                new("agent", "Agent", SettingsControlKind.Value, "Active agent · change the profile without restarting"),
            ]),
            new SettingsControlGroup("Behavior", [
                new("resumeCwd", "Resume CWD", SettingsControlKind.Toggle, "Reopen the latest session for this working directory"),
            ]),
        ]),
        new("Appearance", [
            new SettingsControlGroup("Theme", [
                new("theme", "Theme", SettingsControlKind.Choice, "Color palette · arrows preview, Enter applies to config", ThemeChoices),
                new("tokenDetail", "Tokens", SettingsControlKind.Choice, "Token usage detail in the status footer", TokenChoices),
            ]),
            new SettingsControlGroup("Sidebar", [
                new("sidebarPreset", "Sidebar position", SettingsControlKind.Choice, "Where sessions live: Left or Right sidebar, Top strip, icon Rail, or Off (sessions picker only) · applies live", ShellPresetChoices),
                new("sidebarSide", "Sidebar side", SettingsControlKind.Choice, "Dock the expanded sidebar on the left or right edge · applies live", SidebarSideChoices),
                new("sidebarWidth", "Sidebar width", SettingsControlKind.Number, "Expanded sidebar width in columns (22..40) · Enter edits inline"),
                new("contextSidebarWidth", "Context width", SettingsControlKind.Number, "Right context sidebar width in columns (22..40) · Enter edits inline"),
                new("contextSidebarCollapsed", "Context collapsed", SettingsControlKind.Toggle, "Fold the right context sidebar into its compact rail"),
            ]),
            new SettingsControlGroup("Mascot", [
                new("mascot", "Mascot", SettingsControlKind.Choice, "Mascot rendering mode · Auto picks Kitty where supported, otherwise 3D", MascotChoices),
                new("mascotCandidate", "Mascot character", SettingsControlKind.Choice, "Rendered mascot character · applies live; Welcome scene auto follows it", MascotCandidateChoices),
                new("mascotPack", "Mascot pack", SettingsControlKind.Choice, "Built-in or discovered mascot pack", PackChoices),
                new("mascotStyle", "Mascot style", SettingsControlKind.Choice, "Mascot art direction", MascotStyleChoices),
                new("quips", "Quips", SettingsControlKind.Choice, "Local mascot quips", QuipChoices),
                new("quipLocale", "Quip language", SettingsControlKind.Choice, "Language for mascot quips", QuipLocaleChoices),
            ]),
            new SettingsControlGroup("Welcome", [
                new("welcomeScene", "Welcome scene", SettingsControlKind.Choice, "Welcome splash scene · auto follows the selected mascot; a pinned scene wins for the splash", WelcomeSceneChoices),
                new("welcomeBackdrop", "Welcome backdrop", SettingsControlKind.Choice, "Welcome stage backdrop", WelcomeBackdropChoices),
                new("welcomeEffects", "Welcome effects", SettingsControlKind.Choice, "Welcome stage effect intensity", WelcomeEffectsChoices),
                new("welcomeTransition", "Welcome transition", SettingsControlKind.Choice, "Welcome-to-workspace reveal", WelcomeTransitionChoices),
            ]),
            new SettingsControlGroup("Accessibility", [
                new("hints", "Hints", SettingsControlKind.Toggle, "Show keyboard hints at the bottom of overlays and the shell"),
            ]),
        ]),
        new("Panels", []),
        new("Models", [
            new SettingsControlGroup("Model", [
                new("model", "Model", SettingsControlKind.Value, "Current model · Enter opens the model flow and keeps this row"),
                new("provider", "Provider", SettingsControlKind.Value, "Provider · changing it filters compatible models"),
            ]),
        ]),
        new("Providers", [
            new SettingsControlGroup("Provider", [
                new("provider", "Provider", SettingsControlKind.Value, "Current provider · Enter opens the provider flow or selector"),
            ]),
        ]),
        new("Keys", [
            new SettingsControlGroup("API keys", [
                new("providerAuth", "Provider keys", SettingsControlKind.Action, "Open provider auth to add, replace or remove API keys (User scope)"),
            ]),
        ]),
        new("Advanced", [
            new SettingsControlGroup("Input", [
                new("vim", "Vim mode", SettingsControlKind.Toggle, "Start the composer in vim mode"),
            ]),
            new SettingsControlGroup("Plugins", [
                new("autoReloadPlugins", "Auto-reload plugins", SettingsControlKind.Toggle, "Reload changed plugins in the REPL"),
                new("pluginsEnabled", "Plugins enabled", SettingsControlKind.Toggle, "Enable plugin loading for new sessions"),
                new("skillFreshness", "Skill freshness pill", SettingsControlKind.Toggle, "Show the skill freshness pill"),
            ]),
            new SettingsControlGroup("Diagnostics", [
                new("showDiagnostics", "Show diagnostics", SettingsControlKind.Toggle, "Show diagnostics panel entries"),
                new("showTrace", "Show trace section", SettingsControlKind.Toggle, "Show the trace section"),
            ]),
        ]),
    ];

    private static readonly string[] CategoryNames = [.. CategoryDefinitions.Select(category => category.Title)];

    internal static IReadOnlyList<string> CategoryTitles => CategoryNames;

    internal static IReadOnlyList<SettingsCategory> Categories => CategoryDefinitions;

    internal static readonly int PanelsCategoryIndex = Array.IndexOf(CategoryNames, "Panels");

    private static readonly SettingsControl[][] ControlsByCategory =
        [.. CategoryDefinitions.Select(category => category.Groups.SelectMany(group => group.Controls).ToArray())];

    private static readonly SettingsRow[][] RowsByCategory = [.. CategoryDefinitions.Select(BuildRows)];

    private SettingsControl[] _panelControls;
    private IReadOnlyList<SettingsPanelOption> _panels = Array.Empty<SettingsPanelOption>();

    internal SettingsCatalog()
    {
        _panelControls = BuildPanelControls(_panels);
    }

    internal SettingsCatalog(IReadOnlyList<SettingsPanelOption> panels)
    {
        ArgumentNullException.ThrowIfNull(panels);
        _panels = panels;
        _panelControls = BuildPanelControls(panels);
    }

    internal bool PanelsMatch(IReadOnlyList<SettingsPanelOption> panels) => ReferenceEquals(_panels, panels);

    internal void RefreshPanels(IReadOnlyList<SettingsPanelOption> panels)
    {
        ArgumentNullException.ThrowIfNull(panels);
        _panels = panels;
        _panelControls = BuildPanelControls(panels);
    }

    internal SettingsControl[] ControlsForCategory(int index) =>
        index == PanelsCategoryIndex ? _panelControls : ControlsByCategory[index];

    internal SettingsRow[] RowsForCategory(int index) =>
        index == PanelsCategoryIndex ? BuildRows(PanelGroups()) : RowsByCategory[index];

    internal static IReadOnlyList<string> OptionsOf(SettingsControl control, UiSettings current, SettingsContext context)
    {
        if (control.Id == "mascotPack")
        {
            var packs = new List<string>(1 + context.MascotPacks.Count) { MascotPack.BuiltInId };
            foreach (string pack in context.MascotPacks)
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
            var candidates = new List<string>(MascotCandidateChoices.Length + context.MascotPacks.Count);
            candidates.AddRange(MascotCandidateChoices);
            foreach (string pack in context.MascotPacks)
            {
                if (string.IsNullOrWhiteSpace(pack))
                    continue;
                string custom = "custom:" + pack;
                if (!candidates.Contains(custom, StringComparer.OrdinalIgnoreCase))
                {
                    candidates.Add(custom);
                }
            }

            string currentCandidate = UiSettings.NormalizeMascotCandidate(current.MascotCandidate);
            if (currentCandidate.Length > 0 && !candidates.Contains(currentCandidate, StringComparer.OrdinalIgnoreCase))
            {
                candidates.Add(currentCandidate);
            }

            return candidates;
        }

        if (control.Id == "quipLocale" && context.QuipLocales.Count > 0)
        {
            var locales = new List<string>(QuipLocaleChoices);
            foreach (string locale in context.QuipLocales)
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

    internal static IReadOnlyList<string> OptionsForValue(SettingsControl control, SettingsContext context) => control.Id switch
    {
        "model" => ModelOptions(context),
        "provider" => context.ProviderChoices,
        "agent" => context.AgentChoices,
        _ => Array.Empty<string>(),
    };

    private static IReadOnlyList<string> ModelOptions(SettingsContext context)
    {
        IReadOnlyList<string> all = context.ModelChoices;
        if (all.Count == 0 || string.IsNullOrWhiteSpace(context.Provider))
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

            if (string.Equals(reference.ProviderId.Value, context.Provider, StringComparison.OrdinalIgnoreCase))
            {
                compatible.Add(choice);
            }
        }

        return compatible.Count > 0 ? compatible : all;
    }

    internal static string FooterHints(bool searchActive, bool capturing, bool editing, bool focusControls = false) =>
        searchActive
            ? SearchHints
            : capturing
                ? CaptureHints
                : editing
                    ? EditHints
                    : focusControls ? ControlHints : NormalHints;

    internal static string DefaultWireValue(string id)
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
            "mascotCandidate" => UiSettings.NormalizeMascotCandidate(UiSettings.Default.MascotCandidate),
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

    private static SettingsRow[] BuildRows(SettingsCategory category) => BuildRows(category.Groups);

    private static SettingsRow[] BuildRows(SettingsControlGroup[] groups)
    {
        var rows = new List<SettingsRow>();
        bool grouped = groups.Length > 1;
        int controlIndex = 0;
        for (int g = 0; g < groups.Length; g++)
        {
            if (g > 0)
            {
                rows.Add(new SettingsRow(SettingsRowKind.Spacer, -1, string.Empty));
            }

            if (grouped)
            {
                rows.Add(new SettingsRow(SettingsRowKind.Header, -1, groups[g].Title));
            }

            foreach (SettingsControl _ in groups[g].Controls)
            {
                rows.Add(new SettingsRow(SettingsRowKind.Control, controlIndex++, string.Empty));
            }
        }

        return [.. rows];
    }

    private static SettingsControl[] BuildPanelControls(IReadOnlyList<SettingsPanelOption> panels)
    {
        var controls = new List<SettingsControl>(PanelLayoutControls.Length + (panels.Count * 2));
        controls.AddRange(PanelLayoutControls);
        foreach (SettingsPanelOption panel in panels)
        {
            controls.Add(new SettingsControl(
                "panelEnabled:" + panel.Id,
                "Enable " + panel.Title,
                SettingsControlKind.Toggle,
                "Show " + panel.Title + " in Ctrl+P, the Panels picker and its shortcut"));
        }

        foreach (SettingsPanelOption panel in panels)
        {
            controls.Add(new SettingsControl(
                "panelShortcut:" + panel.Id,
                panel.Title,
                SettingsControlKind.Shortcut,
                "Shortcut for " + panel.Title + " · Enter captures a new chord · r resets the default"));
        }

        return [.. controls];
    }

    private SettingsControlGroup[] PanelGroups()
    {
        if (_panels.Count == 0)
        {
            return [new SettingsControlGroup("Layout", PanelLayoutControls)];
        }

        int count = _panels.Count;
        int layoutCount = PanelLayoutControls.Length;
        return
        [
            new SettingsControlGroup("Layout", PanelLayoutControls),
            new SettingsControlGroup("Panels", _panelControls[layoutCount..(layoutCount + count)]),
            new SettingsControlGroup("Shortcuts", _panelControls[(layoutCount + count)..]),
        ];
    }
}
