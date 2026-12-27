using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Providers;
using Harbor.Abstractions.Sessions;
using Harbor.Application.Configuration;
using Harbor.Application.Observability;
using Harbor.Hosting.Rendering;
using Harbor.Ipc;
using Harbor.Registries.Agents;
using Harbor.Registries.Providers;
using Microsoft.Extensions.Logging;

namespace Harbor.App.Cli.Repl;

/// <summary>
///     The always-present container services a CellForge run needs (issue #486
///     finding 3): configuration, registries, bus, agent, the slash adapter the
///     composition root built, and a logger. Eight members — the most a
///     bundle carries under the issue's own done-state — so inserting one more
///     service here rebinds only this bundle's call sites, never the runner's.
/// </summary>
internal sealed record CellForgeCoreServices(
    IConfigStore ConfigStore,
    IProviderRegistry ProviderRegistry,
    IAgentRegistry AgentRegistry,
    AuthStore AuthStore,
    IEventBus EventBus,
    IAgent Agent,
    SlashCommandDispatcher Slashes,
    ILogger Logger);

/// <summary>
///     The nullable host-provided integrations (issue #486 finding 3): every
///     member may be absent — test doubles and hosts without the registration
///     pass null, which is the documented degradation each consumer already
///     implements rather than a second wiring.
/// </summary>
internal sealed record CellForgeOptionalServices(
    ISessionStore? SessionStore,
    IRendererPipeline? RendererPipeline,
    ITokenTracker? Tokens,
    Harbor.Hosting.PluginReloadService? PluginReload,
    IProviderHealthCheck? HealthCheck,
    Harbor.Ui.App.Panels.IPanelRegistry? PanelRegistry,
    Harbor.Application.Diagnostics.DiagnosticsAggregator? DiagnosticsAggregator,
    // #857: the worktree column of the /jump palette. Null in test doubles and
    // in a host that registered no query — the command then lists sessions
    // only, the degradation the jump panel already documents.
    Harbor.Abstractions.Git.IGitQuery? GitQuery)
{
    /// <summary>
    ///     The harness-side change oracle (#1745). Null in test doubles and in
    ///     a host that registered no oracle: the REPL then prints nothing
    ///     about what a turn changed, which is honest rather than empty.
    /// </summary>
    public TurnChangeOracle? TurnChanges { get; init; }

    /// <summary>
    ///     Release check/install state. Null in test doubles and minimal hosts:
    ///     the runner falls back to <c>UpdateService.Inert</c>, which never
    ///     touches the network or the install directory.
    /// </summary>
    public Harbor.App.Cli.Update.UpdateService? UpdateService { get; init; }

    /// <summary>Directory lister behind the file-tree panel; null shows the honest unavailable state.</summary>
    public Harbor.Ui.App.Panels.IFileTreeLoader? FileTrees { get; init; }

    /// <summary>Shared ILogger ring buffer behind the logs panel; null shows the honest unavailable state.</summary>
    public Harbor.Ui.Framework.Diagnostics.IDiagnosticsPanel? Diagnostics { get; init; }

    /// <summary>Live session projection for panel rows / open action; null lets the runner adapt its switch manager.</summary>
    public Harbor.Ui.App.Panels.IPanelSessionGateway? PanelSessions { get; init; }

    /// <summary>
    ///     Shared renderer-neutral client host on the attach path. Local hosts
    ///     keep the direct in-process agent path until the TUI adapter extraction.
    /// </summary>
    public Harbor.Ui.App.Client.HarborClientHost? ClientHost { get; init; }

    /// <summary>
    ///     Daemon-owned settings/auth client used by the provider auth modal and
    ///     onboarding persistence (ADR-088 S5). Null only in minimal test doubles.
    /// </summary>
    public Harbor.Ipc.IHarborSettingsClient? SettingsClient { get; init; }

    /// <summary>
    ///     Catalog role client for renderer-neutral UI controllers (model picker).
    ///     Local composition falls back to <see cref="ProviderRegistryCatalogClient" />
    ///     when no <see cref="IHarborClient" /> is registered.
    /// </summary>
    public IHarborCatalogClient? CatalogClient { get; init; }
}
