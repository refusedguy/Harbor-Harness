using Harbor.App.Cli.Commands;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Harbor.App.Cli.Tests;

/// <summary>
///     #2668 — <c>harbor doctor</c> finding logic. The environment is substituted
///     with delegates, so the acceptance case (a missing key produces a WARN that
///     names the variable) is proved without a real provider, a real key or a
///     real filesystem write.
/// </summary>
public class DoctorDiagnosticsTests
{
    [Test]
    public async Task ApiKeys_MissingKey_Warns_AndNamesEnvVar()
    {
        DoctorCredential[] credentials = [new("kilocode", "KILO_API_KEY", "https://example.test/keys")];

        DoctorCheck check = DoctorDiagnostics.ApiKeys(credentials, static _ => null);

        await Assert.That(check.Status).IsEqualTo(DoctorStatus.Warn);
        await Assert.That(check.Detail).Contains("KILO_API_KEY");
        await Assert.That(check.Hint ?? string.Empty).Contains("KILO_API_KEY");
    }

    [Test]
    public async Task ApiKeys_MissingKey_AmongSeveral_NamesEveryMissingVar()
    {
        DoctorCredential[] credentials =
        [
            new("kilocode", "KILO_API_KEY", null),
            new("openai", "OPENAI_API_KEY", null),
            new("ollama", string.Empty, null),
        ];

        DoctorCheck check = DoctorDiagnostics.ApiKeys(
            credentials,
            static name => string.Equals(name, "OPENAI_API_KEY", StringComparison.Ordinal) ? "present" : null);

        await Assert.That(check.Status).IsEqualTo(DoctorStatus.Warn);
        await Assert.That(check.Detail).Contains("KILO_API_KEY");
        await Assert.That(check.Detail).DoesNotContain("OPENAI_API_KEY");
        await Assert.That(check.Detail).DoesNotContain("present");
    }

    [Test]
    public async Task ApiKeys_PresentKey_IsOk_AndDoesNotLeakTheValue()
    {
        const string secret = "klo_do_not_print_me";
        DoctorCredential[] credentials = [new("kilocode", "KILO_API_KEY", null)];

        DoctorCheck check = DoctorDiagnostics.ApiKeys(credentials, _ => secret);

        await Assert.That(check.Status).IsEqualTo(DoctorStatus.Ok);
        await Assert.That(check.Detail).DoesNotContain(secret);
    }

    [Test]
    public async Task ApiKeys_OnlyLocalProviders_IsOk()
    {
        DoctorCredential[] credentials = [new("ollama", string.Empty, null)];

        DoctorCheck check = DoctorDiagnostics.ApiKeys(credentials, static _ => null);

        await Assert.That(check.Status).IsEqualTo(DoctorStatus.Ok);
        await Assert.That(check.Detail).Contains("no key-based providers");
    }

    [Test]
    public async Task Storage_UnwritableDirectory_IsFail_WithActionableHint()
    {
        DoctorCheck check = DoctorDiagnostics.Storage(
            "jsonl", "/nonexistent/harbor", static _ => (false, "permission denied"));

        await Assert.That(check.Status).IsEqualTo(DoctorStatus.Fail);
        await Assert.That(check.Detail).Contains("permission denied");
        await Assert.That(check.Hint ?? string.Empty).Contains("HARBOR_STORAGE");
    }

    [Test]
    public async Task Storage_MemoryBackend_NeedsNoDiskProbe()
    {
        DoctorCheck check = DoctorDiagnostics.Storage(
            "memory", "/does/not/exist", static _ => (false, "must not be called"));

        await Assert.That(check.Status).IsEqualTo(DoctorStatus.Ok);
        await Assert.That(check.Detail).Contains("no disk access needed");
    }

    [Test]
    public async Task Renderers_Empty_IsFail()
    {
        DoctorCheck check = DoctorDiagnostics.Renderers([]);

        await Assert.That(check.Status).IsEqualTo(DoctorStatus.Fail);
        await Assert.That(check.Hint ?? string.Empty).Contains("HARBOR_TUI");
    }

