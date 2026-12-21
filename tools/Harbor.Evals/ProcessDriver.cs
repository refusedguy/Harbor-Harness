using System.Diagnostics;
using System.Text;

namespace Harbor.Evals;

/// <summary>Drives one Harbor CLI run: single prompt, stdout capture, timeout kill.</summary>
internal static class ProcessDriver
{
    private static readonly string[] BaseEnvironmentNames =
    [
        "PATH", "TMPDIR", "TEMP", "TMP", "LANG", "LC_ALL", "LC_CTYPE", "TZ", "TERM",
        "DOTNET_ROOT", "DOTNET_ROOT_X64", "DOTNET_ROOT_ARM64", "DOTNET_NOLOGO",
        "DOTNET_CLI_TELEMETRY_OPTOUT", "DOTNET_SKIP_FIRST_TIME_EXPERIENCE",
        "LD_LIBRARY_PATH", "DYLD_LIBRARY_PATH", "SYSTEMROOT", "WINDIR", "COMSPEC", "PATHEXT",
    ];

    public static string[] PassthroughNames() =>
        Environment.GetEnvironmentVariables().Keys.OfType<string>()
            .Where(k => k.EndsWith("_API_KEY", StringComparison.Ordinal))
            .OrderBy(k => k, StringComparer.Ordinal).ToArray();

    public sealed record DriveResult(
        int ExitCode,
        string Stdout,
        string Stderr,
        string Outcome, // completed | timed_out | crashed | harness_error
        DateTimeOffset StartedUtc,
        DateTimeOffset EndedUtc,
        int InfrastructureRetries = 0);

    /// <summary>
    ///     Build the child environment from an allow-list: base runtime vars,
    ///     provider API keys, and the profile's env. Unrelated host variables
    ///     (personal config, tokens, skill paths) are not inherited; HOME and
    ///     XDG directories are forced to the isolated attempt HOME.
    /// </summary>
    internal static Dictionary<string, string> BuildChildEnvironment(
        IEnumerable<KeyValuePair<string, string>> hostEnvironment,
        IReadOnlyDictionary<string, string> profileEnvironment,
        string isolatedHome)
    {
        var env = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach ((string key, string value) in hostEnvironment)
        {
            if (IsBaseEnvironmentName(key) || key.EndsWith("_API_KEY", StringComparison.Ordinal))
                env[key] = value;
        }

        foreach ((string key, string value) in profileEnvironment)
            env[key] = Environment.ExpandEnvironmentVariables(value);

        string home = Path.GetFullPath(isolatedHome);
        env["HOME"] = home;
        env["USERPROFILE"] = home;
        env["HARBOR_HOME"] = Path.Combine(home, ".harbor");
        env["XDG_CONFIG_HOME"] = Path.Combine(home, ".config");
        env["XDG_CACHE_HOME"] = Path.Combine(home, ".cache");
        env["XDG_DATA_HOME"] = Path.Combine(home, ".local", "share");
        env["XDG_STATE_HOME"] = Path.Combine(home, ".local", "state");
        env["DOTNET_CLI_HOME"] = Path.Combine(home, ".dotnet");
        return env;
    }

    private static bool IsBaseEnvironmentName(string key) =>
        BaseEnvironmentNames.Contains(key, StringComparer.Ordinal)
        || key.StartsWith("LC_", StringComparison.Ordinal);

