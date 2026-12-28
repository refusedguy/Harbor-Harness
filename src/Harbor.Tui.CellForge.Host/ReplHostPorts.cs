using CSharpFunctionalExtensions;
using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Sessions;
using Harbor.Abstractions.Tools;
using Harbor.DesignSystem;
using Harbor.Ipc;
using Harbor.Ui.App.Client;
using Harbor.Ui.App.Commands;
using Harbor.Ui.App.Composer;
using Harbor.Ui.App.Settings;
using Harbor.Ui.App.State;
using Harbor.Ui.App.Auth;
using Microsoft.Extensions.Logging;

namespace Harbor.Tui.CellForge.Host;

/// <summary>Host-neutral view of the persisted configuration used by the TUI adapter.</summary>
internal sealed record ReplConfigView(
    string Provider,
    string Model,
    string Agent,
    string Tui,
    string Storage,
    int MaxSteps,
    decimal CostLimit,
    bool Onboarded);

/// <summary>Display projection of one catalogue model row.</summary>
internal sealed record ReplModelDisplayRow(
    string ModelId,
    string ProviderId,
    string DisplayName,
    int ContextWindow,
    string PriceText,
    bool IsFree,
    bool IsLocalProvider);

/// <summary>Configuration and client-preference operations implemented at the CLI composition root.</summary>
internal interface IReplConfigPort
{
    string DefaultPath { get; }

    ReplConfigView Default { get; }

    IClientPreferencesStore Preferences { get; }

    Task<Result<ReplConfigView>> LoadAsync(CancellationToken ct = default);

    Task<Result> SetAsync(string keyId, string value, CancellationToken ct = default);

    Task<Result> SetModelAsync(string providerId, string canonicalModel, CancellationToken ct = default);

    Task<Result> SetAgentAsync(string agent, CancellationToken ct = default);

    Task<Result> SetTuiAsync(string backendId, CancellationToken ct = default);

    Task<Result> SetStorageAsync(string storage, CancellationToken ct = default);
}

/// <summary>One provider preset projected for auth, onboarding and picker menus.</summary>
internal sealed record ReplProviderPreset(
    string Id,
    string DisplayName,
    string Description,
    string DefaultModel,
    bool RequiresApiKey,
    string? KeyPageUrl,
    string SetupHint);

/// <summary>Catalog reads (agents, providers, models, presets) over the client/runtime catalog.</summary>
internal interface IReplCatalogPort
{
    IReadOnlyList<ReplProviderPreset> Presets { get; }

    IHarborCatalogClient Client { get; }

    IReadOnlyList<ProviderId> GetRegisteredProviderIds();

    IReadOnlyList<AgentDefinition> GetAllAgents();

    Result<AgentDefinition> GetAgent(AgentName name);

    Task<Result<IReadOnlyList<ModelInfo>>> GetAllModelsAsync(CancellationToken ct = default);

    Task<Result<IReadOnlyList<ModelInfo>>> GetModelsCachedAsync(ProviderId providerId, CancellationToken ct = default);

    ReplModelDisplayRow ProjectModel(ModelInfo model, bool isLocalProvider);
}

/// <summary>Image attachment validation and decoding.</summary>
internal interface IReplImagePort
{
    Task<Result<ImageAttachment>> ReadAsync(
        string path,
        string providerId,
        string model,
        CancellationToken ct = default);
}

/// <summary>Session title regeneration and background title generation.</summary>
internal interface IReplSessionTitlePort
{
    Task<Result<string>> RegenerateAsync(string sessionId, CancellationToken ct = default);

    Task<Result<string>> GenerateAsync(
        Session session,
        IReadOnlyList<string> userMessages,
        CancellationToken ct = default);
}

/// <summary>Setup checklist signal snapshot.</summary>
internal sealed record ReplSetupSignals(bool ConfigFileExists, bool ProviderKeyStored, bool WorkspaceResolved);

/// <summary>First-run setup detection and provider health probe.</summary>
internal interface IReplSetupChecklistPort
{
    Task<ReplSetupSignals> DetectAsync(CancellationToken ct = default);

    Task<bool> HasCompletedSetupAsync(CancellationToken ct = default);

    Task<bool> CheckProviderHealthAsync(string? providerId, CancellationToken ct = default);
}

/// <summary>Update phases mirrored from the CLI update service.</summary>
internal enum ReplUpdatePhase
{
    Idle,
    Checking,
    UpToDate,
    Available,
    Applying,
    Installed,
    Failed,
    Disabled,
}

