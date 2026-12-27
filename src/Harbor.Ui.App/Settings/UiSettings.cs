using CSharpFunctionalExtensions;

namespace Harbor.Ui.App.Settings;

/// <summary>How the sidebar presents token usage.</summary>
public enum TokenDetailMode : byte
{
    Compact = 0,
    Detailed = 1,
}

/// <summary>Sidebar visibility / shell preset preference.</summary>
public enum SidebarMode : byte
{
    Auto = 0,
    Always = 1,
    Hidden = 2,
    Rail = 3,
    Top = 4,
}

/// <summary>Which edge of the workspace docks the sidebar.</summary>
public enum SidebarSide : byte
{
    Left = 0,
    Right = 1,
}

/// <summary>Welcome stage backdrop mode.</summary>
public enum WelcomeBackdropMode : byte
{
    /// <summary>Subtle sea-current plasma plus the animated water horizon.</summary>
    Swirl = 0,

    /// <summary>Water horizon only.</summary>
    Waves = 1,

    /// <summary>No animated welcome backdrop.</summary>
    Off = 2,

    /// <summary>Cozy warm hearth glow and rising embers.</summary>
    Fireplace = 3,

    /// <summary>Doom-style pixel fire rising from the bottom edge.</summary>
    DoomFire = 4,

    /// <summary>Falling green code rain columns.</summary>
    Matrix = 5,

    /// <summary>Falling multicolour confetti flakes.</summary>
    Confetti = 6,
}

/// <summary>Welcome stage effect intensity preset.</summary>
public enum WelcomeEffectsMode : byte
{
    /// <summary>Clean scene root only; no animated effect layers.</summary>
    Off = 0,

    /// <summary>Animated layers on, optional post-effect low.</summary>
    Light = 1,

    /// <summary>Animated layers on, optional post-effect at default strength.</summary>
    Full = 2,
}

/// <summary>Welcome-to-workspace reveal choreography.</summary>
public enum WelcomeTransitionStyle : byte
{
    /// <summary>Soft defocused backdrop dissolving into the workspace.</summary>
    Defocus = 0,

    /// <summary>Ordered Bayer cell dissolve between welcome and workspace.</summary>
    Dissolve = 1,

    /// <summary>Left-to-right soft wipe revealing the workspace.</summary>
    Wipe = 2,

    /// <summary>Center-out radial iris reveal.</summary>
    Iris = 3,

    /// <summary>Bottom-to-top soft slide reveal.</summary>
    Slide = 4,
}

