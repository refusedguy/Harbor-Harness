using Harbor.Application.Configuration;
using Harbor.Registries.Events;
using Harbor.Telemetry;

using Harbor.Abstractions.Events;
using Microsoft.Extensions.Logging;

namespace Harbor.Hosting;

/// <summary>Builtin tool catalog size (§3.3).</summary>
public enum HarborToolSetKind
{
    /// <summary>Read/Write/Edit/Bash/Glob/Grep/Ls/Patch/Notebook/Tree — desktop-safe subset.</summary>
    Standard10,

    /// <summary>All 14 builtins (+ Task, WebFetch, RipGrep, McpTool).</summary>
    Full14,
}

/// <summary>Where the agent registry takes its default provider/model from.</summary>
public enum HarborAgentModelSource
{
    /// <summary>config.json → HarborConfig.EffectiveModel (CLI).</summary>
    HarborConfig,

    /// <summary>HARBOR_MODEL env or CommonConfig.DefaultProvider/DefaultModel (desktop).</summary>
    CommonConfig,
}

/// <summary>Provider registry construction flavor.</summary>
public enum HarborProviderFlavor
{
    /// <summary>Ollama via IHttpClientFactory + native Anthropic/OpenAI + AuthStore-backed json discovery.</summary>
    CliFull,

    /// <summary>Ollama direct (OLLAMA_HOST) + json discovery over injected resolver/catalog.</summary>
    Desktop,
}

/// <summary>
///     App-provided composition specifics. Presets (CliFull / Desktop) are plain
///     data — release variants are options, not <c>#if</c> scatter (§3.3).
/// </summary>
public sealed class HarborComposeOptions
{
    /// <summary>~/.harbor equivalent; defaults to the real user home.</summary>
    public string HarborDir { get; init; } = DefaultHarborDir();

    /// <summary>Default storage backend when neither config nor HARBOR_STORAGE set. CLI: jsonl, desktop: memory.</summary>
    public string DefaultStorageBackend { get; init; } = "jsonl";

    /// <summary>
    ///     Default TUI renderer name from app config (CLI reads cli.json).
    ///     <c>null</c>/empty/"auto" means the Hosting default ("spectre-tui" under
    ///     the Spectre feature flag, "plain" otherwise).
    /// </summary>
    public string? DefaultTuiRenderer { get; init; }

    /// <summary>
    ///     Whether the renderer backend can be swapped at runtime
    ///     (<c>ui.runtime_swappable</c> toggle, renderer-unification Phase
    ///     6.3). The <c>HARBOR_TUI_RUNTIME_SWAP</c> env var overrides this.
    ///     Defaults to true — a mid-session <c>/renderer</c> swap is safe by
    ///     design (CAS-gated, state-restoring) and opting out only pins the
    ///     startup backend.
    /// </summary>
    public bool RuntimeSwappable { get; init; } = true;

    /// <summary>
    ///     Extra event-bus middlewares. Since #478 no shipped preset registers any:
    ///     the CLI used to add a <c>TypeFilterMiddleware</c> built with no allowed
    ///     types, which filtered nothing while declaring
    ///     <c>EventBusSinkKind.Mandatory</c>, and the desktop app passed none. A
    ///     host that wants one must say which event types it admits.
    ///     Factory receives the bootstrap logger factory; <c>null</c> means "no
    ///     sinks".
    /// </summary>
    public Func<ILoggerFactory, IReadOnlyList<IEventBusMiddleware>>? EventBusMiddlewares { get; init; }

    /// <summary>Event bus scrollback capacity (CLI: 1000, Avalonia: library default).</summary>
    public int? EventBusScrollback { get; init; }

    /// <summary>
    ///     Cadence at which the event-bus queue-age snapshot (p50/p95/p99/max
    ///     dispatch duration, oldest-pending age, inflight, published — #47/S2)
    ///     is exported to the metrics surface and written to the per-run log
    ///     (<c>harbor logs --last</c>). <c>null</c> registers the reporter with no
    ///     background cadence, leaving <c>Report()</c> to the caller — the
    ///     default for embedded hosts and tests, so no timer starts behind their
    ///     back.
    /// </summary>
    public TimeSpan? EventBusQueueAgeReportInterval { get; init; }

    /// <summary>
    ///     Process-resource sampling cadence (#2674 G2). <see langword="null" />
    ///     leaves the sampler inert unless a host calls <c>Report()</c> itself;
    ///     the CLI/desktop presets set <see cref="ResourceSampler.DefaultSampleInterval" />.
    /// </summary>
    public TimeSpan? ResourceSampleInterval { get; init; }

    /// <summary>Override for config.json location; defaults to &lt;HarborDir&gt;/config.json.</summary>
    public string? ConfigPath { get; init; }

    /// <summary>
    ///     Host configuration handed to plugins (CLI passes
    ///     builder.Configuration). Null → empty configuration.
    /// </summary>
    public Microsoft.Extensions.Configuration.IConfiguration? Configuration { get; init; }

    /// <summary>
    ///     Optional callback notified at composition phase boundaries. The CLI
    ///     wires this to its startup probe; null keeps composition silent.
    /// </summary>
    public Action<string>? StartupCheckpoint { get; init; }

