using System.Globalization;
using System.Text;
using Harbor.Logging;

namespace Harbor.App.Cli.Commands;

/// <summary>Health level of one installation check.</summary>
internal enum DoctorStatus
{
    /// <summary>The check found a healthy installation.</summary>
    Ok,

    /// <summary>The installation works but a setting is missing or degraded.</summary>
    Warn,

    /// <summary>The installation cannot work until the finding is fixed.</summary>
    Fail,
}

/// <summary>One row of the doctor report.</summary>
/// <param name="Name">Short check name printed in the table.</param>
/// <param name="Status">The finding.</param>
/// <param name="Detail">What was observed, including any missing environment variable name.</param>
/// <param name="Hint">An actionable next step, or <see langword="null"/> when none is needed.</param>
internal sealed record DoctorCheck(string Name, DoctorStatus Status, string Detail, string? Hint = null);

/// <summary>One provider's credential requirement, projected from its preset.</summary>
/// <param name="ProviderId">The provider that needs the key.</param>
/// <param name="EnvVarName">The environment variable that carries it.</param>
/// <param name="SetupHint">The provider's own setup hint, when it declares one.</param>
/// <param name="ConfiguredInConfig">Whether the provider key is already present in config.json.</param>
internal sealed record DoctorCredential(string ProviderId, string EnvVarName, string? SetupHint, bool ConfiguredInConfig = false);

/// <summary>Result of probing the live IPC endpoint with the ConnectRequest handshake.</summary>
internal sealed record DoctorDaemonProbe(
    bool Reachable,
    int? Pid,
    string? DaemonVersion,
    long? StartedUnixMs,
    string? Problem);

/// <summary>Observed daemon state from the PID/socket seam, with no secrets or payloads.</summary>
internal sealed record DoctorDaemonInfo(
    bool Running,
    int? Pid = null,
    TimeSpan? Uptime = null,
    string Endpoint = "",
    long? RssBytes = null,
    int? Threads = null,
    string? DaemonVersion = null,
    string? RunningVersion = null,
    bool? SameExecutable = null,
    string? Problem = null);

/// <summary>Loaded provider JSON count and any discovery problem.</summary>
internal sealed record DoctorProvidersInfo(int LoadedCount, int ConfigFiles = 0, string? Problem = null);

/// <summary>Observed <c>systemd --user</c> availability and unit state.</summary>
internal sealed record DoctorSystemdInfo(bool Available, bool UnitExists, string? ActiveState = null, string? Problem = null);

/// <summary>The live plugin state the doctor reads from the published inventory.</summary>
/// <param name="InventoryPresent">Whether the plugin host published an inventory at all.</param>
/// <param name="Loaded">Entries that are not in the failed phase.</param>
/// <param name="Failed">Entries in the failed phase.</param>
/// <param name="Problem">A read/parse problem, when the inventory could not be trusted.</param>
internal sealed record DoctorPluginState(
    bool InventoryPresent,
    int Loaded,
    int Failed,
    string? Problem = null);

/// <summary>The two ambient operations the doctor needs, as functions.</summary>
/// <remarks>
///     Deliberately not an interface: the seam graph indexes every <c>I</c>-prefixed
///     interface it sees, and a CLI-local probe helper is not an extension seam.
///     Delegates keep the finding logic pure and the substitute-environment test
///     small while leaving the graph untouched.
/// </remarks>
/// <param name="ReadEnv">Reads an environment variable by name.</param>
/// <param name="ProbeDirectory">Checks whether a directory is usable; returns a human-readable detail.</param>
internal sealed record DoctorEnvironment(
    Func<string, string?> ReadEnv,
    Func<string, (bool Ok, string Detail)> ProbeDirectory);

/// <summary>The facts a doctor run collects before it judges them.</summary>
internal sealed record DoctorInputs(
    string RuntimeVersion,
    string ConfigPath,
    bool ConfigExists,
    string? ConfigProblem,
    string StorageBackend,
    string StoragePath,
    IReadOnlyList<string> Renderers,
    IReadOnlyList<DoctorCredential> Credentials,
    IReadOnlyList<string> PluginSources,
    DoctorPluginState Plugins,
    string? HarborHomePath = null,
    bool HarborHomeFromEnvironment = false,
    DoctorDaemonInfo? Daemon = null,
    DoctorProvidersInfo? Providers = null,
    DoctorSystemdInfo? Systemd = null,
    bool PluginHostAvailable = false);