/// <summary>
/// Persisted terminal UI preferences edited by the settings window.
/// The app layer owns the model; the host owns the bytes through
/// <see cref="IClientPreferencesStore"/>.
/// </summary>
public sealed record UiSettings(
    string Theme = "system",
    TokenDetailMode TokenMode = TokenDetailMode.Compact,
    SidebarMode Sidebar = SidebarMode.Always,
    MascotMode Mascot = MascotMode.Auto,
    bool ResumeCwd = false,
    bool VimEnabled = false,
    bool AutoReloadPlugins = true,
    bool PluginsEnabled = true,
    bool SkillFreshnessPill = true,
    bool ShowDiagnostics = true,
    bool ShowTrace = true,
    MascotQuipMode Quips = MascotQuipMode.Off,
    string QuipLocale = "auto",
    string MascotPack = "builtin",
    string MascotCandidate = "portopus",
    string MascotStyle = "mix",
    WelcomeBackdropMode WelcomeBackdrop = WelcomeBackdropMode.Swirl,
    string WelcomeScene = "auto",
    string LastWelcomeScene = "",
    WelcomeEffectsMode WelcomeEffects = WelcomeEffectsMode.Full,
    SidebarSide SidebarSide = global::Harbor.Ui.App.Settings.SidebarSide.Left,
    int SidebarWidth = ShellChromeConfig.DefaultWidth,
    WelcomeTransitionStyle WelcomeTransition = WelcomeTransitionStyle.Defocus,
    ShellSessionsStyle Sessions = ShellSessionsStyle.List,
    ShellPanelsPlacement Panels = ShellPanelsPlacement.Dock,
    SidebarSide PanelSide = SidebarSide.Right,
    int PanelWidth = 0,
    bool Hints = true,
    int ContextSidebarWidth = ShellChromeConfig.ContextSidebarWidth,
    bool ContextSidebarCollapsed = false,
    IReadOnlyList<string>? DisabledPanels = null,
    IReadOnlyDictionary<string, string>? PanelShortcuts = null)
{
    /// <summary>Selection id for the built-in mascot.</summary>
    public const string BuiltInMascotPackId = "builtin";

    /// <summary>Default preferences.</summary>
    public static UiSettings Default => new();

    /// <summary>Disabled panel ids (empty when every panel is enabled).</summary>
    public IReadOnlyList<string> EffectiveDisabledPanels => DisabledPanels ?? Array.Empty<string>();

    /// <summary>Persisted shortcut overrides keyed by panel id.</summary>
    public IReadOnlyDictionary<string, string> EffectivePanelShortcuts =>
        PanelShortcuts ?? EmptyPanelShortcuts;

    private static readonly IReadOnlyDictionary<string, string> EmptyPanelShortcuts =
        new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>True when the panel id is enabled (unknown ids stay enabled).</summary>
    public bool IsPanelEnabled(string id) =>
        !EffectiveDisabledPanels.Contains(id, StringComparer.Ordinal);

    /// <summary>Effective shortcut for a panel id: persisted override, else the stable default.</summary>
    public string ShortcutForPanel(string id) =>
        EffectivePanelShortcuts.TryGetValue(id, out string? chord) && chord.Length > 0
            ? chord
            : global::Harbor.Ui.App.Settings.PanelShortcuts.DefaultFor(id);

    /// <summary>Enables or disables a panel id; empty sets normalize back to the default null.</summary>
    public UiSettings WithPanelEnabled(string id, bool enabled)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return this;
        }

        var disabled = new SortedSet<string>(EffectiveDisabledPanels, StringComparer.Ordinal);
        if (enabled)
        {
            _ = disabled.Remove(id);
        }
        else
        {
            _ = disabled.Add(id);
        }

        return this with
        {
            DisabledPanels = disabled.Count == 0 ? null : [.. disabled],
        };
    }

    /// <summary>Sets a shortcut override; null/empty or the default chord clears the override.</summary>
    public UiSettings WithPanelShortcut(string panelId, string? chord)
    {
        if (string.IsNullOrWhiteSpace(panelId))
        {
            return this;
        }

        var shortcuts = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach ((string key, string value) in EffectivePanelShortcuts)
        {
            shortcuts[key] = value;
        }

        string trimmed = chord?.Trim() ?? string.Empty;
        if (trimmed.Length == 0
            || !global::Harbor.Ui.App.Settings.PanelShortcuts.TryNormalize(trimmed, out string normalized)
            || string.Equals(normalized, global::Harbor.Ui.App.Settings.PanelShortcuts.DefaultFor(panelId), StringComparison.Ordinal))
        {
            _ = shortcuts.Remove(panelId);
        }
        else
        {
            shortcuts[panelId] = normalized;
        }

        return this with
        {
            PanelShortcuts = shortcuts.Count == 0 ? null : shortcuts,
        };
    }

    /// <summary>Theme choices in cycle order.</summary>
    public static readonly IReadOnlyList<string> ThemeChoices =
        ["system", "harbor-dark", "harbor-light", "harbor-warm", "harbor-cool"];

    /// <summary>Token detail choices in cycle order.</summary>
    public static readonly IReadOnlyList<string> TokenModeChoices = ["compact", "detailed"];

    /// <summary>Sidebar choices in cycle order.</summary>
    public static readonly IReadOnlyList<string> SidebarChoices = ["auto", "always", "hidden", "rail", "top"];

    /// <summary>Sidebar dock side choices in cycle order (legacy side kept readable).</summary>
    public static readonly IReadOnlyList<string> SidebarSideChoices = ["left", "right"];

    /// <summary>W16 shell preset choices in cycle order.</summary>
    public static readonly IReadOnlyList<string> ShellPresetChoices = ["left", "right", "top", "rail", "off"];

    /// <summary>Session presentation choices in cycle order.</summary>
    public static readonly IReadOnlyList<string> SessionsStyleChoices = ["list", "strip", "overlay"];

    /// <summary>Panel placement choices in cycle order (explicit, never width-driven).</summary>
    public static readonly IReadOnlyList<string> PanelsPlacementChoices = ["dock", "page"];

    /// <summary>Human labels matching <see cref="PanelsPlacementChoices" />.</summary>
    public static readonly IReadOnlyList<string> PanelsPlacementLabels = ["Right dock", "Full page"];

    /// <summary>Panel dock side choices in cycle order.</summary>
    public static readonly IReadOnlyList<string> PanelSideChoices = ["left", "right"];

    /// <summary>Mascot choices in cycle order.</summary>
    public static readonly IReadOnlyList<string> MascotChoices = ["auto", "3d", "footer", "compact", "kitty", "off"];

    /// <summary>Built-in mascot candidate names in cycle order.</summary>
    public static readonly IReadOnlyList<string> MascotCandidateChoices =
        ["portopus", "beacon", "bosun-cat", "hermit-shell", "seal"];

    /// <summary>Quip choices in cycle order.</summary>
    public static readonly IReadOnlyList<string> QuipChoices = ["ru-memes", "en", "off"];

    /// <summary>Built-in quip locales offered before any custom pack locales.</summary>
    public static readonly IReadOnlyList<string> QuipLocaleChoices = ["auto", "en", "ru", "de", "es", "fr", "ja", "zh"];

    /// <summary>Mascot art-direction choices in cycle order.</summary>
    public static readonly IReadOnlyList<string> MascotStyleChoices = ["cel", "balatro", "mix"];

    /// <summary>Welcome backdrop choices in cycle order.</summary>
    public static readonly IReadOnlyList<string> WelcomeBackdropChoices =
        ["swirl", "waves", "fireplace", "doom-fire", "matrix", "confetti", "off"];

    /// <summary>Welcome scene choices in cycle order.</summary>
    public static readonly IReadOnlyList<string> WelcomeSceneChoices =
        ["auto", "beacon-heart", "seal-night-tide", "transmission-01", "drowned-keeper", "bosun-night-watch", "hermit-signal"];

    /// <summary>Welcome effects choices in cycle order.</summary>
    public static readonly IReadOnlyList<string> WelcomeEffectsChoices = ["off", "light", "full"];

    /// <summary>Welcome transition choices in cycle order.</summary>
    public static readonly IReadOnlyList<string> WelcomeTransitionChoices = ["defocus", "dissolve", "wipe", "iris", "slide"];

    /// <summary>Wire spelling of <see cref="Mascot"/>.</summary>
    public static string ToWire(MascotMode mode) => mode switch
    {
        MascotMode.Panel => "3d",
        MascotMode.Kitty => "kitty",
        MascotMode.Off => "off",
        MascotMode.Auto => "auto",
        MascotMode.Compact => "compact",
        _ => "footer",
    };

    /// <summary>Wire spelling of <see cref="Quips"/>.</summary>
    public static string ToWire(MascotQuipMode mode) => mode switch
    {
        MascotQuipMode.RuMemes => "ru-memes",
        MascotQuipMode.En => "en",
        _ => "off",
    };

    /// <summary>Wire spelling of <see cref="MascotStyle"/>.</summary>
    public static string ToWire(string? style) => style?.Trim().ToLowerInvariant() switch
    {
        "cel" => "cel",
        "balatro" => "balatro",
        _ => "mix",
    };

    /// <summary>Parses a persisted art-style value; unknown values fall back to mix.</summary>
    public static string ParseMascotStyle(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "cel" => "cel",
        "balatro" => "balatro",
        _ => "mix",
    };

    /// <summary>Wire spelling of <see cref="WelcomeBackdrop"/>.</summary>
    public static string ToWire(WelcomeBackdropMode mode) => mode switch
    {
        WelcomeBackdropMode.Waves => "waves",
        WelcomeBackdropMode.Off => "off",
        WelcomeBackdropMode.Fireplace => "fireplace",
        WelcomeBackdropMode.DoomFire => "doom-fire",
        WelcomeBackdropMode.Matrix => "matrix",
        WelcomeBackdropMode.Confetti => "confetti",
        _ => "swirl",
    };

    /// <summary>Parses a persisted welcome-backdrop value; unknown values fall back to swirl.</summary>
    public static WelcomeBackdropMode ParseWelcomeBackdrop(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "waves" => WelcomeBackdropMode.Waves,
        "off" => WelcomeBackdropMode.Off,
        "fireplace" or "fire" => WelcomeBackdropMode.Fireplace,
        "doom-fire" or "doomfire" or "doom" => WelcomeBackdropMode.DoomFire,
        "matrix" or "matrix-rain" => WelcomeBackdropMode.Matrix,
        "confetti" => WelcomeBackdropMode.Confetti,
        _ => WelcomeBackdropMode.Swirl,
    };

    /// <summary>Parses a persisted welcome-scene value; unknown values fall back to auto.</summary>
    public static string ParseWelcomeScene(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "beacon-heart" or "beaconheart" => "beacon-heart",
        "seal-night-tide" or "sealnighttide" => "seal-night-tide",
        "transmission-01" or "transmission01" => "transmission-01",
        "drowned-keeper" or "drownedkeeper" => "drowned-keeper",
        "bosun-night-watch" or "bosunnightwatch" => "bosun-night-watch",
        "hermit-signal" or "hermitsignal" => "hermit-signal",
        _ => "auto",
    };

    /// <summary>Canonical wire spelling of a welcome-scene setting or scene id.</summary>
    public static string ToWireWelcomeScene(string? value) => ParseWelcomeScene(value);

    /// <summary>Wire spelling of <see cref="WelcomeEffects"/>.</summary>
    public static string ToWire(WelcomeEffectsMode mode) => mode switch
    {
        WelcomeEffectsMode.Off => "off",
        WelcomeEffectsMode.Light => "light",
        _ => "full",
    };

    /// <summary>Parses a persisted welcome-effects value; unknown values fall back to full.</summary>
    public static WelcomeEffectsMode ParseWelcomeEffects(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "off" => WelcomeEffectsMode.Off,
        "light" => WelcomeEffectsMode.Light,
        _ => WelcomeEffectsMode.Full,
    };

    /// <summary>Wire spelling of <see cref="WelcomeTransition"/>.</summary>
    public static string ToWire(WelcomeTransitionStyle style) => style switch
    {
        WelcomeTransitionStyle.Dissolve => "dissolve",
        WelcomeTransitionStyle.Wipe => "wipe",
        WelcomeTransitionStyle.Iris => "iris",
        WelcomeTransitionStyle.Slide => "slide",
        _ => "defocus",
    };

    /// <summary>Parses a persisted welcome-transition value; unknown values keep defocus.</summary>
    public static WelcomeTransitionStyle ParseWelcomeTransition(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "dissolve" => WelcomeTransitionStyle.Dissolve,
        "wipe" => WelcomeTransitionStyle.Wipe,
        "iris" => WelcomeTransitionStyle.Iris,
        "slide" => WelcomeTransitionStyle.Slide,
        _ => WelcomeTransitionStyle.Defocus,
    };

    /// <summary>Canonical wire spelling of a persisted <c>lastWelcomeScene</c>; empty for unset or unknown values.</summary>
    public static string ParseLastWelcomeScene(string? value)
    {
        string parsed = ParseWelcomeScene(value);
        return parsed == "auto" ? string.Empty : parsed;
    }

    /// <summary>Parses a quip mode wire value.</summary>
    public static MascotQuipMode ParseQuips(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "ru-memes" or "rumemes" => MascotQuipMode.RuMemes,
        "en" => MascotQuipMode.En,
        _ => MascotQuipMode.Off,
    };

    /// <summary>Wire spelling of <see cref="TokenMode"/>.</summary>
    public static string ToWire(TokenDetailMode mode) =>
        mode == TokenDetailMode.Detailed ? "detailed" : "compact";

    /// <summary>Parses a persisted token-mode value; unknown values fall back to compact.</summary>
    public static TokenDetailMode ParseTokenMode(string? value) =>
        string.Equals(value, "detailed", StringComparison.OrdinalIgnoreCase)
            ? TokenDetailMode.Detailed
            : TokenDetailMode.Compact;

    /// <summary>Wire spelling of <see cref="Sidebar"/>.</summary>
    public static string ToWire(SidebarMode mode) => mode switch
    {
        SidebarMode.Always => "always",
        SidebarMode.Hidden => "hidden",
        SidebarMode.Rail => "rail",
        SidebarMode.Top => "top",
        _ => "auto",
    };

    /// <summary>Parses a persisted sidebar value; unknown values fall back to auto.</summary>
    public static SidebarMode ParseSidebar(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "always" => SidebarMode.Always,
        "hidden" or "off" => SidebarMode.Hidden,
        "rail" => SidebarMode.Rail,
        "top" => SidebarMode.Top,
        _ => SidebarMode.Auto,
    };

    /// <summary>Wire spelling of <see cref="SidebarSide"/>.</summary>
    public static string ToWire(SidebarSide side) => side == SidebarSide.Left ? "left" : "right";

    /// <summary>Parses a persisted sidebar side; unknown values keep the legacy right dock.</summary>
    public static SidebarSide ParseSidebarSide(string? value) =>
        value?.Trim().ToLowerInvariant() == "left" ? SidebarSide.Left : SidebarSide.Right;

    /// <summary>Wire spelling of <see cref="Sessions"/>.</summary>
    public static string ToWire(ShellSessionsStyle style) => style switch
    {
        ShellSessionsStyle.Strip => "strip",
        ShellSessionsStyle.Overlay => "overlay",
        _ => "list",
    };

    /// <summary>Parses a persisted sessions style; unknown values fall back to list.</summary>
    public static ShellSessionsStyle ParseSessionsStyle(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "strip" => ShellSessionsStyle.Strip,
        "overlay" => ShellSessionsStyle.Overlay,
        _ => ShellSessionsStyle.List,
    };

    /// <summary>Wire spelling of <see cref="Panels"/>.</summary>
    public static string ToWire(ShellPanelsPlacement placement) => placement switch
    {
        ShellPanelsPlacement.Page => "page",
        _ => "dock",
    };

    /// <summary>Parses a persisted panels placement; legacy <c>auto</c>/<c>sidebar</c> map to Dock.</summary>
    public static ShellPanelsPlacement ParsePanelsPlacement(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "page" => ShellPanelsPlacement.Page,
        _ => ShellPanelsPlacement.Dock,
    };

    /// <summary>Human label for a placement choice value (<c>dock</c>, <c>page</c>).</summary>
    public static string PanelsPlacementLabel(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "page" => "Full page",
        _ => "Right dock",
    };

    /// <summary>Placement label naming the configured panel dock side.</summary>
    public static string PanelsPlacementLabel(string? value, SidebarSide side) => value?.Trim().ToLowerInvariant() switch
    {
        "page" => "Full page",
        _ => side == SidebarSide.Left ? "Left dock" : "Right dock",
    };

    /// <summary>Parses a persisted panel dock side; unknown values keep the right dock.</summary>
    public static SidebarSide ParsePanelSide(string? value) =>
        value?.Trim().ToLowerInvariant() == "left" ? SidebarSide.Left : SidebarSide.Right;

    /// <summary>
    ///     Keeps session presentation in step with the sidebar mode: List for
    ///     an expanded/rail sidebar, Strip for Top, Overlay for Off. Auto keeps
    ///     the legacy value.
    /// </summary>
    public UiSettings NormalizeShell()
    {
        ShellSessionsStyle sessions = ShellSessionsStyleFor(Sidebar, Sessions);
        return sessions == Sessions ? this : this with { Sessions = sessions };
    }

    /// <summary>Sessions style paired with a sidebar mode; Auto keeps <paramref name="fallback" />.</summary>
    public static ShellSessionsStyle ShellSessionsStyleFor(SidebarMode mode, ShellSessionsStyle fallback) => mode switch
    {
        SidebarMode.Always or SidebarMode.Rail => ShellSessionsStyle.List,
        SidebarMode.Top => ShellSessionsStyle.Strip,
        SidebarMode.Hidden => ShellSessionsStyle.Overlay,
        _ => fallback,
    };

    /// <summary>Projects the persisted sidebar fields onto the shell chrome config.</summary>
    public ShellChromeConfig ToShellChrome()
    {
        UiSettings normalized = NormalizeShell();
        return new(
            normalized.Sidebar,
            normalized.SidebarSide,
            ShellChromeLayout.ClampWidth(normalized.SidebarWidth),
            normalized.Sessions,
            normalized.Panels)
        {
            ShowHints = normalized.Hints,
            ContextWidth = ShellChromeLayout.ClampWidth(normalized.ContextSidebarWidth),
            ContextCollapsed = normalized.ContextSidebarCollapsed,
            PanelsSide = normalized.PanelSide,
            PanelWidth = normalized.PanelWidth <= 0 ? 0 : ShellChromeLayout.ClampPanelWidth(normalized.PanelWidth),
        };
    }

    /// <summary>Applies one of the W16 presets (left/right/top/rail/off) to a settings snapshot.</summary>
    public UiSettings WithShellPreset(string? preset)
    {
        int width = ShellChromeLayout.ClampWidth(SidebarWidth);
        return preset?.Trim().ToLowerInvariant() switch
        {
            "left" => this with
            {
                Sidebar = SidebarMode.Always,
                SidebarSide = global::Harbor.Ui.App.Settings.SidebarSide.Left,
                SidebarWidth = width,
                Sessions = ShellSessionsStyle.List,
            },
            "right" => this with
            {
                Sidebar = SidebarMode.Always,
                SidebarSide = global::Harbor.Ui.App.Settings.SidebarSide.Right,
                SidebarWidth = width,
                Sessions = ShellSessionsStyle.List,
            },
            "top" => this with
            {
                Sidebar = SidebarMode.Top,
                SidebarSide = global::Harbor.Ui.App.Settings.SidebarSide.Left,
                SidebarWidth = width,
                Sessions = ShellSessionsStyle.Strip,
            },
            "rail" => this with
            {
                Sidebar = SidebarMode.Rail,
                SidebarSide = global::Harbor.Ui.App.Settings.SidebarSide.Left,
                SidebarWidth = width,
                Sessions = ShellSessionsStyle.List,
            },
            "off" => this with
            {
                Sidebar = SidebarMode.Hidden,
                SidebarSide = global::Harbor.Ui.App.Settings.SidebarSide.Left,
                SidebarWidth = width,
                Sessions = ShellSessionsStyle.Overlay,
            },
            _ => this,
        };
    }

    /// <summary>Canonical preset name derived from the persisted fields.</summary>
    public string ShellPreset => Sidebar switch
    {
        SidebarMode.Top => "top",
        SidebarMode.Rail => "rail",
        SidebarMode.Hidden => "off",
        SidebarMode.Always when SidebarSide == global::Harbor.Ui.App.Settings.SidebarSide.Right => "right",
        SidebarMode.Always => "left",
        _ => "legacy",
    };

    /// <summary>Parses a persisted mascot value; unknown values fall back to the footer default.</summary>
    public static MascotMode ParseMascot(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "auto" => MascotMode.Auto,
        "3d" or "panel" => MascotMode.Panel,
        "kitty" => MascotMode.Kitty,
        "off" => MascotMode.Off,
        "compact" => MascotMode.Compact,
        "footer" => MascotMode.Footer,
        _ => MascotMode.Footer,
    };

    /// <summary>Normalizes a mascot candidate wire value, defaulting empty to portopus.</summary>
    public static string NormalizeMascotCandidate(string? value)
    {
        string trimmed = (value ?? string.Empty).Trim();
        if (trimmed.Length == 0)
            return "portopus";
        if (trimmed.StartsWith("custom:", StringComparison.OrdinalIgnoreCase))
        {
            string id = trimmed["custom:".Length..].Trim();
            return id.Length == 0 ? "portopus" : "custom:" + id;
        }
        return trimmed.ToLowerInvariant();
    }
}

