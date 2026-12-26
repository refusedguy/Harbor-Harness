using CSharpFunctionalExtensions;
using Harbor.Application.Configuration;
using Harbor.Tui.CellForge.Mascot;
using Harbor.Tui.CellForge.Panels;
using Harbor.Tui.CellForge.Widgets;

namespace Harbor.App.Cli.Repl;

/// <summary>
///     Settings adapter over the whole-config store: the presentation layer
///     edits <see cref="UiSettings"/> synchronously, while persistence lives in
///     the <c>settings</c> section of <c>HarborConfig</c> behind the async
///     <see cref="IConfigStore"/>.
/// </summary>
internal sealed class ConfigSettingsStore(IConfigStore configStore) : ISettingsStore
{
    public Result<UiSettings> Load() =>
        configStore.LoadAsync().ConfigureAwait(false).GetAwaiter().GetResult()
            .Map(config => ToUiSettings(config.Settings ?? UserSettings.Default));

    private static UiSettings ToUiSettings(UserSettings stored)
    {
        SidebarMode sidebar = UiSettings.ParseSidebar(stored.SidebarMode);
        if (!stored.ShowSidebar)
        {
            // A persisted hidden flag must surface as the explicit Off preset,
            // never silently keep a sidebar state the user cannot see.
            sidebar = SidebarMode.Hidden;
        }

        ShellSessionsStyle sessions = UiSettings.ShellSessionsStyleFor(
            sidebar,
            UiSettings.ParseSessionsStyle(stored.SessionsStyle));
        UiSettings settings = new(
        Theme: string.IsNullOrWhiteSpace(stored.Theme) ? UiSettings.Default.Theme : stored.Theme,
        TokenMode: stored.TokenDisplay == TokenDisplayMode.Detailed
            ? TokenDetailMode.Detailed
            : TokenDetailMode.Compact,
        Hints: stored.Hints,
        Sidebar: sidebar,
        SidebarSide: UiSettings.ParseSidebarSide(stored.SidebarSide),
        SidebarWidth: Math.Clamp(stored.SidebarWidth, ShellChromeConfig.MinWidth, SideBarLayout.MaxWidth),
        ContextSidebarWidth: Math.Clamp(stored.ContextSidebarWidth, ShellChromeConfig.MinWidth, ShellChromeConfig.MaxWidth),
        ContextSidebarCollapsed: stored.ContextSidebarCollapsed,
        Sessions: sessions,
        Panels: UiSettings.ParsePanelsPlacement(stored.PanelsPlacement),
        PanelSide: UiSettings.ParsePanelSide(stored.PanelSide),
        PanelWidth: StoredPanelWidth(stored.PanelDockWidth),
        DisabledPanels: stored.DisabledPanels is { Count: > 0 } disabled
            ? [.. disabled]
            : null,
        PanelShortcuts: ToPanelShortcuts(stored.PanelShortcuts),
        Mascot: stored.Mascot switch
        {
            MascotDisplay.Auto => MascotMode.Auto,
            MascotDisplay.Panel or MascotDisplay.ThreeD => MascotMode.Panel,
            MascotDisplay.Kitty => MascotMode.Kitty,
            MascotDisplay.Off => MascotMode.Off,
            MascotDisplay.Compact => MascotMode.Compact,
            _ => MascotMode.Footer,
        },
        ResumeCwd: stored.ResumeByCwd,
        VimEnabled: stored.VimMode,
        AutoReloadPlugins: stored.AutoReloadPlugins,
        PluginsEnabled: stored.PluginsEnabled,
        SkillFreshnessPill: stored.SkillFreshnessPill,
        ShowDiagnostics: stored.ShowDiagnostics,
        ShowTrace: stored.ShowTrace,
        Quips: stored.Quips switch
        {
            QuipsDisplay.RuMemes => MascotQuipMode.RuMemes,
            QuipsDisplay.En => MascotQuipMode.En,
            _ => MascotQuipMode.Off,
        },
        QuipLocale: string.IsNullOrWhiteSpace(stored.QuipLocale) ? "auto" : stored.QuipLocale,
        MascotPack: string.IsNullOrWhiteSpace(stored.MascotPack) ? MascotPack.BuiltInId : stored.MascotPack,
        MascotCandidate: UiSettings.NormalizeMascotCandidate(stored.MascotCandidate),
        MascotStyle: UiSettings.ParseMascotStyle(stored.MascotStyle),
        WelcomeBackdrop: UiSettings.ParseWelcomeBackdrop(stored.WelcomeBackdrop),
        WelcomeScene: UiSettings.ParseWelcomeScene(stored.WelcomeScene),
        LastWelcomeScene: UiSettings.ParseLastWelcomeScene(stored.LastWelcomeScene),
        WelcomeEffects: UiSettings.ParseWelcomeEffects(stored.WelcomeEffects),
        WelcomeTransition: UiSettings.ParseWelcomeTransition(stored.WelcomeTransition));
        return settings.NormalizeShell();
    }