    [Test]
    public async Task Plugins_FailedInventoryEntries_Warn()
    {
        var state = new DoctorPluginState(InventoryPresent: true, Loaded: 2, Failed: 1);

        DoctorCheck check = DoctorDiagnostics.Plugins([], state, optionalHostAvailable: true);

        await Assert.That(check.Status).IsEqualTo(DoctorStatus.Warn);
        await Assert.That(check.Detail).Contains("1 failed");
    }

    [Test]
    public async Task Plugins_SourcesWithoutInventory_Warn_AndNameTheCount()
    {
        DoctorCheck check = DoctorDiagnostics.Plugins(
            ["hello.cs", "tools.dll"], new DoctorPluginState(false, 0, 0), optionalHostAvailable: true);

        await Assert.That(check.Status).IsEqualTo(DoctorStatus.Warn);
        await Assert.That(check.Detail).Contains("2 plugin source(s)");
    }

    [Test]
    public async Task Plugins_SourcesWithoutInventory_NoHost_IsOkDisabled()
    {
        DoctorCheck check = DoctorDiagnostics.Plugins(
            ["hello.cs"], new DoctorPluginState(false, 0, 0), optionalHostAvailable: false);

        await Assert.That(check.Status).IsEqualTo(DoctorStatus.Ok);
        await Assert.That(check.Detail).IsEqualTo("Disabled (optional external MCP host)");
        await Assert.That(check.Hint).IsNull();
    }

    [Test]
    public async Task Config_Unreadable_Warns()
    {
        DoctorCheck check = DoctorDiagnostics.Config("/home/me/.harbor/config.json", true, "access denied");

        await Assert.That(check.Status).IsEqualTo(DoctorStatus.Warn);
        await Assert.That(check.Detail).Contains("access denied");
    }

    [Test]
    public async Task Build_ProducesEverySection_WithSubstituteEnvironment()
    {
        var inputs = new DoctorInputs(
            RuntimeVersion: "10.0.0",
            ConfigPath: "/home/me/.harbor/config.json",
            ConfigExists: false,
            ConfigProblem: null,
            StorageBackend: "jsonl",
            StoragePath: "/home/me/.harbor",
            Renderers: ["ansi", "cellforge", "plain"],
            Credentials: [new("kilocode", "KILO_API_KEY", null)],
            PluginSources: [],
            Plugins: new DoctorPluginState(false, 0, 0),
            HarborHomePath: "/home/me/.harbor",
            HarborHomeFromEnvironment: true,
            Daemon: new DoctorDaemonInfo(false, Endpoint: "/tmp/harbor-ipc.sock"),
            Providers: new DoctorProvidersInfo(11, 11),
            Systemd: new DoctorSystemdInfo(false, false, Problem: "systemd --user not available; skipped"),
            PluginHostAvailable: true);
        var env = new DoctorEnvironment(
            static _ => null,
            static _ => (true, "writable: /home/me/.harbor"));

        IReadOnlyList<DoctorCheck> checks = DoctorDiagnostics.Build(inputs, env);

        await Assert.That(checks.Count).IsEqualTo(12);
        await Assert.That(checks.Select(static check => check.Name)).IsEquivalentTo(
            ["SDK/runtime", "Config", "Daemon", "Daemon RSS", "API keys", "HARBOR_HOME",
             "Trace", "Storage", "Providers", "Renderers", "Plugins", "systemd"]);
        await Assert.That(checks.Single(static check => check.Name == "API keys").Status)
            .IsEqualTo(DoctorStatus.Warn);
        await Assert.That(checks.Single(static check => check.Name == "Daemon").Status)
            .IsEqualTo(DoctorStatus.Ok);
        await Assert.That(checks.Single(static check => check.Name == "systemd").Status)
            .IsEqualTo(DoctorStatus.Ok);
        await Assert.That(checks.Count(static check => check.Status == DoctorStatus.Fail)).IsEqualTo(0);
    }