/// <summary>
/// Storage port for <see cref="UiSettings"/>. Implementations live in the
/// composition root, where the config file or existing config stores are
/// reachable; Presentation never touches disk.
/// </summary>
public interface IClientPreferencesStore
{
    /// <summary>Loads the current preferences.</summary>
    Result<UiSettings> Load();

    /// <summary>Persists preferences immediately.</summary>
    Result Save(UiSettings settings);
}

/// <summary>Snapshot of the active model/provider/agent after a settings edit.</summary>
public sealed record SettingsSessionValues(string Model, string Provider, string Agent);

/// <summary>Registered panel descriptor shown by the Panels settings category.</summary>
public sealed record SettingsPanelOption(string Id, string Title);

/// <summary>Context and edit callbacks shown on the Model settings page.</summary>
public sealed record SettingsContext(string Model = "", string Provider = "", string Agent = "")
{
    /// <summary>Custom pack ids discovered under ~/.harbor/mascots.</summary>
    public IReadOnlyList<string> MascotPacks { get; init; } = Array.Empty<string>();

    /// <summary>Additional locales declared by discovered packs.</summary>
    public IReadOnlyList<string> QuipLocales { get; init; } = Array.Empty<string>();

    /// <summary>Registered provider ids offered by the provider selector.</summary>
    public IReadOnlyList<string> ProviderChoices { get; init; } = Array.Empty<string>();

