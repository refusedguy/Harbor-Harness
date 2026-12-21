using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using ConsoleAppFramework;
using Harbor.Abstractions.Filesystem;
using Harbor.Application.Configuration;
using Harbor.Hosting;
using Harbor.Plugins.Hosting;
#if HARBOR_WITH_DAEMON
using Harbor.Ipc.Client;
using Harbor.Ipc.Protocol;
using Harbor.Ipc.Transport;
using Microsoft.Extensions.Logging.Abstractions;
#endif

namespace Harbor.App.Cli.Commands;

/// <summary>CAF handler for the <c>doctor</c> verb (see <see cref="CafPilotVerbs"/>).</summary>
internal static class CafDoctorCommands
{
    /// <summary>Check the Harbor installation and print an OK/WARN/FAIL report.</summary>
    public static async Task<int> Doctor() => await DoctorRunner.RunAsync().ConfigureAwait(false);
}

/// <summary>
///     Collects the live installation facts and prints the <c>harbor doctor</c>
///     report. All facts come from the product's own declarations (provider
///     presets, renderer registry, plugin inventory) rather than a second
///     hand-maintained list, so the report cannot describe a different
///     installation from the one that is running.
/// </summary>
internal static class DoctorRunner
{
    private static readonly TimeSpan DaemonProbeTimeout = TimeSpan.FromSeconds(1.5);

    /// <summary>Run the checks, print the table, and fail only on a hard failure.</summary>
    /// <returns>0 when nothing failed, 1 when at least one check failed.</returns>
    internal static async Task<int> RunAsync(CancellationToken ct = default)
    {
        DoctorInputs inputs = await CollectAsync(ct).ConfigureAwait(false);
        var env = new DoctorEnvironment(
            static name => Environment.GetEnvironmentVariable(name),
            ProbeDirectory);

        IReadOnlyList<DoctorCheck> checks = DoctorDiagnostics.Build(inputs, env);
        Print(checks);
        return checks.Any(static check => check.Status == DoctorStatus.Fail) ? 1 : 0;
    }

    /// <summary>Read the real surroundings into the pure input record.</summary>
    internal static async Task<DoctorInputs> CollectAsync(CancellationToken ct = default)
    {
        string harborDir = HarborPaths.GetHarborHome();
        bool fromEnvironment = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(HarborPaths.HarborHomeVariable));
        string configPath = JsonConfigStore.GetDefaultPath();
        DoctorConfigRead config = ReadConfig(configPath);
        var configuredKeys = new HashSet<string>(config.ApiKeyProviders, StringComparer.OrdinalIgnoreCase);

        string backend = Environment.GetEnvironmentVariable("HARBOR_STORAGE") ?? "jsonl";
        string[] renderers = TuiBackendRegistry.Build().Values
            .Select(static factory => factory.BackendId)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(static id => id, StringComparer.Ordinal)
            .ToArray();

        DoctorCredential[] credentials = ProviderPresets.All
            .Where(static preset => preset.RequiresApiKey && !string.IsNullOrWhiteSpace(preset.EnvVarName))
            .Select(preset => new DoctorCredential(
                preset.Id, preset.EnvVarName!, preset.SetupHint, configuredKeys.Contains(preset.Id)))
            .ToArray();

        string pluginDir = Path.Combine(harborDir, "plugins");
        IReadOnlyList<string> sources = ReadPluginSources(pluginDir);
        DoctorPluginState plugins = ReadPluginState(Path.Combine(pluginDir, PluginInventory.FileName));
        DoctorDaemonInfo daemon = await CollectDaemonAsync(harborDir, ct).ConfigureAwait(false);