    public static async Task<DriveResult> RunAsync(
        EvalProfile profile,
        string prompt,
        string workdir,
        string isolatedHome,
        int timeoutSeconds,
        CancellationToken ct,
        int infrastructureRetries = 1)
    {
        var started = DateTimeOffset.UtcNow;
        int maxRetries = Math.Clamp(infrastructureRetries, 0, 2);
        int usedRetries = 0;
        string cliDll = Environment.ExpandEnvironmentVariables(profile.Harbor.CliDll);
        if (!Path.IsPathRooted(cliDll))
            cliDll = Path.GetFullPath(Path.Combine(profile.RepoRoot, cliDll));

        var psi = new ProcessStartInfo(profile.Harbor.Dotnet)
        {
            WorkingDirectory = workdir,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = Encoding.UTF8,
            StandardOutputEncoding = Encoding.UTF8,
            UseShellExecute = false,
        };
        // Prompt travels as an argv element (harbor ask <prompt>), never stdin.
        psi.ArgumentList.Add(cliDll);
        psi.ArgumentList.Add("ask");
        psi.ArgumentList.Add(prompt);

        var hostEnv = new List<KeyValuePair<string, string>>();
        foreach (System.Collections.DictionaryEntry e in Environment.GetEnvironmentVariables())
        {
            if (e.Key is string key && e.Value is string value)
                hostEnv.Add(new KeyValuePair<string, string>(key, value));
        }

        Dictionary<string, string> childEnv = BuildChildEnvironment(hostEnv, profile.Harbor.Env, isolatedHome);
        psi.Environment.Clear();
        foreach ((string key, string value) in childEnv)
            psi.Environment[key] = value;

        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        try
        {
            var exited = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            (Process? process, int retries) startedChild = await StartChildAsync(psi, exited, maxRetries).ConfigureAwait(false);
            usedRetries = startedChild.retries;
            Process? startedProcess = startedChild.process;
            if (startedProcess is null)
                return new DriveResult(-1, string.Empty, "start failed", "harness_error", started, DateTimeOffset.UtcNow, usedRetries);
            using Process proc = startedProcess;

            var stdoutTask = ReadAllAsync(proc.StandardOutput, stdout, ct);
            var stderrTask = ReadAllAsync(proc.StandardError, stderr, ct);

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
            var done = await Task.WhenAny(exited.Task, Task.Delay(Timeout.InfiniteTimeSpan, linked.Token)).ConfigureAwait(false);
            if (!ReferenceEquals(done, exited.Task))
            {
                if (ct.IsCancellationRequested)
                    throw new OperationCanceledException(ct);
                try
                {
                    proc.Kill(entireProcessTree: true);
                }
                catch (Exception ex)
                {
                    // Best-effort kill: process already gone is the normal case.
                    _ = ex;
                }

                await Task.WhenAll(stdoutTask, stderrTask).ConfigureAwait(false);
                return new DriveResult(-1, stdout.ToString(), stderr.ToString(), "timed_out", started, DateTimeOffset.UtcNow, usedRetries);
            }

            await proc.WaitForExitAsync(ct).ConfigureAwait(false);
            await Task.WhenAll(stdoutTask, stderrTask).ConfigureAwait(false);
            var ended = DateTimeOffset.UtcNow;
            // Exit code is the completion signal (plain renderer does not
            // guarantee machine markers on stdout); agent_end, when present,
            // is supplementary evidence recorded by the event parser.
            string outcome = proc.ExitCode == 0 ? "completed" : "crashed";
            return new DriveResult(proc.ExitCode, stdout.ToString(), stderr.ToString(), outcome, started, ended, usedRetries);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new DriveResult(-1, stdout.ToString(), stderr.ToString() + "\nHARNESS: " + ex.GetType().Name + ": " + ex.Message, "harness_error", started, DateTimeOffset.UtcNow, usedRetries);
        }
    }

    /// <summary>Starts the child, retrying on instant-exit EPIPE up to the bounded
    /// infrastructure retry limit. .NET's Unix StartCore can throw IOException
    /// (Broken pipe) when the child dies during setup — near-certain only for
    /// millisecond-lived children, but a retry keeps one spurious harness_error
    /// out of the baseline. No agent interaction happened yet, so this is still
    /// the same attempt. Returns null when the child cannot be started.</summary>
    private static async Task<(Process? process, int retries)> StartChildAsync(
        ProcessStartInfo psi,
        TaskCompletionSource<bool> exited,
        int maxRetries)
    {
        int retries = 0;
        for (int i = 0; i <= maxRetries; i++)
        {
            var candidate = new Process { StartInfo = psi, EnableRaisingEvents = true };
            candidate.Exited += (_, _) => exited.TrySetResult(true);
            try
            {
                if (!candidate.Start())
                {
                    candidate.Dispose();
                    return (null, retries);
                }

                try
                {
                    candidate.StandardInput.Close();
                }
                catch (Exception ex)
                {
                    // Child already exited before reading stdin (fast fail or
                    // instant exit): not a harness failure, outcome comes from
                    // the exit code below.
                    _ = ex;
                }

                return (candidate, retries);
            }
            catch (IOException ex) when (i < maxRetries)
            {
                candidate.Dispose();
                _ = ex;
                retries++;
                // Untimed breather (no ct: Ctrl+C must still surface as
                // OperationCanceledException from the wait below, not here).
                await Task.Delay(100).ConfigureAwait(false);
            }
            catch (Exception)
            {
                candidate.Dispose();
                return (null, retries);
            }
        }

        return (null, retries);
    }

    private static async Task ReadAllAsync(StreamReader reader, StringBuilder sink, CancellationToken ct)
    {
        char[] buf = new char[8192];
        int n;
        while ((n = await reader.ReadAsync(buf, ct).ConfigureAwait(false)) > 0)
            sink.Append(buf, 0, n);
    }
}