    /// <summary>Canonical provider/model ids offered by the model selector.</summary>
    public IReadOnlyList<string> ModelChoices { get; init; } = Array.Empty<string>();

    /// <summary>Registered agent names offered by the agent selector.</summary>
    public IReadOnlyList<string> AgentChoices { get; init; } = Array.Empty<string>();

    /// <summary>Registered panel descriptors offered by the Panels settings category.</summary>
    public IReadOnlyList<SettingsPanelOption> Panels { get; init; } = Array.Empty<SettingsPanelOption>();

    /// <summary>
    /// Persists and applies a model/provider/agent edit. Returns the updated
    /// session values on success or a validation/store error on failure.
    /// </summary>
    public Func<string, string, Result<SettingsSessionValues>>? ApplySessionValue { get; init; }

    /// <summary>
    /// Optional host hook for the unified model picker (PR3). Returning true
    /// means the host opened its picker and the inline selector is skipped.
    /// </summary>
    public Func<bool>? OpenModelPicker { get; init; }

    /// <summary>
    /// Optional host hook for the provider auth flow (PR4). Returning true
    /// means the host opened auth and the inline provider selector is skipped.
    /// </summary>
    public Func<bool>? OpenProviderAuth { get; init; }
}

/// <summary>Carries the previous and current settings snapshot after a persisted edit.</summary>
public sealed class UiSettingsChangedEventArgs(UiSettings previous, UiSettings current) : EventArgs
{
    /// <summary>Snapshot before the edit.</summary>
    public UiSettings Previous { get; } = previous;