    [Test]
    public async Task Daemon_Running_ReportsPidUptimeEndpointVersionAndResources()
    {
        var daemon = new DoctorDaemonInfo(
            true, Pid: 4242, Uptime: TimeSpan.FromSeconds(12.5), Endpoint: "/tmp/harbor-ipc.sock",
            RssBytes: 95_420L * 1024, Threads: 15,
            DaemonVersion: "0.4.6", RunningVersion: "0.4.6", SameExecutable: true);

        DoctorCheck check = DoctorDiagnostics.Daemon(daemon);
        DoctorCheck resources = DoctorDiagnostics.DaemonResources(daemon);

        await Assert.That(check.Status).IsEqualTo(DoctorStatus.Ok);
        await Assert.That(check.Detail).Contains("pid=4242");
        await Assert.That(check.Detail).Contains("uptime=12.5s");
        await Assert.That(check.Detail).Contains("endpoint=/tmp/harbor-ipc.sock");
        await Assert.That(check.Detail).Contains("binary=0.4.6");
        await Assert.That(check.Detail).Contains("daemon=0.4.6");
        await Assert.That(check.Detail).Contains("same_binary=yes");
        await Assert.That(resources.Status).IsEqualTo(DoctorStatus.Ok);
        await Assert.That(resources.Detail).Contains("93.2 MiB");
        await Assert.That(resources.Detail).Contains("threads=15");
    }

    [Test]
    public async Task Daemon_Stopped_ReportsNotRunningAndSkipsResources()
    {
        var daemon = new DoctorDaemonInfo(false, Endpoint: "/tmp/harbor-ipc.sock");

        DoctorCheck check = DoctorDiagnostics.Daemon(daemon);
        DoctorCheck resources = DoctorDiagnostics.DaemonResources(daemon);

        await Assert.That(check.Status).IsEqualTo(DoctorStatus.Ok);
        await Assert.That(check.Detail).Contains("not running");
        await Assert.That(check.Detail).Contains("endpoint=/tmp/harbor-ipc.sock");
        await Assert.That(resources.Status).IsEqualTo(DoctorStatus.Ok);
        await Assert.That(resources.Detail).IsEqualTo("not running");
    }

    [Test]
    public async Task Daemon_VersionOrBinaryMismatch_Warns()
    {
        var versionMismatch = new DoctorDaemonInfo(
            true, Pid: 1, Endpoint: "/tmp/harbor-ipc.sock",
            DaemonVersion: "0.4.5", RunningVersion: "0.4.6", SameExecutable: true);
        DoctorCheck mismatch = DoctorDiagnostics.Daemon(versionMismatch);

        await Assert.That(mismatch.Status).IsEqualTo(DoctorStatus.Warn);
        await Assert.That(mismatch.Detail).Contains("daemon=0.4.5");
        await Assert.That(mismatch.Detail).Contains("binary=0.4.6");
        await Assert.That(mismatch.Hint ?? string.Empty).Contains("Restart");

        var binaryMismatch = new DoctorDaemonInfo(
            true, Pid: 2, Endpoint: "/tmp/harbor-ipc.sock",
            RunningVersion: "0.4.6", SameExecutable: false);
        DoctorCheck otherBinary = DoctorDiagnostics.Daemon(binaryMismatch);

        await Assert.That(otherBinary.Status).IsEqualTo(DoctorStatus.Warn);
        await Assert.That(otherBinary.Detail).Contains("same_binary=no");
        await Assert.That(otherBinary.Detail).Contains("daemon_version=not-queryable-over-ipc");
    }

    [Test]
    public async Task Daemon_StalePidProblem_Warns()
    {
        DoctorCheck check = DoctorDiagnostics.Daemon(
            new DoctorDaemonInfo(false, Problem: "stale daemon PID 99 in /tmp/daemon.pid"));

        await Assert.That(check.Status).IsEqualTo(DoctorStatus.Warn);
        await Assert.That(check.Detail).Contains("stale daemon PID 99");
    }

