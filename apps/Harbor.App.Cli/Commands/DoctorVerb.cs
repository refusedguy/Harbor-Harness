using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using ConsoleAppFramework;
using Harbor.Abstractions.Filesystem;
using Harbor.Application.Configuration;
using Harbor.Hosting;
using Harbor.Plugins.Hosting;

namespace Harbor.App.Cli.Commands;

/// <summary>CAF handler for the <c>doctor</c> verb (see <see cref="CafPilotVerbs"/>).</summary>
internal static class CafDoctorCommands
{
    /// <summary>Check the Harbor installation and print an OK/WARN/FAIL report.</summary>
    public static int Doctor() => DoctorRunner.Run();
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
    /// <summary>Run the checks, print the table, and fail only on a hard failure.</summary>
    /// <returns>0 when nothing failed, 1 when at least one check failed.</returns>
    internal static int Run()
    {
        DoctorInputs inputs = Collect();
        var env = new DoctorEnvironment(
            static name => Environment.GetEnvironmentVariable(name),
            ProbeDirectory);

        IReadOnlyList<DoctorCheck> checks = DoctorDiagnostics.Build(inputs, env);
        Print(checks);
        return checks.Any(static check => check.Status == DoctorStatus.Fail) ? 1 : 0;
    }

    /// <summary>Read the real surroundings into the pure input record.</summary>
    internal static DoctorInputs Collect()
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
            Daemon: CollectDaemon(harborDir),
            Providers: CollectProviders(),
            Systemd: CollectSystemd());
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

    private static DoctorDaemonInfo CollectDaemon(string harborDir)
    {
        string endpoint = ResolveIpcEndpoint();
        string runningVersion = typeof(DoctorRunner).Assembly.GetName().Version?.ToString() ?? "unknown";
        string pidPath = Path.Combine(harborDir, "daemon.pid");
        if (!File.Exists(pidPath))
        {
            return new DoctorDaemonInfo(false, Endpoint: endpoint, RunningVersion: runningVersion);
        }

        try
        {
            string pidText = File.ReadAllText(pidPath).Trim();
            if (!int.TryParse(pidText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int pid))
            {
                return new DoctorDaemonInfo(
                    false, Endpoint: endpoint, RunningVersion: runningVersion,
                    Problem: $"invalid PID file: {pidPath}");
            }

            try
            {
                using Process process = Process.GetProcessById(pid);
                if (process.HasExited)
                {
                    return new DoctorDaemonInfo(
                        false, pid, Endpoint: endpoint, RunningVersion: runningVersion,
                        Problem: $"stale daemon PID {pid} in {pidPath}");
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

                return new DoctorDaemonInfo(
                    true, pid, uptime, endpoint, rssBytes, threads,
                    DaemonVersion: null, RunningVersion: runningVersion, SameExecutable: sameExecutable);
            }
            catch (ArgumentException)
            {
                return new DoctorDaemonInfo(
                    false, pid, Endpoint: endpoint, RunningVersion: runningVersion,
                    Problem: $"stale daemon PID {pid} in {pidPath}");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new DoctorDaemonInfo(
                false, Endpoint: endpoint, RunningVersion: runningVersion,
                Problem: $"cannot read {pidPath}: {ex.Message}");
        }
    }

    private static string ResolveIpcEndpoint()
    {
        string pipeName = Environment.GetEnvironmentVariable("HARBOR_IPC_PIPE") ?? "harbor-ipc";
        return OperatingSystem.IsWindows()
            ? pipeName
            : Path.Combine(Path.GetTempPath(), pipeName + ".sock");
    }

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