    private static int StoredPanelWidth(int stored) =>
        stored <= 0 ? 0 : ShellChromeConfig.ClampPanelWidth(stored);

    private static Dictionary<string, string>? ToDictionary(IReadOnlyDictionary<string, string> shortcuts)
    {
        if (shortcuts.Count == 0)
        {
            return null;
        }

        var copy = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach ((string key, string value) in shortcuts)
        {
            copy[key] = value;
        }

        return copy;
    }

    private static IReadOnlyDictionary<string, string>? ToPanelShortcuts(Dictionary<string, string>? stored)
    {
        if (stored is null || stored.Count == 0)
        {
            return null;
        }

        var overrides = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach ((string panelId, string chord) in stored)
        {
            if (!string.IsNullOrWhiteSpace(panelId)
                && PanelShortcuts.TryNormalize(chord, out string normalized))
            {
                overrides[panelId] = normalized;
            }
        }

        return overrides.Count == 0 ? null : overrides;
    }

    public Result Save(UiSettings settings)
    {
        settings = settings.NormalizeShell();
        Result updated = configStore.UpdateAsync(config =>
        {
            UserSettings current = config.Settings ?? UserSettings.Default;
            config.Settings = current with
            {
                Theme = settings.Theme,
                TokenDisplay = settings.TokenMode == TokenDetailMode.Detailed
                    ? TokenDisplayMode.Detailed
                    : TokenDisplayMode.Compact,
                ShowSidebar = settings.Sidebar != SidebarMode.Hidden,
                Hints = settings.Hints,
                SidebarMode = UiSettings.ToWire(settings.Sidebar),
                SidebarSide = UiSettings.ToWire(settings.SidebarSide),
                SidebarWidth = Math.Clamp(settings.SidebarWidth, ShellChromeConfig.MinWidth, SideBarLayout.MaxWidth),
                ContextSidebarWidth = Math.Clamp(settings.ContextSidebarWidth, ShellChromeConfig.MinWidth, ShellChromeConfig.MaxWidth),
                ContextSidebarCollapsed = settings.ContextSidebarCollapsed,
                SessionsStyle = UiSettings.ToWire(settings.Sessions),
                PanelsPlacement = UiSettings.ToWire(settings.Panels),
                PanelSide = UiSettings.ToWire(settings.PanelSide),
                PanelDockWidth = settings.PanelWidth <= 0 ? 0 : ShellChromeConfig.ClampPanelWidth(settings.PanelWidth),
                DisabledPanels = settings.EffectiveDisabledPanels.Count > 0
                    ? [.. settings.EffectiveDisabledPanels]
                    : null,
                PanelShortcuts = ToDictionary(settings.EffectivePanelShortcuts),
                Mascot = settings.Mascot switch
                {
                    MascotMode.Auto => MascotDisplay.Auto,
                    MascotMode.Panel => MascotDisplay.ThreeD,
                    MascotMode.Kitty => MascotDisplay.Kitty,
                    MascotMode.Off => MascotDisplay.Off,
                    MascotMode.Compact => MascotDisplay.Compact,
                    _ => MascotDisplay.Footer,
                },
                Quips = settings.Quips switch
                {
                    MascotQuipMode.RuMemes => QuipsDisplay.RuMemes,
                    MascotQuipMode.En => QuipsDisplay.En,
                    _ => QuipsDisplay.Off,
                },
                QuipLocale = settings.QuipLocale,
                MascotPack = settings.MascotPack,
                MascotCandidate = UiSettings.NormalizeMascotCandidate(settings.MascotCandidate),
                MascotStyle = UiSettings.ToWire(settings.MascotStyle),
                WelcomeBackdrop = UiSettings.ToWire(settings.WelcomeBackdrop),
                WelcomeScene = UiSettings.ToWireWelcomeScene(settings.WelcomeScene),
                LastWelcomeScene = UiSettings.ParseLastWelcomeScene(settings.LastWelcomeScene),
                WelcomeEffects = UiSettings.ToWire(settings.WelcomeEffects),
                WelcomeTransition = UiSettings.ToWire(settings.WelcomeTransition),
                ResumeByCwd = settings.ResumeCwd,
                VimMode = settings.VimEnabled,
                AutoReloadPlugins = settings.AutoReloadPlugins,
                PluginsEnabled = settings.PluginsEnabled,
                SkillFreshnessPill = settings.SkillFreshnessPill,
                ShowDiagnostics = settings.ShowDiagnostics,
                ShowTrace = settings.ShowTrace,
            };
            return config;
        }).ConfigureAwait(false).GetAwaiter().GetResult();
        return updated;
    }
}