    /// <summary>Snapshot after the edit.</summary>
    public UiSettings Current { get; } = current;
}

/// <summary>
/// State owner for the settings window: loads preferences once, validates and
/// persists every edit immediately through <see cref="IClientPreferencesStore"/>, and
/// applies the selected theme when it changes.
/// </summary>
public sealed class SettingsController
{
    private readonly IClientPreferencesStore _store;
    private readonly bool _applyTheme;

    /// <summary>Creates a controller and loads the initial preferences.</summary>
    public SettingsController(IClientPreferencesStore store, bool applyTheme = true)
    {
        ArgumentNullException.ThrowIfNull(store);
        _store = store;
        _applyTheme = applyTheme;
        Result<UiSettings> loaded = store.Load();
        if (loaded.IsSuccess)
        {
            Current = loaded.Value;
            LastError = string.Empty;
        }
        else
        {
            Current = UiSettings.Default;
            LastError = loaded.Error;
        }
    }

    /// <summary>Current preferences.</summary>
    public UiSettings Current { get; private set; }

    /// <summary>Last load/save error, or empty when the store is healthy.</summary>
    public string LastError { get; private set; }

    /// <summary>Raised after a successful persisted change with the previous and next snapshots.</summary>
    public event EventHandler<UiSettingsChangedEventArgs>? Changed;