        return new DoctorInputs(
            Environment.Version.ToString(),
            configPath,
            config.Exists,
            config.Problem,
            backend,
            harborDir,
            renderers,
            credentials,
            sources,
            plugins,
            HarborHomePath: harborDir,
            HarborHomeFromEnvironment: fromEnvironment,
            Daemon: daemon,
            Providers: CollectProviders(),
            Systemd: CollectSystemd(),
            PluginHostAvailable: PluginHostLocator.IsHostAvailable());
    }

    internal sealed record DoctorConfigRead(bool Exists, string? Problem, IReadOnlyList<string> ApiKeyProviders);

    internal static DoctorConfigRead ReadConfig(string path)
    {
        try
        {
            if (!File.Exists(path)) return new DoctorConfigRead(false, null, []);
            string text = File.ReadAllText(path);
            using JsonDocument document = JsonDocument.Parse(text);
            var keys = new List<string>();
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("apiKeys", out JsonElement apiKeys)
                && apiKeys.ValueKind == JsonValueKind.Object)
            {
                foreach (JsonProperty property in apiKeys.EnumerateObject())
                {
                    if (property.Value.ValueKind == JsonValueKind.String
                        && !string.IsNullOrWhiteSpace(property.Value.GetString()))
                    {
                        keys.Add(property.Name);
                    }
                }
            }

            return new DoctorConfigRead(true, null, keys);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new DoctorConfigRead(true, ex.Message, []);
        }
        catch (JsonException ex)
        {
            return new DoctorConfigRead(true, "invalid JSON: " + ex.Message, []);
        }
    }

    internal static Task<DoctorDaemonInfo> CollectDaemonAsync(string harborDir, CancellationToken ct = default)
    {
        string pipeName = Environment.GetEnvironmentVariable("HARBOR_IPC_PIPE") ?? "harbor-ipc";
        return CollectDaemonAsync(harborDir, pipeName, ct);
    }

    internal static async Task<DoctorDaemonInfo> CollectDaemonAsync(
        string harborDir, string pipeName, CancellationToken ct = default)
    {
        string endpoint = ResolveIpcEndpoint(pipeName);
        string runningVersion = typeof(DoctorRunner).Assembly.GetName().Version?.ToString() ?? "unknown";
        string pidPath = DaemonPidFile.PathFor(harborDir);
        (bool pidFileExists, int? filePid, string? fileProblem) = DaemonPidFile.Read(harborDir);
        DoctorDaemonProbe probe = await ProbeDaemonAsync(pipeName, DaemonProbeTimeout, ct).ConfigureAwait(false);

        if (probe.Reachable)
        {
            int? pid = probe.Pid ?? (filePid is int candidate && IsProcessAlive(candidate) ? candidate : null);
            ProcessMetrics metrics = pid is int livePid ? ReadProcessMetrics(livePid) : default;
            TimeSpan? uptime = metrics.Uptime;
            if (uptime is null && probe.StartedUnixMs is > 0)
            {
                long elapsedMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - probe.StartedUnixMs.Value;
                uptime = TimeSpan.FromMilliseconds(Math.Max(0, elapsedMs));
            }

            return new DoctorDaemonInfo(
                true, pid, uptime, endpoint,
                metrics.RssBytes, metrics.Threads,
                DaemonVersion: probe.DaemonVersion,
                RunningVersion: runningVersion,
                SameExecutable: metrics.SameExecutable);
        }

        if (fileProblem is not null)
        {
            return new DoctorDaemonInfo(
                false, Endpoint: endpoint, RunningVersion: runningVersion, Problem: fileProblem);
        }

        if (pidFileExists && filePid is int deadCandidate)
        {
            ProcessMetrics metrics = ReadProcessMetrics(deadCandidate);
            if (!metrics.Alive)
            {
                return new DoctorDaemonInfo(
                    false, deadCandidate, Endpoint: endpoint, RunningVersion: runningVersion,
                    Problem: $"stale daemon PID {deadCandidate} in {pidPath}");
            }

            if (metrics.SameExecutable == false)
            {
                return new DoctorDaemonInfo(
                    false, deadCandidate, Endpoint: endpoint, RunningVersion: runningVersion,
                    Problem: $"PID {deadCandidate} in {pidPath} is not Harbor");
            }

            return new DoctorDaemonInfo(
                false, deadCandidate, Endpoint: endpoint, RunningVersion: runningVersion,
                Problem: $"daemon PID {deadCandidate} is running but IPC endpoint {endpoint} did not answer");
        }

        if (probe.Problem is not null)
        {
            return new DoctorDaemonInfo(
                false, Endpoint: endpoint, RunningVersion: runningVersion, Problem: probe.Problem);
        }

        return new DoctorDaemonInfo(false, Endpoint: endpoint, RunningVersion: runningVersion);
    }

    /// <summary>Probe the live IPC endpoint with the standard ConnectRequest handshake.</summary>
    internal static async Task<DoctorDaemonProbe> ProbeDaemonAsync(
        string pipeName, TimeSpan timeout, CancellationToken ct = default)
    {
#if HARBOR_WITH_DAEMON
        string endpoint = ResolveIpcEndpoint(pipeName);
        if (!OperatingSystem.IsWindows() && !File.Exists(endpoint))
        {
            return new DoctorDaemonProbe(false, null, null, null, null);
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeout);
        var transport = new ClientPipeTransport(pipeName, NullLogger.Instance);
        await using (transport.ConfigureAwait(false))
        {
            var rpc = new MessagePackRpcClient(transport, NullLogger.Instance);
            await using (rpc.ConfigureAwait(false))
            {
                try
                {
                    await rpc.ConnectAsync(timeoutCts.Token).ConfigureAwait(false);
                    HarborResponse response = await rpc.SendAsync(new ConnectRequest(), timeoutCts.Token)
                        .ConfigureAwait(false);
                    if (response is OkResponse ok)
                    {
                        DaemonHandshakeInfo? info = WireCodec.DeserializeDaemonHandshake(ok.Payload);
                        return new DoctorDaemonProbe(true, info?.Pid, info?.Version, info?.StartedUnixMs, null);
                    }

                    if (response is ErrorResponse error)
                    {
                        return new DoctorDaemonProbe(
                            false, null, null, null,
                            $"IPC endpoint {endpoint} refused the handshake: {error.Message}");
                    }

                    return new DoctorDaemonProbe(
                        false, null, null, null,
                        $"IPC endpoint {endpoint} returned an unexpected response {response.GetType().Name}");
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    return new DoctorDaemonProbe(
                        false, null, null, null,
                        $"IPC endpoint {endpoint} did not answer: {ex.Message}");
                }
            }
        }
#else
        await Task.CompletedTask.ConfigureAwait(false);
        return new DoctorDaemonProbe(false, null, null, null, null);
#endif
    }

    private readonly record struct ProcessMetrics(
        bool Alive,
        TimeSpan? Uptime,
        long? RssBytes,
        int? Threads,
        bool? SameExecutable);

    private static ProcessMetrics ReadProcessMetrics(int pid)
    {
        try
        {
            using Process process = Process.GetProcessById(pid);
            if (process.HasExited)
            {
                return default;
            }

            TimeSpan? uptime = null;
            long? rssBytes = null;
            int? threads = null;
            bool? sameExecutable = null;
            try { uptime = DateTime.Now - process.StartTime; }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            try { rssBytes = process.WorkingSet64; }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            try { threads = process.Threads.Count; }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            try
            {
                string? executable = process.MainModule?.FileName;
                string? self = Environment.ProcessPath;
                if (!string.IsNullOrEmpty(executable) && !string.IsNullOrEmpty(self))
                {
                    sameExecutable = string.Equals(
                        Path.GetFullPath(executable), Path.GetFullPath(self), StringComparison.Ordinal);
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }

            return new ProcessMetrics(true, uptime, rssBytes, threads, sameExecutable);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return default;
        }
    }

    private static bool IsProcessAlive(int pid) => ReadProcessMetrics(pid).Alive;

    private static string ResolveIpcEndpoint(string pipeName) =>
        OperatingSystem.IsWindows()
            ? pipeName
            : Path.Combine(Path.GetTempPath(), pipeName + ".sock");

    private static DoctorProvidersInfo CollectProviders()
    {
        int loaded = ProviderPresets.All.Count;
        var files = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            foreach (string directory in ProviderPresetCatalog.FindProvidersDirectories())
            {
                if (!Directory.Exists(directory)) continue;
                foreach (string file in Directory.EnumerateFiles(directory, "*.json"))
                {
                    files.Add(Path.GetFileName(file));
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new DoctorProvidersInfo(loaded, files.Count, ex.Message);
        }

        return new DoctorProvidersInfo(
            loaded, files.Count,
            loaded == 0 ? "no provider JSON config could be loaded" : null);
    }

    private static DoctorSystemdInfo CollectSystemd()
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string[] candidates =
        [
            Path.Combine(home, ".config", "systemd", "user", "harbor.service"),
            "/etc/systemd/user/harbor.service",
            "/usr/lib/systemd/user/harbor.service",
        ];
        bool unitExists = false;
        try
        {
            foreach (string candidate in candidates)
            {
                if (File.Exists(candidate))
                {
                    unitExists = true;
                    break;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new DoctorSystemdInfo(false, false, Problem: ex.Message);
        }

        if (!unitExists)
        {
            return new DoctorSystemdInfo(false, false, Problem: "harbor.service unit not installed; skipped");
        }

        try
        {
            var psi = new ProcessStartInfo("systemctl")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add("--user");
            psi.ArgumentList.Add("show");
            psi.ArgumentList.Add("harbor.service");
            psi.ArgumentList.Add("--property=LoadState");
            psi.ArgumentList.Add("--property=ActiveState");
            psi.ArgumentList.Add("--no-pager");
            using Process? process = Process.Start(psi);
            if (process is null)
            {
                return new DoctorSystemdInfo(false, true, Problem: "could not start systemctl --user; skipped");
            }

            var output = new StringBuilder();
            object outputGate = new();
            process.OutputDataReceived += (_, e) =>
            {
                if (e.Data is null) return;
                lock (outputGate) output.AppendLine(e.Data);
            };
            process.ErrorDataReceived += (_, _) => { };
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            if (!process.WaitForExit(500))
            {
                try { process.Kill(entireProcessTree: true); }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
                return new DoctorSystemdInfo(false, true, Problem: "systemctl --user timed out; skipped");
            }

            process.WaitForExit();
            if (process.ExitCode != 0)
            {
                return new DoctorSystemdInfo(false, true, Problem: "systemctl --user unavailable; skipped");
            }

            string stdout;
            lock (outputGate) stdout = output.ToString();

            string? loadState = null;
            string? activeState = null;
            foreach (string line in stdout.Split('\n'))
            {
                string trimmed = line.Trim();
                if (trimmed.StartsWith("LoadState=", StringComparison.Ordinal))
                {
                    loadState = trimmed["LoadState=".Length..];
                }
                else if (trimmed.StartsWith("ActiveState=", StringComparison.Ordinal))
                {
                    activeState = trimmed["ActiveState=".Length..];
                }
            }

            if (string.Equals(loadState, "not-found", StringComparison.OrdinalIgnoreCase))
            {
                return new DoctorSystemdInfo(true, false, null, "harbor.service unit not found by systemd; skipped");
            }

            return new DoctorSystemdInfo(true, true, activeState);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return new DoctorSystemdInfo(false, true, Problem: "systemctl --user unavailable; skipped");
        }
    }

    private static IReadOnlyList<string> ReadPluginSources(string pluginDir)
    {
        try
        {
            if (!Directory.Exists(pluginDir)) return [];
            return Directory.GetFiles(pluginDir, "*.cs")
                .Concat(Directory.GetFiles(pluginDir, "*.dll"))
                .Select(static path => Path.GetFileName(path) ?? path)
                .ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static DoctorPluginState ReadPluginState(string path)
    {
        try
        {
            if (!File.Exists(path)) return new DoctorPluginState(false, 0, 0);
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path));
            if (!doc.RootElement.TryGetProperty("plugins", out JsonElement plugins) ||
                plugins.ValueKind != JsonValueKind.Array)
            {
                return new DoctorPluginState(true, 0, 0, "no plugins array in the document");
            }

            int loaded = 0;
            int failed = 0;
            foreach (JsonElement entry in plugins.EnumerateArray())
            {
                string phase = entry.TryGetProperty("phase", out JsonElement phaseElement)
                    ? phaseElement.GetString() ?? string.Empty
                    : string.Empty;
                if (string.Equals(phase, "failed", StringComparison.OrdinalIgnoreCase)) failed++;
                else loaded++;
            }

            return new DoctorPluginState(true, loaded, failed);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new DoctorPluginState(true, 0, 0, ex.Message);
        }
    }

    private static (bool Ok, string Detail) ProbeDirectory(string path)
    {
        string probe = Path.Combine(path, $".doctor-probe-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(path);
            File.WriteAllText(probe, string.Empty);
            File.Delete(probe);
            return (true, $"writable: {path}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (false, $"{path}: {ex.Message}");
        }
    }

    private static void Print(IReadOnlyList<DoctorCheck> checks)
    {
        Console.WriteLine("Harbor doctor");
        Console.WriteLine($"{"Status",-6}  {"Check",-14}  Detail");
        foreach (DoctorCheck check in checks)
        {
            Console.WriteLine($"{check.Status,-6}  {check.Name,-14}  {check.Detail}");
            if (check.Hint is not null)
            {
                Console.WriteLine("        hint: " + check.Hint);
            }
        }

        int failed = checks.Count(static check => check.Status == DoctorStatus.Fail);
        int warned = checks.Count(static check => check.Status == DoctorStatus.Warn);
        Console.WriteLine();
        Console.WriteLine($"Summary: {checks.Count} checks, {failed} fail, {warned} warn.");
    }
}

/// <summary>Reads and writes the daemon PID file shared by <c>serve</c>, <c>daemon</c> and <c>doctor</c>.</summary>
internal static class DaemonPidFile
{
    internal const string FileName = "daemon.pid";

    internal static string PathFor(string harborDir) => Path.Combine(harborDir, FileName);

    internal static (bool Exists, int? Pid, string? Problem) Read(string harborDir)
    {
        string path = PathFor(harborDir);
        try
        {
            if (!File.Exists(path))
            {
                return (false, null, null);
            }

            string text = File.ReadAllText(path).Trim();
            if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int pid))
            {
                return (true, null, $"invalid PID file: {path}");
            }

            return (true, pid, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (true, null, $"cannot read {path}: {ex.Message}");
        }
    }

    internal static bool TryWrite(string harborDir)
    {
        try
        {
            Directory.CreateDirectory(harborDir);
            File.WriteAllText(
                PathFor(harborDir),
                Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    internal static void TryDeleteOwned(string harborDir)
    {
        string path = PathFor(harborDir);
        try
        {
            if (!File.Exists(path))
            {
                return;
            }

            string text = File.ReadAllText(path).Trim();
            if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int pid)
                && pid == Environment.ProcessId)
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