    [Test]
    public async Task HarborHome_UnwritableFails_AndWritableReportsItsSource()
    {
        DoctorCheck denied = DoctorDiagnostics.HarborHome(
            "/home/me/.harbor", fromEnvironment: true, static _ => (false, "permission denied"));
        await Assert.That(denied.Status).IsEqualTo(DoctorStatus.Fail);
        await Assert.That(denied.Detail).Contains("HARBOR_HOME override");
        await Assert.That(denied.Hint ?? string.Empty).Contains("HARBOR_HOME");

        DoctorCheck ok = DoctorDiagnostics.HarborHome(
            "/home/me/.harbor", fromEnvironment: false, static path => (true, $"writable: {path}"));
        await Assert.That(ok.Status).IsEqualTo(DoctorStatus.Ok);
        await Assert.That(ok.Detail).Contains("default");
    }

    [Test]
    public async Task Trace_UnwritableFails_AndWritableIsOk()
    {
        DoctorCheck denied = DoctorDiagnostics.Trace(
            "/home/me/.harbor/traces", static _ => (false, "permission denied"));
        await Assert.That(denied.Status).IsEqualTo(DoctorStatus.Fail);
        await Assert.That(denied.Detail).Contains("/home/me/.harbor/traces");
        await Assert.That(denied.Detail).Contains("permission denied");
        await Assert.That(denied.Hint ?? string.Empty).Contains("HARBOR_DEBUG");

        DoctorCheck ok = DoctorDiagnostics.Trace(
            "/home/me/.harbor/traces", static _ => (true, "writable"));
        await Assert.That(ok.Status).IsEqualTo(DoctorStatus.Ok);
        await Assert.That(ok.Detail).Contains("writable: /home/me/.harbor/traces");
    }

    [Test]
    public async Task ApiKeys_ConfigKeyWithoutEnv_IsOkAndDoesNotLeakValue()
    {
        const string secret = "sk-config-do-not-print";
        DoctorCredential[] credentials = [new("openai", "OPENAI_API_KEY", null, ConfiguredInConfig: true)];

        DoctorCheck check = DoctorDiagnostics.ApiKeys(credentials, static _ => null);

        await Assert.That(check.Status).IsEqualTo(DoctorStatus.Ok);
        await Assert.That(check.Detail).Contains("openai");
        await Assert.That(check.Detail).DoesNotContain(secret);
        await Assert.That(check.Detail).DoesNotContain("OPENAI_API_KEY");
    }

    [Test]
    public async Task Providers_LoadedCountReported_AndZeroWarns()
    {
        DoctorCheck ok = DoctorDiagnostics.Providers(new DoctorProvidersInfo(11, 11));
        await Assert.That(ok.Status).IsEqualTo(DoctorStatus.Ok);
        await Assert.That(ok.Detail).Contains("loaded=11 provider config(s)");
        await Assert.That(ok.Detail).Contains("11 JSON file(s) discovered");

        DoctorCheck none = DoctorDiagnostics.Providers(new DoctorProvidersInfo(0, 0));
        await Assert.That(none.Status).IsEqualTo(DoctorStatus.Warn);
        await Assert.That(none.Detail).Contains("no provider JSON configs loaded");
    }