/// <summary>
///     Pure finding logic for <c>harbor doctor</c>: every check is a function of
///     the collected facts and the injected environment, so a missing key can be
///     tested against a substitute environment without a real provider or a
///     real filesystem write.
/// </summary>
internal static class DoctorDiagnostics
{
    /// <summary>Build the full report, in the order the checks are printed.</summary>
    internal static IReadOnlyList<DoctorCheck> Build(DoctorInputs inputs, DoctorEnvironment env)
    {
        DoctorDaemonInfo daemon = inputs.Daemon ?? new DoctorDaemonInfo(Running: false);
        DoctorProvidersInfo providers = inputs.Providers ?? new DoctorProvidersInfo(LoadedCount: 0);
        DoctorSystemdInfo systemd = inputs.Systemd ?? new DoctorSystemdInfo(
            Available: false, UnitExists: false, Problem: "systemd not checked");
        string homePath = inputs.HarborHomePath ?? inputs.StoragePath;
        string tracesPath = Path.Combine(homePath, TraceRecorder.TracesDirectoryName);
        return
        [
            Runtime(inputs.RuntimeVersion),
            Config(inputs.ConfigPath, inputs.ConfigExists, inputs.ConfigProblem),
            Daemon(daemon),
            DaemonResources(daemon),
            ApiKeys(inputs.Credentials, env.ReadEnv),
            HarborHome(homePath, inputs.HarborHomeFromEnvironment, env.ProbeDirectory),
            Trace(tracesPath, env.ProbeDirectory),
            Storage(inputs.StorageBackend, inputs.StoragePath, env.ProbeDirectory),
            Providers(providers),
            Renderers(inputs.Renderers),
            Plugins(inputs.PluginSources, inputs.Plugins, inputs.PluginHostAvailable),
            Systemd(systemd),
        ];
    }

    /// <summary>Report daemon PID, uptime, IPC endpoint and observable version/binary agreement.</summary>
    internal static DoctorCheck Daemon(DoctorDaemonInfo info)
    {
        if (info.Problem is not null)
        {
            return new DoctorCheck(
                "Daemon", DoctorStatus.Warn, info.Problem,
                "Remove the stale PID file or restart the daemon with `harbor daemon start`.");
        }

        string endpoint = string.IsNullOrEmpty(info.Endpoint) ? "n/a" : info.Endpoint;
        if (!info.Running)
        {
            return new DoctorCheck(
                "Daemon", DoctorStatus.Ok,
                $"not running (in-process mode); endpoint={endpoint}");
        }

        string pid = info.Pid?.ToString(CultureInfo.InvariantCulture) ?? "n/a";
        string uptime = info.Uptime is { } duration
            ? duration.TotalSeconds.ToString("F1", CultureInfo.InvariantCulture) + "s"
            : "n/a";
        string binary = info.RunningVersion ?? "unknown";
        var detail = new StringBuilder();
        detail.Append("pid=").Append(pid)
            .Append(" uptime=").Append(uptime)
            .Append(" endpoint=").Append(endpoint)
            .Append(" binary=").Append(binary);
        if (info.DaemonVersion is not null)
        {
            detail.Append(" daemon=").Append(info.DaemonVersion);
        }
        else
        {
            detail.Append(" daemon_version=not-queryable-over-ipc");
        }
        if (info.SameExecutable is { } same)
        {
            detail.Append(" same_binary=").Append(same ? "yes" : "no");
        }

        bool versionMismatch = info.DaemonVersion is not null
            && info.RunningVersion is not null
            && !string.Equals(info.DaemonVersion, info.RunningVersion, StringComparison.Ordinal);
        bool binaryMismatch = info.SameExecutable == false;
        return versionMismatch || binaryMismatch
            ? new DoctorCheck(
                "Daemon", DoctorStatus.Warn, detail.ToString(),
                "Restart the daemon so it runs the same Harbor binary and version.")
            : new DoctorCheck("Daemon", DoctorStatus.Ok, detail.ToString());
    }

    /// <summary>Report the running daemon's resident memory and thread count.</summary>
    internal static DoctorCheck DaemonResources(DoctorDaemonInfo info)
    {
        if (!info.Running)
        {
            return new DoctorCheck("Daemon RSS", DoctorStatus.Ok, "not running");
        }

        if (info.RssBytes is null && info.Threads is null)
        {
            return new DoctorCheck("Daemon RSS", DoctorStatus.Ok, "n/a (daemon metrics unavailable)");
        }

        string rss = info.RssBytes is { } bytes
            ? (bytes / (1024.0 * 1024.0)).ToString("F1", CultureInfo.InvariantCulture)
                + " MiB (" + bytes.ToString(CultureInfo.InvariantCulture) + " bytes)"
            : "n/a";
        string threads = info.Threads?.ToString(CultureInfo.InvariantCulture) ?? "n/a";
        return new DoctorCheck("Daemon RSS", DoctorStatus.Ok, $"rss={rss}; threads={threads}");
    }

