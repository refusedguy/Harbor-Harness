using Harbor.App.Cli.Configuration;
using Harbor.Abstractions.Env;
using Harbor.App.Cli.Commands;
using Harbor.App.Cli.Demo;
using Harbor.Application.Configuration;
using Harbor.Application.Hooks;
using Harbor.Hosting;
using Harbor.Logging;
using Harbor.Telemetry;
using Harbor.Ui.Framework.Projection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

// A3 (DI analyzers): one deliberate temporary provider for the bootstrap
// logger factory (the Avalonia CreateBootstrapLoggerFactory pattern) — the
// CliConfig eager load must route warnings through the configured providers.
#pragma warning disable DI014, DI016

namespace Harbor.App.Cli.Hosting;

/// <summary>
///     Фасад совместимости: все существующие точки вызова Build не меняются.
///     Весь DI-граф собирается одним вызовом Registration.AddHarbor (§7.2).
/// </summary>
internal static partial class HostBuilder
{
    private static ILoggerFactory _loggerFactory = null!;
    private static ILogger _logger = null!;

    public static IHost Build(params string[] args)
    {
        string harborDir = EnsureHarborLayout();
        StartupProbe.Checkpoint("ensure-layout");
        StartupDebug.Mark("harbor-layout");
        var builder = CreateLeanBuilder(args);
        StartupDebug.Mark("host-builder");
        ConfigureLogging(builder, args);
        StartupProbe.Checkpoint("configure-logging");
        StartupDebug.Mark("configure-logging");

        // The bootstrap provider carries the console logger the host is
        // configured through. Its queue is written by a background thread, so
        // an undisposed provider keeps flushing "Building host" into whatever
        // Console.Out is current at the time — a line no caller can place in
        // its own output. The provider is therefore owned by the host below
        // and disposed with it, which drains the queue before the host's
        // Dispose returns (determinism for the CAF parity captures).
        ServiceProvider bootstrap = builder.Services.BuildServiceProvider();
        StartupDebug.Mark("bootstrap-provider");
        _loggerFactory = bootstrap.GetRequiredService<ILoggerFactory>();
        _logger = _loggerFactory.CreateLogger(typeof(HostBuilder).FullName ?? "HostBuilder");
        StartupProbe.BindLogger(_logger);
        StartupProbe.Checkpoint("bootstrap-provider");
        HostBuilderLog.BuildingHost(_logger);

        builder.Services.AddCliConfiguration(_loggerFactory, out var cliConfig);
        StartupProbe.Checkpoint("cli-config");

        // Весь граф — один вызов. Специфика CLI выражена пресетом (§3.3).
        builder.Services.AddHarbor(CliOptions(harborDir, cliConfig, builder.Configuration));
        StartupProbe.Checkpoint("add-harbor");

        // #3378: the CLI owns the receiving-half delivery policy (#2667). Core
        // registers an ungated HookRunner; re-register here so advisory hooks
        // pass through HookDeliveryGuard (dedupe + 60/min) before spawning.
        // Last registration wins — the same override pattern as AddCellForge.
        builder.Services.AddSingleton<IHookRunner>(sp => new HookRunner(
            logger: sp.GetRequiredService<ILogger<HookRunner>>(),
            deliveryAdmission: new HookDeliveryGuard().TryAccept));

        builder.Services.AddCliCompositeConfig();

        // UI_AND_DESIGN §2.7 Feature 10 (issue #23 slice 2, #384): the shared
        // skill-freshness snapshot. Seeded once at CLI startup, re-seeded on
        // `/skills refresh`, re-resolved on `/skills update`. Painted as the
        // default-on aggregate pill in the CellForge status line; the per-skill
        // detail panel stays host opt-in (HARBOR_SKILL_FRESHNESS=1). Host-owned
        // — never a renderer builtin, so the Alt+1..9 slot order stays pinned.
        builder.Services.AddSingleton<SkillFreshnessModel>();

        // CE-4: второй путь рендера. Регистрации ленивые — резолв только
        // когда интерактивный REPL выбрал CellForge; legacy-путь не меняется.
        builder.Services.AddCellForge(TryReadCellForgeUi());

        // `harbor demo` (HARBOR_DEMO=1, set by DemoCommand): override the
        // fail-closed default asker with the scripted auto-approving gate.
        // Last IPermissionService registration wins (same trick as AddCellForge).
        if (HarborEnv.Get(HarborEnv.Demo) is "1")
        {
            builder.Services.AddDemoRuntime();
        }

        var host = builder.Build();
        StartupProbe.Checkpoint("host-build");
        StartupDebug.Mark("host-built");

        // TaskTool holds a DeferredSubAgentRunner forwarder (built eagerly in
        // RegistriesModule, before ISessionStore/IAgentLoop exist). Its Attach
        // fires only on DI resolution — which no agent-loop path ever triggers
        // (only the /task-run slash command resolves it). Without this warmup
        // every task call in every session fails CanSpawn with the misleading
        // "sub-agents cannot invoke" error on a detached forwarder.
        _ = host.Services.GetRequiredService<Harbor.Abstractions.Agents.ISubAgentRunner>();
        StartupProbe.Checkpoint("host-warmup");

        AttachQuestionPresenter(host.Services);

        TraceRecorder traceRecorder = TraceRecorder.Start(harborDir);
        StartupProbe.Checkpoint("host-ready");
        return new BootstrappedHost(host, bootstrap, traceRecorder);
    }

