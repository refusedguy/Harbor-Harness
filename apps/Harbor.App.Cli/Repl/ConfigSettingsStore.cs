using CSharpFunctionalExtensions;
using Harbor.Application.Configuration;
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

    private static UiSettings ToUiSettings(UserSettings stored) => new(
        Theme: string.IsNullOrWhiteSpace(stored.Theme) ? UiSettings.Default.Theme : stored.Theme,
        TokenMode: stored.TokenDisplay == TokenDisplayMode.Detailed
            ? TokenDetailMode.Detailed
            : TokenDetailMode.Compact,
        Sidebar: UiSettings.ParseSidebar(stored.SidebarMode),
        Mascot: stored.Mascot switch
        {
            MascotDisplay.Panel => MascotMode.Panel,
            MascotDisplay.Off => MascotMode.Off,
            _ => MascotMode.Footer,
        },
        ResumeCwd: stored.ResumeByCwd,
        VimEnabled: stored.VimMode,
        AutoReloadPlugins: stored.AutoReloadPlugins,
        PluginsEnabled: stored.PluginsEnabled,
        SkillFreshnessPill: stored.SkillFreshnessPill,
        ShowDiagnostics: stored.ShowDiagnostics,
        ShowTrace: stored.ShowTrace);

    public Result Save(UiSettings settings)
    {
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
                SidebarMode = UiSettings.ToWire(settings.Sidebar),
                Mascot = settings.Mascot switch
                {
                    MascotMode.Panel => MascotDisplay.Panel,
                    MascotMode.Off => MascotDisplay.Off,
                    _ => MascotDisplay.Footer,
                },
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