    /// <summary>Report the Harbor home path and its writability.</summary>
    internal static DoctorCheck HarborHome(
        string path, bool fromEnvironment, Func<string, (bool Ok, string Detail)> probe)
    {
        (bool ok, string detail) = probe(path);
        string source = fromEnvironment ? "HARBOR_HOME override" : "default";
        return ok
            ? new DoctorCheck("HARBOR_HOME", DoctorStatus.Ok, $"{path} ({source}); {detail}")
            : new DoctorCheck(
                "HARBOR_HOME", DoctorStatus.Fail, $"{path} ({source}); {detail}",
                "Fix access to the Harbor home directory, or point HARBOR_HOME at a writable path.");
    }

    /// <summary>Report whether the traces directory can accept debug trace records.</summary>
    internal static DoctorCheck Trace(string tracesPath, Func<string, (bool Ok, string Detail)> probe)
    {
        (bool ok, string detail) = probe(tracesPath);
        return ok
            ? new DoctorCheck("Trace", DoctorStatus.Ok, $"writable: {tracesPath}")
            : new DoctorCheck(
                "Trace", DoctorStatus.Fail, $"not writable: {tracesPath} ({detail})",
                "Fix permissions on the traces directory so HARBOR_DEBUG=1 can record traces.");
    }

    /// <summary>Report how many provider JSON configs loaded from the discovered providers directories.</summary>
    internal static DoctorCheck Providers(DoctorProvidersInfo info)
    {
        if (info.Problem is not null)
        {
            return new DoctorCheck(
                "Providers", DoctorStatus.Warn, $"provider discovery problem: {info.Problem}",
                "Fix unreadable or malformed providers/*.json files beside the binary or in ~/.harbor/providers.");
        }

        if (info.LoadedCount <= 0)
        {
            return new DoctorCheck(
                "Providers", DoctorStatus.Warn, "no provider JSON configs loaded",
                "Check that providers/*.json ships beside the binary or inside the single-file build.");
        }

        string files = info.ConfigFiles > 0
            ? $"; {info.ConfigFiles.ToString(CultureInfo.InvariantCulture)} JSON file(s) discovered"
            : string.Empty;
        return new DoctorCheck(
            "Providers", DoctorStatus.Ok,
            $"loaded={info.LoadedCount.ToString(CultureInfo.InvariantCulture)} provider config(s){files}");
    }

    /// <summary>Report the optional user systemd unit state; absent systemd or unit is an OK note.</summary>
    internal static DoctorCheck Systemd(DoctorSystemdInfo info)
    {
        if (!info.Available)
        {
            return new DoctorCheck(
                "systemd", DoctorStatus.Ok,
                info.Problem ?? "systemd --user not available; skipped");
        }

        if (!info.UnitExists)
        {
            return new DoctorCheck(
                "systemd", DoctorStatus.Ok,
                info.Problem ?? "harbor.service unit not installed; skipped");
        }

        if (info.Problem is not null)
        {
            return new DoctorCheck(
                "systemd", DoctorStatus.Warn, $"harbor.service: {info.Problem}",
                "Run `systemctl --user status harbor.service` for the unit state.");
        }

        string state = info.ActiveState ?? "unknown";
        return string.Equals(state, "active", StringComparison.OrdinalIgnoreCase)
            ? new DoctorCheck("systemd", DoctorStatus.Ok, $"harbor.service {state}")
            : new DoctorCheck(
                "systemd", DoctorStatus.Warn, $"harbor.service {state}",
                "Run `systemctl --user start harbor.service` if you expect the daemon to be running.");
    }

    /// <summary>The running .NET version. Informational: there is nothing to fix here.</summary>
    internal static DoctorCheck Runtime(string version) =>
        new("SDK/runtime", DoctorStatus.Ok, $".NET {version} (the runtime Harbor is running on)");

    /// <summary>A missing config file is fine (defaults are used); an unreadable one is not.</summary>
    internal static DoctorCheck Config(string path, bool exists, string? problem)
    {
        if (problem is not null)
        {
            return new DoctorCheck(
                "Config", DoctorStatus.Warn, $"invalid: {path} ({problem})",
                "Fix or remove the file at that path so Harbor can fall back to its defaults.");
        }

        return new DoctorCheck(
            "Config", DoctorStatus.Ok,
            exists ? $"valid: {path}" : $"no config file, defaults in use: {path}");
    }