    /// <summary>
    ///     Lean host builder: only the configuration Harbor consumes.
    ///     <c>Host.CreateApplicationBuilder</c> adds appsettings JSON, user
    ///     secrets, command-line providers, and reload-on-change file watchers
    ///     alongside default console/debug/eventsource logging. Harbor reads
    ///     its settings through <c>HARBOR_HOME</c> JSON stores and env vars, so
    ///     that stack is startup cost with no consumer.
    /// </summary>
    internal static HostApplicationBuilder CreateLeanBuilder(string[] args)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        StartupProbe.Checkpoint("build-empty-builder");
        // CLI args are parsed by Program/CliArgs, not as IConfiguration; positional
        // prompt text would make AddCommandLine throw "switch must start with --".
        builder.Configuration.AddEnvironmentVariables();
        StartupProbe.Checkpoint("config-env");
        return builder;
    }

    /// <summary>
    ///     The host <see cref="Build" /> returns: the built container plus the
    ///     bootstrap service provider the host was configured through, so one
    ///     <see cref="IDisposable.Dispose" /> releases both. The bootstrap
    ///     provider holds the console logger, whose background processor would
    ///     otherwise keep writing after the host is gone.
    /// </summary>
    private sealed class BootstrappedHost(IHost inner, IDisposable bootstrap, TraceRecorder traceRecorder) : IHost
    {
        public IServiceProvider Services => inner.Services;

        public Task StartAsync(CancellationToken cancellationToken) => inner.StartAsync(cancellationToken);

        public Task StopAsync(CancellationToken cancellationToken) => inner.StopAsync(cancellationToken);

        public void Dispose()
        {
            try
            {
                inner.Dispose();
            }
            finally
            {
                try
                {
                    bootstrap.Dispose();
                }
                finally
                {
                    traceRecorder.Dispose();
                }
            }
        }
    }

    /// <summary>
    ///     Attach the console surface to the model-facing question channel
    ///     (#1759), when this host has one.
    /// </summary>
    /// <param name="services">The built container.</param>
    /// <remarks>
    ///     <para>
    ///         The question channel lives in the core and knows nothing about
    ///         terminals; the surface that shows a question and reads the
    ///         answer lives here. Attaching it is this host's job, and the
    ///         host is the only place that knows which renderer is in charge.
    ///     </para>
    ///     <para>
    ///         The fullscreen renderer owns stdin for its frame loop, so the
    ///         console surface is not attached there: a question would be
    ///         printed over a screen that repaints itself, and the read would
    ///         fight the frame loop for the same keystrokes. A host with no
    ///         presenter answers every question with "there is nobody here to
    ///         ask", which is honest and never hangs.
    ///     </para>
    /// </remarks>
    private static void AttachQuestionPresenter(IServiceProvider services)
    {
        if (TuiMode.IsCellForgeSelected())
        {
            return;
        }

        var questions = services.GetService<Harbor.Application.Interaction.UserQuestionService>();
        var asker = services.GetService<Harbor.App.Cli.Repl.PlainUserQuestionAsker>();
        if (questions is not null && asker is not null)
        {
            questions.AttachPresenter(asker.AskAsync);
        }
    }

    /// <summary>
    ///     Best-effort read of the <c>consoleEx</c> section from
    ///     <c>~/.harbor/config.json</c> for DI registration. Runs before DI /
    ///     <see cref="Harbor.Application.Configuration.IConfigStore" /> exists,
    ///     so it mirrors <see cref="TuiMode" />'s pre-host readers: missing or
    ///     unreadable file ⇒ defaults, never a throw. Manual field extraction —
    ///     no JsonSerializer reflection on the AOT path.
    /// </summary>
    private static CellForgeUiConfig TryReadCellForgeUi()
    {
        try
        {
            string harborDir = Harbor.Abstractions.Filesystem.HarborPaths.GetHarborHome();
            string path = Path.Combine(harborDir, "config.json");
            if (!File.Exists(path))
                return CellForgeUiConfig.Default;
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
            if (!doc.RootElement.TryGetProperty("consoleEx", out var el)
                || el.ValueKind != System.Text.Json.JsonValueKind.Object)
            {
                return CellForgeUiConfig.Default;
            }

            bool enabled = !el.TryGetProperty("enabled", out var enabledEl)
                           || enabledEl.ValueKind != System.Text.Json.JsonValueKind.False;
            bool syncUpdates = el.TryGetProperty("syncUpdates", out var syncEl)
                ? syncEl.ValueKind != System.Text.Json.JsonValueKind.False
                : CellForgeUiConfig.Default.SyncUpdates;
            return new CellForgeUiConfig(enabled, syncUpdates);
        }
        catch
        {
            // Best-effort — defaults win over any config-read failure.
            return CellForgeUiConfig.Default;
        }
    }

    /// <summary>
    ///     CLI preset (di-design §3.3): jsonl storage + scrollback, and
    ///     <b>no event-bus middleware</b>.
    /// </summary>
    /// <remarks>
    ///     #478: this preset used to register
    ///     <c>new TypeFilterMiddleware(lf.CreateLogger&lt;TypeFilterMiddleware&gt;())</c>
    ///     — with no allowed types. That is not "filter everything", it is a filter
    ///     that admits every event while still declaring
    ///     <c>EventBusSinkKind.Mandatory</c>,
    ///     which <c>InMemoryEventBus</c> reads once in its constructor and which
    ///     therefore kept the CLI bus off its fast path on every publish. The
    ///     registration bought the mandatory-sink cost and returned nothing, and
    ///     its doc-comment promised configuration-driven filtering that no config
    ///     key ever fed. Removing it changes no event delivery: the filter passed
    ///     everything before, and nothing is registered now. The class stays, and
    ///     its constructor now rejects a typeless allowlist, so re-adding it means
    ///     naming the event types it is meant to admit —
    ///     <c>tests/Harbor.Architecture.Tests/TypeFilterRegistrationTests.cs</c>
    ///     fails the build if a product call site forgets.
    /// </remarks>
    private static HarborComposeOptions CliOptions(
        string harborDir,
        CliConfig cliConfig,
        Microsoft.Extensions.Configuration.IConfiguration configuration) => new()
    {
        HarborDir = harborDir,
        DefaultStorageBackend = "jsonl",
        EventBusScrollback = 1000,
        // #47/S2: export the event-bus queue-age percentiles to telemetry and
        // to the per-run log (harbor logs --last) every 30s.
        EventBusQueueAgeReportInterval = EventBusQueueAgeReporter.DefaultReportInterval,
        // #2674/G2: sample process RSS + CPU into the same meter every 30s.
        ResourceSampleInterval = ResourceSampler.DefaultSampleInterval,
        // #478: no EventBusMiddlewares — see the CliOptions remarks. The filter
        // registered here carried no allowed types and admitted every event, so
        // dropping it is delivery-neutral; what it stops is a Mandatory sink that
        // filtered nothing keeping the CLI off the fast path.
        DefaultTuiRenderer = cliConfig.DefaultTuiRenderer,
        RuntimeSwappable = cliConfig.RuntimeSwappable,
        Configuration = configuration,
        StartupCheckpoint = StartupProbe.Checkpoint,
        BootstrapLoggerFactory = () => _loggerFactory,
    };

    /// <summary>Create ~/.harbor and its session/cache subdirectories.</summary>
    private static string EnsureHarborLayout()
    {
        string harborDir = Harbor.Abstractions.Filesystem.HarborPaths.GetHarborHome();
        Directory.CreateDirectory(harborDir);
        Directory.CreateDirectory(Path.Combine(harborDir, "sessions"));
        Directory.CreateDirectory(Path.Combine(harborDir, "cache"));
        return harborDir;
    }
}

/// <summary>
///     SG6: BCL <c>[LoggerMessage]</c> delegates for <see cref="HostBuilder" /> (<c>HostBuilder.cs</c>).
///     Templates, levels and operands are 1-to-1 with the former <c>LogX</c> calls.
/// </summary>
internal static partial class HostBuilderLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Building host")]
    public static partial void BuildingHost(ILogger logger);
}