    [Test]
    public async Task ConfigRead_InvalidJsonReportsProblem_AndValidFileReadsKeyNamesOnly()
    {
        string directory = Path.Combine(Path.GetTempPath(), "harbor-doctor-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string badPath = Path.Combine(directory, "bad.json");
            await File.WriteAllTextAsync(badPath, "{ not json");
            DoctorRunner.DoctorConfigRead bad = DoctorRunner.ReadConfig(badPath);
            await Assert.That(bad.Exists).IsTrue();
            await Assert.That(bad.Problem).IsNotNull();
            await Assert.That(bad.Problem ?? string.Empty).Contains("invalid JSON");
            await Assert.That(bad.ApiKeyProviders.Count).IsEqualTo(0);

            string goodPath = Path.Combine(directory, "good.json");
            await File.WriteAllTextAsync(goodPath,
                "{\"apiKeys\":{\"openai\":\"sk-planted-secret\",\"empty\":\"\"}}");
            DoctorRunner.DoctorConfigRead good = DoctorRunner.ReadConfig(goodPath);
            await Assert.That(good.Exists).IsTrue();
            await Assert.That(good.Problem).IsNull();
            await Assert.That(good.ApiKeyProviders).IsEquivalentTo(["openai"]);
            await Assert.That(string.Join(',', good.ApiKeyProviders)).DoesNotContain("sk-planted-secret");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Test]
    public async Task Systemd_AbsentAndMissingUnit_AreOkNotes()
    {
        DoctorCheck absent = DoctorDiagnostics.Systemd(
            new DoctorSystemdInfo(false, false, Problem: "systemd --user not available; skipped"));
        await Assert.That(absent.Status).IsEqualTo(DoctorStatus.Ok);
        await Assert.That(absent.Detail).Contains("systemd --user not available");

        DoctorCheck missingUnit = DoctorDiagnostics.Systemd(
            new DoctorSystemdInfo(true, false, Problem: "harbor.service unit not installed; skipped"));
        await Assert.That(missingUnit.Status).IsEqualTo(DoctorStatus.Ok);
        await Assert.That(missingUnit.Detail).Contains("unit not installed");
    }

    [Test]
    public async Task Systemd_UnitActiveOk_InactiveOrProblemWarns()
    {
        DoctorCheck active = DoctorDiagnostics.Systemd(new DoctorSystemdInfo(true, true, "active"));
        await Assert.That(active.Status).IsEqualTo(DoctorStatus.Ok);
        await Assert.That(active.Detail).Contains("harbor.service active");

        DoctorCheck inactive = DoctorDiagnostics.Systemd(new DoctorSystemdInfo(true, true, "inactive"));
        await Assert.That(inactive.Status).IsEqualTo(DoctorStatus.Warn);
        await Assert.That(inactive.Detail).Contains("harbor.service inactive");

        DoctorCheck problem = DoctorDiagnostics.Systemd(
            new DoctorSystemdInfo(true, true, "active", Problem: "timed out"));
        await Assert.That(problem.Status).IsEqualTo(DoctorStatus.Warn);
        await Assert.That(problem.Detail).Contains("timed out");
    }
}

/// <summary>
///     Live daemon probe: the IPC Connect handshake must report the serving
///     process PID/version and CollectDaemonAsync must prefer it over a stale or
///     missing PID file.
/// </summary>
[NotInParallel]
public class DoctorIpcProbeTests
{
    private static async Task<(Harbor.Ipc.HarborIpcServer Server, string Pipe)> StartServerAsync()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<Harbor.Abstractions.Sessions.ISessionStore, Harbor.Storage.Memory.MemorySessionStore>();
        services.AddSingleton<Harbor.Abstractions.Events.IEventBus>(
            new Harbor.Registries.Events.InMemoryEventBus());
        services.AddSingleton<Harbor.Abstractions.Agents.IAgentRegistry>(
            new Harbor.TestKit.FakeAgentRegistry());
        services.AddSingleton<Harbor.Abstractions.Tools.IToolRegistry>(
            new Harbor.TestKit.FakeToolRegistry());
        services.AddSingleton<Harbor.Abstractions.Providers.IProviderRegistry>(
            new Harbor.TestKit.FakeProviderRegistry(new Harbor.TestKit.ScriptedLlmClient()));
        services.AddSingleton<Harbor.Abstractions.Agents.IAgent>(new Harbor.TestKit.FakeAgent());
        IServiceProvider provider = services.BuildServiceProvider();
        string pipe = "doctor-probe-" + Guid.NewGuid().ToString("N")[..8];
        var server = new Harbor.Ipc.HarborIpcServer(
            provider, pipe, provider.GetService<ILoggerFactory>());
        await server.StartAsync();
        return (server, pipe);
    }

    [Test]
    public async Task ProbeDaemon_LiveIpcServer_ReportsPidVersionAndStartTime()
    {
        (Harbor.Ipc.HarborIpcServer server, string pipe) = await StartServerAsync();
        try
        {
            DoctorDaemonProbe probe = await DoctorRunner.ProbeDaemonAsync(pipe, TimeSpan.FromSeconds(3));

            await Assert.That(probe.Reachable).IsTrue();
            await Assert.That(probe.Pid).IsEqualTo(Environment.ProcessId);
            await Assert.That(probe.DaemonVersion)
                .IsEqualTo(typeof(DoctorRunner).Assembly.GetName().Version!.ToString());
            await Assert.That(probe.StartedUnixMs).IsNotNull();
        }
        finally
        {
            await server.StopAsync();
        }
    }