/// <summary>Host-neutral update state snapshot.</summary>
internal sealed record ReplUpdateSnapshot(
    ReplUpdatePhase Phase,
    string CurrentVersion,
    string LatestVersion,
    bool HasAvailableUpdate,
    string? Error,
    string? Note,
    string? ApplyBlockedReason,
    DateTimeOffset? LastCheckAt,
    int Revision,
    string? IndicatorVersion = null,
    bool IsInert = false);

/// <summary>Install facts and release metadata for the About view.</summary>
internal sealed record ReplUpdateInfo(
    string Name,
    string Version,
    string Author,
    string License,
    string RepositoryUrl,
    string ReleasesUrl,
    string InstallSource,
    string InstallDir,
    string Rid);

/// <summary>Release check and install state behind the About view.</summary>
internal interface IReplUpdatePort
{
    ReplUpdateSnapshot Snapshot { get; }

    ReplUpdateInfo Info { get; }

    bool IsInert { get; }

    event EventHandler? Changed;

    void StartAutomaticCheck();

    Task CheckNowAsync(CancellationToken ct = default);

    Task<bool> ApplyAvailableAsync(CancellationToken ct = default);
}

/// <summary>One installed plugin row.</summary>
internal sealed record ReplPluginInfo(
    string Name,
    string? Version,
    string Scope,
    string FullPath,
    bool Enabled);

/// <summary>Result of a plugin reload pass.</summary>
internal sealed record ReplPluginReloadSummary(IReadOnlyList<string> Notes);

/// <summary>Plugin reload and toggle operations owned by the daemon host.</summary>
internal interface IReplPluginsPort
{
    bool IsAvailable { get; }

    Task<ReplPluginReloadSummary> ReloadAsync(CancellationToken ct = default);

    IReadOnlyList<ReplPluginInfo> ListInstalled();

    Result Move(string source, string target);
}

/// <summary>Live renderer swap operations.</summary>
internal interface IReplRendererPort
{
    Maybe<string> TryGetBackendId();

    IReadOnlyCollection<string> AvailableBackends { get; }

    Task<bool> SwapRendererAsync(string backendId, CancellationToken ct = default);
}

/// <summary>TUI backend id discovery.</summary>
internal interface IReplTuiBackendsPort
{
    IReadOnlyList<string> AvailableIds();

    string ResolveCanonicalId(string rawId);
}

/// <summary>Theme store/watcher and file probing behind the TUI theme controller.</summary>
internal interface IReplThemeDirectoryWatcher : IDisposable
{
    HarborTheme? LastApplied { get; }

    void Poll();
}

internal interface IReplThemePort
{
    IThemeStore CreateStore();

    string ThemesDirectory { get; }

    bool FileExists(string path);

    bool DirectoryExists(string path);

    IReplThemeDirectoryWatcher WatchDirectory(
        string? directory,
        IThemeStore store,
        Action<HarborTheme> onApplied,
        Action<string> onError);
}

/// <summary>Mascot catalog projection for the settings dialog and live reload.</summary>
internal sealed record ReplMascotCatalog(IReadOnlyList<string> PackIds, IReadOnlyList<string> QuipLocales);

/// <summary>Mascot pack catalog loading and baking.</summary>
internal interface IReplMascotPort
{
    ReplMascotCatalog LoadCatalog();

    Result<Harbor.Tui.CellForge.Mascot.MascotPack> ResolvePack(string packId);

    string DefaultDirectory { get; }

    string ConfigFilePath { get; }

    IDisposable WatchDirectory(Action onChanged);
}

/// <summary>Filesystem operations needed by TUI host controllers.</summary>
internal interface IReplFileIoPort
{
    bool FileExists(string path);

    bool DirectoryExists(string path);

    Task<byte[]> ReadAllBytesAsync(string path, CancellationToken ct = default);

    Task WriteAllBytesAsync(string path, byte[] bytes, CancellationToken ct = default);

    IReadOnlyList<string>? ReadLines(string path, int maxLines);

    Task<Result<string>> RunRgFilesAsync(string directory, CancellationToken ct = default);

    Task<Result<string>> RunShellCommandAsync(
        string program, IReadOnlyList<string> arguments, CancellationToken ct = default);

    Result Move(string source, string target);

    string CurrentDirectory { get; }