    /// <summary>
    ///     Check the environment variables the installed provider presets require.
    ///     A missing key is a WARN, never a FAIL: Harbor still runs with local or
    ///     already-authenticated providers. The missing variable's NAME is part of
    ///     both the detail and the hint so the user can act on it directly.
    /// </summary>
    internal static DoctorCheck ApiKeys(
        IReadOnlyList<DoctorCredential> credentials,
        Func<string, string?> readEnv)
    {
        var missing = new List<string>();
        var configured = new List<string>();
        int withKey = 0;
        foreach (DoctorCredential credential in credentials)
        {
            if (string.IsNullOrWhiteSpace(credential.EnvVarName)) continue;
            withKey++;
            bool hasKey = credential.ConfiguredInConfig
                || !string.IsNullOrWhiteSpace(readEnv(credential.EnvVarName))
                || HasConventionalEnvKey(credential, readEnv);
            if (hasKey) configured.Add(credential.ProviderId);
            else missing.Add(credential.EnvVarName);
        }

        if (withKey == 0)
        {
            return new DoctorCheck("API keys", DoctorStatus.Ok, "no key-based providers configured");
        }

        if (missing.Count == 0)
        {
            return new DoctorCheck(
                "API keys", DoctorStatus.Ok,
                $"{withKey} provider key(s) configured: {string.Join(", ", configured)}");
        }

        string presence = configured.Count == 0
            ? $"0/{withKey} provider key(s) set"
            : $"{configured.Count}/{withKey} provider key(s) set ({string.Join(", ", configured.Select(static id => id + "=yes"))})";
        var hint = new StringBuilder("Set ");
        hint.Append(string.Join(", ", missing));
        hint.Append(" (for example with `harbor auth set <provider>`), or use a local provider such as ollama.");
        return new DoctorCheck(
            "API keys", DoctorStatus.Warn,
            $"missing: {string.Join(", ", missing)}; {presence}",
            hint.ToString());
    }

    private static bool HasConventionalEnvKey(DoctorCredential credential, Func<string, string?> readEnv)
    {
        string conventional = credential.ProviderId.ToUpperInvariant().Replace('-', '_') + "_API_KEY";
        return !string.Equals(conventional, credential.EnvVarName, StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(readEnv(conventional));
    }

    /// <summary>The configured storage backend must be usable, unless it holds nothing on disk.</summary>
    internal static DoctorCheck Storage(
        string backend,
        string path,
        Func<string, (bool Ok, string Detail)> probe)
    {
        if (string.Equals(backend, "memory", StringComparison.OrdinalIgnoreCase))
        {
            return new DoctorCheck("Storage", DoctorStatus.Ok, "backend=memory (no disk access needed)");
        }

        (bool ok, string detail) = probe(path);
        return ok
            ? new DoctorCheck("Storage", DoctorStatus.Ok, $"backend={backend}; {detail}")
            : new DoctorCheck(
                "Storage", DoctorStatus.Fail, $"backend={backend}; {detail}",
                $"Fix access to {path}, or select another backend with HARBOR_STORAGE.");
    }

    /// <summary>At least one renderer must be compiled in, or Harbor cannot paint a session.</summary>
    internal static DoctorCheck Renderers(IReadOnlyList<string> renderers) =>
        renderers.Count == 0
            ? new DoctorCheck(
                "Renderers", DoctorStatus.Fail, "no TUI renderer is registered",
                "Rebuild Harbor with a renderer, or set HARBOR_TUI=plain.")
            : new DoctorCheck("Renderers", DoctorStatus.Ok, string.Join(", ", renderers));

    /// <summary>
    ///     Report what the plugin host actually published, and call out the two
    ///     honest gap cases: sources present without an inventory, and an inventory
    ///     that could not be read. The external JIT MCP host is optional: when it
    ///     is not installed the plugin stack is simply disabled, not a warning.
    /// </summary>
    internal static DoctorCheck Plugins(
        IReadOnlyList<string> sources,
        DoctorPluginState state,
        bool optionalHostAvailable)
    {
        if (!optionalHostAvailable)
        {
            return new DoctorCheck(
                "Plugins", DoctorStatus.Ok, "Disabled (optional external MCP host)");
        }

        if (state.Problem is not null)
        {
            return new DoctorCheck(
                "Plugins", DoctorStatus.Warn, $"inventory unreadable: {state.Problem}",
                "Run `harbor plugin inventory` and check the plugin root permissions.");
        }

        if (!state.InventoryPresent)
        {
            return sources.Count == 0
                ? new DoctorCheck("Plugins", DoctorStatus.Ok, "none installed")
                : new DoctorCheck(
                    "Plugins", DoctorStatus.Warn, $"{sources.Count} plugin source(s) found, no live inventory",
                    "The plugin host has not published an inventory yet; restart Harbor, then run `harbor plugin inventory`.");
        }

        if (state.Failed > 0)
        {
            return new DoctorCheck(
                "Plugins", DoctorStatus.Warn, $"{state.Loaded} loaded, {state.Failed} failed",
                "Run `harbor plugin inventory` for the per-plugin failure reasons.");
        }

        return new DoctorCheck("Plugins", DoctorStatus.Ok, $"{state.Loaded} loaded");
    }
}