    [Test]
    public async Task CollectDaemon_LiveIpcServer_IgnoresInvalidPidFile_AndReportsRealProcess()
    {
        string harborDir = Path.Combine(Path.GetTempPath(), "harbor-doctor-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(harborDir);
        (Harbor.Ipc.HarborIpcServer server, string pipe) = await StartServerAsync();
        try
        {
            await File.WriteAllTextAsync(DaemonPidFile.PathFor(harborDir), "not-a-pid");

            DoctorDaemonInfo info = await DoctorRunner.CollectDaemonAsync(harborDir, pipe);

            await Assert.That(info.Running).IsTrue();
            await Assert.That(info.Pid).IsEqualTo(Environment.ProcessId);
            await Assert.That(info.DaemonVersion)
                .IsEqualTo(typeof(DoctorRunner).Assembly.GetName().Version!.ToString());
            await Assert.That(info.RssBytes).IsNotNull();
            await Assert.That(info.Problem).IsNull();
        }
        finally
        {
            await server.StopAsync();
            Directory.Delete(harborDir, recursive: true);
        }
    }

    [Test]
    public async Task CollectDaemon_NoListener_InvalidPidFile_ReportsProblemHonestly()
    {
        string harborDir = Path.Combine(Path.GetTempPath(), "harbor-doctor-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(harborDir);
        try
        {
            await File.WriteAllTextAsync(DaemonPidFile.PathFor(harborDir), "not-a-pid");
            string pipe = "doctor-absent-" + Guid.NewGuid().ToString("N")[..8];

            DoctorDaemonInfo info = await DoctorRunner.CollectDaemonAsync(harborDir, pipe);

            await Assert.That(info.Running).IsFalse();
            await Assert.That(info.Problem).Contains("invalid PID file");
        }
        finally
        {
            Directory.Delete(harborDir, recursive: true);
        }
    }

    [Test]
    public async Task DaemonPidFile_WritesReadsAndDeletesOnlyOwnedPid()
    {
        string harborDir = Path.Combine(Path.GetTempPath(), "harbor-pid-" + Guid.NewGuid().ToString("N"));
        try
        {
            await Assert.That(DaemonPidFile.TryWrite(harborDir)).IsTrue();
            (bool exists, int? pid, string? problem) = DaemonPidFile.Read(harborDir);
            await Assert.That(exists).IsTrue();
            await Assert.That(pid).IsEqualTo(Environment.ProcessId);
            await Assert.That(problem).IsNull();

            await File.WriteAllTextAsync(DaemonPidFile.PathFor(harborDir), "424242");
            DaemonPidFile.TryDeleteOwned(harborDir);
            await Assert.That(File.Exists(DaemonPidFile.PathFor(harborDir))).IsTrue()
                .Because("a PID file owned by another process must not be deleted");

            await File.WriteAllTextAsync(
                DaemonPidFile.PathFor(harborDir),
                Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
            DaemonPidFile.TryDeleteOwned(harborDir);
            await Assert.That(File.Exists(DaemonPidFile.PathFor(harborDir))).IsFalse();
        }
        finally
        {
            if (Directory.Exists(harborDir)) Directory.Delete(harborDir, recursive: true);
        }
    }
}

/// <summary>The verb itself is wired through the single ConsoleAppFramework builder.</summary>
[NotInParallel]
public class DoctorVerbTests : CafVerbTestBase
{
    [Test]
    public async Task Doctor_Help_ExitsZeroWithUsage() =>
        await AssertHelpExitsZeroWithUsage("doctor");

    [Test]
    public async Task Doctor_Bare_PrintsTheReport()
    {
        var (_, output, _) = await RunCafAsync("doctor", []);

        await Assert.That(output).Contains("Harbor doctor");
        await Assert.That(output).Contains("API keys");
        await Assert.That(output).Contains("Summary:");
    }
}