    string NextUniqueAnnotatedPath(string sourcePath, string sourceName);

    Task<Result<string>> RestoreRewindFilesAsync(
        string directory, string sessionId, CancellationToken ct = default);
}

/// <summary>External editor process launch.</summary>
internal interface IReplProcessPort
{
    int? LaunchEditor(string commandLine);
}

/// <summary>Startup probe hooks.</summary>
internal interface IReplStartupProbePort
{
    void MarkFirstFrame();

    void Checkpoint(string name);

    void ReportOnce(ILogger logger);

    void NotifyFrameRendered();
}

/// <summary>Workspace change reports for the turn-change summary.</summary>
internal interface IReplTurnChangeSource
{
    IReadOnlyList<TurnChangeReport> Reports { get; }
}

/// <summary>Diagnostics snapshot push source.</summary>
internal sealed class ReplDiagnosticsSnapshotEventArgs(
    IReadOnlyList<Harbor.Abstractions.Models.DiagnosticIssue> snapshot) : EventArgs
{
    public IReadOnlyList<Harbor.Abstractions.Models.DiagnosticIssue> Snapshot { get; } = snapshot;
}

internal interface IReplDiagnosticsSource
{
    IReadOnlyList<Harbor.Abstractions.Models.DiagnosticIssue> Snapshot { get; }

    event EventHandler<ReplDiagnosticsSnapshotEventArgs>? Changed;
}

/// <summary>Skill freshness entry projected for the TUI host.</summary>
internal sealed record ReplSkillFreshnessEntry(string Name, bool IsStale);

/// <summary>Outcome of one <c>/skills update</c> attempt.</summary>
internal enum ReplSkillUpdateOutcome
{
    Updated,
    NoOp,
    Failed,
}

/// <summary>Result of one <c>/skills update</c> attempt.</summary>
internal sealed record ReplSkillUpdateResult(ReplSkillUpdateOutcome Outcome, string Message);

/// <summary>Skill freshness refresh and update operations behind <c>/skills</c>.</summary>
internal interface IReplSkillsPort
{
    IReadOnlyList<ReplSkillFreshnessEntry>? Refresh();

    Task<ReplSkillUpdateResult?> UpdateAsync(IReadOnlyList<string> names, CancellationToken ct = default);
}

/// <summary>Permission rule listing and editing behind <c>/permissions</c>.</summary>
internal interface IReplPermissionsPort
{
    Task<Result> ExecuteAsync(
        string? activeAgentName,
        Session session,
        IReadOnlyList<string> args,
        Action<string> writer,
        CancellationToken ct = default);
}

/// <summary>Everything the TUI host needs from the composition root.</summary>
internal sealed record ReplHostPorts(
    ILogger Logger,
    Harbor.Ui.App.Client.HarborClientHost ClientHost,
    IReplConfigPort Config,
    IReplCatalogPort Catalog,
    IReplImagePort Images,
    IReplSessionTitlePort SessionTitles,
    IReplSetupChecklistPort SetupChecklist,
    IReplUpdatePort Update,
    IReplPluginsPort Plugins,
    IReplRendererPort? Renderer,
    IReplTuiBackendsPort TuiBackends,
    IReplThemePort Theme,
    IReplMascotPort Mascot,
    IReplFileIoPort Files,
    IReplProcessPort Processes,
    IReplStartupProbePort StartupProbe,
    IReplTurnChangeSource TurnChanges,
    IReplDiagnosticsSource? DiagnosticsSource,
    IPromptHistoryStore PromptHistory,
    IUrlLauncher UrlLauncher,
    Harbor.Ui.App.Panels.IPanelRegistry? PanelRegistry,
    Harbor.Ui.App.Panels.IPanelDataGateway? PanelData,
    Harbor.Ui.App.Panels.IPanelSessionGateway? PanelSessions,
    Harbor.Ipc.IHarborSessionClient? SessionClient,
    Harbor.Ui.Framework.Diagnostics.IDiagnosticsPanel? DiagnosticsPanel,
    bool IsAttach = false,
    Func<Harbor.Tui.CellForge.StarNag.StarNagCard?>? StarNagCardFactory = null,
    IReplSkillsPort? Skills = null,
    IReplPermissionsPort? Permissions = null,
    Func<bool>? AgentRunningProbe = null,
    Action<Harbor.Abstractions.Models.Session, Harbor.Abstractions.Agents.AgentDefinition>? LegacyAgentBind = null);