    /// <summary>
    ///     App-provided bootstrap logger factory (already wired to the app's
    ///     logging providers). When null, Hosting creates a quiet internal one.
    /// </summary>
    public Func<ILoggerFactory>? BootstrapLoggerFactory { get; init; }

    /// <summary>Compile-time feature set (single mapping point: HarborBuildFeatures).</summary>
    public HarborFeatureSet Features { get; init; } = HarborBuildFeatures.Detect;

    /// <summary>Builtin tool catalog size (default: Full14).</summary>
    public HarborToolSetKind ToolSet { get; init; } = HarborToolSetKind.Full14;

    /// <summary>Load mcp.json overlays and register McpToolTool (default: true).</summary>
    public bool IncludeMcpTools { get; init; } = true;

    /// <summary>
    ///     Remote MCP transports beyond the builtin <c>http</c>/<c>sse</c> (#477).
    ///     Each is matched by its <see cref="Harbor.Tools.Mcp.IMcpTransportFactory.Name" />
    ///     against the mcp.json <c>transport</c> field, so a new transport kind is
    ///     a registration here rather than an edit to the MCP registry. Null →
    ///     builtins only. A name that shadows a builtin is rejected at composition.
    /// </summary>
    public IReadOnlyList<Harbor.Tools.Mcp.IMcpTransportFactory>? McpTransports { get; init; }

    /// <summary>Where the agent registry reads its default model (default: HarborConfig).</summary>
    public HarborAgentModelSource ModelSource { get; init; } = HarborAgentModelSource.HarborConfig;

    /// <summary>Provider registry construction flavor (default: CliFull).</summary>
    public HarborProviderFlavor Providers { get; init; } = HarborProviderFlavor.CliFull;

    /// <summary>Desktop flavor only: auth resolver handed to OpenAI-compatible clients.</summary>
    public Harbor.Abstractions.Providers.IAuthResolver? DesktopAuthResolver { get; init; }

    /// <summary>Desktop flavor only: model catalog handed to OpenAI-compatible clients.</summary>
    public Harbor.Providers.OpenAiCompatible.IModelCatalog? DesktopModelCatalog { get; init; }

    /// <summary>
    ///     Register the Hosting-owned ICommonConfigStore + CommonConfig singleton.
    ///     Desktop apps bring their own async-loaded store — set false there.
    /// </summary>
    public bool RegisterCommonConfigStore { get; init; } = true;

    /// <summary>Hook invoked right after the configuration module ran (e.g. override ctx.Common).</summary>
    public Action<HarborCompositionContext>? AfterConfiguration { get; init; }

    /// <summary>
    ///     Where the visible telemetry sink writes (#1741/#1742).
    ///     <see cref="TelemetryExportTarget.None" /> — the default — means the
    ///     process instruments telemetry and exports nothing: a test run or a
    ///     normal session stays quiet until a host asks for output.
    ///     <para>
    ///         The environment overrides this: <c>HARBOR_TELEMETRY_EXPORT</c>
    ///         (<c>none</c> | <c>console</c> | <c>file</c>) wins over the value
    ///         set here, so an operator can turn the sink on for one run
    ///         without touching the host.
    ///     </para>
    /// </summary>
    public TelemetryExportTarget TelemetryExport { get; init; } = TelemetryExportTarget.None;

    /// <summary>
    ///     File the <c>file</c> telemetry sink appends to. Defaults to
    ///     <c>&lt;HarborDir&gt;/logs/telemetry.txt</c> when the target is
    ///     <see cref="TelemetryExportTarget.File" /> and no path is given.
    /// </summary>
    public string? TelemetryExportPath { get; init; }

    /// <summary>Cap on one exported telemetry record, in bytes. Overridden by <c>HARBOR_TELEMETRY_MAX_RECORD_BYTES</c>.</summary>
    public int? TelemetryExportMaxRecordBytes { get; init; }

    /// <summary>Cap on the bytes the telemetry sink holds. Overridden by <c>HARBOR_TELEMETRY_MAX_BUFFER_BYTES</c>.</summary>
    public int? TelemetryExportMaxBufferBytes { get; init; }

    /// <summary>Full CLI preset: jsonl storage by default, env overrides apply at runtime.</summary>
    public static HarborComposeOptions CliDefault() => new()
    {
        DefaultStorageBackend = "jsonl",
        EventBusScrollback = 1000,
        EventBusQueueAgeReportInterval = EventBusQueueAgeReporter.DefaultReportInterval,
        ResourceSampleInterval = ResourceSampler.DefaultSampleInterval,
    };

    /// <summary>Desktop preset: memory storage by default, no middlewares, no scrollback override.</summary>
    public static HarborComposeOptions DesktopDefault() => new()
    {
        DefaultStorageBackend = "memory",
        EventBusQueueAgeReportInterval = EventBusQueueAgeReporter.DefaultReportInterval,
        ResourceSampleInterval = ResourceSampler.DefaultSampleInterval,
    };

    private static string DefaultHarborDir() => Harbor.Abstractions.Filesystem.HarborPaths.GetHarborHome();
}