    /// <summary>Re-reads persisted preferences after an external config edit.</summary>
    public Result<UiSettings> Reload()
    {
        Result<UiSettings> loaded = _store.Load();
        if (loaded.IsFailure)
        {
            LastError = loaded.Error;
            return loaded;
        }

        UiSettings previous = Current;
        Current = loaded.Value;
        LastError = string.Empty;
        if (previous != Current)
        {
            Changed?.Invoke(this, new UiSettingsChangedEventArgs(previous, Current));
        }

        return Result.Success(Current);
    }

    /// <summary>Persists a new snapshot immediately and applies side effects.</summary>
    public bool Update(UiSettings next)
    {
        ArgumentNullException.ThrowIfNull(next);
        if (next == Current)
        {
            return true;
        }

        Result saved = _store.Save(next);
        if (saved.IsFailure)
        {
            LastError = saved.Error;
            return false;
        }

        UiSettings previous = Current;
        Current = next;
        LastError = string.Empty;
        if (_applyTheme && !string.Equals(previous.Theme, next.Theme, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(next.Theme, "system", StringComparison.OrdinalIgnoreCase))
        {
            Harbor.DesignSystem.TerminalColorPalette.Apply(Harbor.DesignSystem.HarborTheme.ByName(next.Theme));
        }

        Changed?.Invoke(this, new UiSettingsChangedEventArgs(previous, next));
        return true;
    }

    /// <summary>
    /// Cycles the persisted theme to the next <see cref="UiSettings.ThemeChoices" />
    /// entry. Returns false and keeps the previous snapshot when the store
    /// rejects the save.
    /// </summary>
    public bool CycleTheme(out string nextTheme)
    {
        IReadOnlyList<string> choices = UiSettings.ThemeChoices;
        int index = -1;
        for (int i = 0; i < choices.Count; i++)
        {
            if (string.Equals(choices[i], Current.Theme, StringComparison.OrdinalIgnoreCase))
            {
                index = i;
                break;
            }
        }

        nextTheme = choices[(index + 1) % choices.Count];
        return Update(Current with { Theme = nextTheme });
    }

    /// <summary>
    /// Applies a theme palette preview without persisting or mutating the
    /// current settings snapshot. Used by staged theme choices.
    /// </summary>
    public void PreviewTheme(string theme)
    {
        if (!_applyTheme)
        {
            return;
        }

        ApplyThemePalette(theme);
    }

    /// <summary>Restores the palette of the committed theme after a staged preview.</summary>
    public void CancelThemePreview()
    {
        if (!_applyTheme)
        {
            return;
        }

        ApplyThemePalette(Current.Theme);
    }

    private static void ApplyThemePalette(string theme)
    {
        Harbor.DesignSystem.HarborTheme resolved =
            string.Equals(theme, "system", StringComparison.OrdinalIgnoreCase)
                ? Harbor.DesignSystem.HarborTheme.HarborDark
                : Harbor.DesignSystem.HarborTheme.ByName(theme);
        Harbor.DesignSystem.TerminalColorPalette.Apply(resolved);
    }
}
