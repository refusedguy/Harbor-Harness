using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Harbor.Evals.Validation;

namespace Harbor.Evals;

/// <summary>
///     Runs the trusted verifier outside the workspace with a timeout. Verifier
///     infrastructure errors are reported as <c>Ran=false</c>; they never become
///     an incorrect-agent verdict. Empty checks are never a pass.
/// </summary>
internal static class VerifierRunner
{
    public sealed record VerifyResult(
        bool Ran, // false = verifier itself errored (infra)
        List<CheckResult> Checks,
        string Stdout,
        string Stderr,
        int ExitCode);

    public sealed record CheckResult(string Id, string Kind, string Outcome);

    public static async Task<VerifyResult> RunAsync(
        EvalTask task,
        string verifierDir,
        string workspaceDir,
        string verificationOutputPath,
        int timeoutSeconds,
        CancellationToken ct,
        WorkspacePreparer.FileManifest? expectedVerifierManifest = null,
        string? attemptDir = null)
    {
        string platform = EvalPlatform.CurrentName();
        if (EvalPlatform.ValidatePlatformName(platform).IsFailure)
            return new VerifyResult(false, [], string.Empty, $"no verifier for platform '{platform}' (evals are Linux-only)", -1);

        if (EvalPath.IsWithin(workspaceDir, verifierDir))
            return new VerifyResult(false, [], string.Empty, "HARNESS: verifier directory is inside the agent workspace", -1);
        if (EvalPath.IsWithin(workspaceDir, verificationOutputPath))
            return new VerifyResult(false, [], string.Empty, "HARNESS: verification output path is inside the agent workspace", -1);

        if (expectedVerifierManifest is not null)
        {
            WorkspacePreparer.FileManifest current = WorkspacePreparer.FileManifest.Capture(verifierDir);
            if (!current.ContentEquals(expectedVerifierManifest))
                return new VerifyResult(false, [], string.Empty, "HARNESS: verifier files changed after preparation (protected fixture integrity failure)", -1);
        }

        VerifierPlatform? plat = task.Verifier?.Unix;
        if (plat is null || string.IsNullOrWhiteSpace(plat.File))
            return new VerifyResult(false, [], string.Empty, "no verifier for this OS", -1);

        string attempt = string.IsNullOrWhiteSpace(attemptDir)
            ? Path.GetDirectoryName(Path.GetFullPath(workspaceDir)) ?? Path.GetFullPath(workspaceDir)
            : Path.GetFullPath(attemptDir);
        List<string> arguments = [];
        foreach (string a in plat.Args)
        {
            arguments.Add(a
                .Replace("{verifier}", verifierDir, StringComparison.Ordinal)
                .Replace("{workspace}", workspaceDir, StringComparison.Ordinal)
                .Replace("{verificationOutput}", verificationOutputPath, StringComparison.Ordinal)
                .Replace("{attempt}", attempt, StringComparison.Ordinal));
        }

        string? scriptPath = FindVerifierScript(verifierDir, arguments);
        if (scriptPath is null || !File.Exists(scriptPath) || new FileInfo(scriptPath).Length == 0)
            return new VerifyResult(false, [], string.Empty, "HARNESS: verifier script is missing or empty", -1);

        try
        {
            if (File.Exists(verificationOutputPath))
                File.Delete(verificationOutputPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new VerifyResult(false, [], string.Empty, "HARNESS: cannot clear stale verification output: " + ex.Message, -1);
        }

        var psi = new ProcessStartInfo(plat.File)
        {
            WorkingDirectory = workspaceDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (string a in arguments)
            psi.ArgumentList.Add(a);

        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        try
        {
            using var proc = Process.Start(psi);
            if (proc is null)
                return new VerifyResult(false, [], string.Empty, "start failed", -1);
            var outTask = proc.StandardOutput.ReadToEndAsync(ct);
            var errTask = proc.StandardError.ReadToEndAsync(ct);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
            try
            {
                await proc.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                try
                {
                    proc.Kill(entireProcessTree: true);
                }
                catch (Exception ex)
                {
                    // Best-effort kill: process already gone is the normal case.
                    _ = ex;
                }

                return new VerifyResult(false, [], await outTask, await errTask + "\nHARNESS: verifier timeout", -1);
            }

            stdout.Append(await outTask);
            stderr.Append(await errTask);
            if (proc.ExitCode != 0 || !File.Exists(verificationOutputPath))
                return new VerifyResult(false, [], stdout.ToString(), stderr.ToString(), proc.ExitCode);

            try
            {
                using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(verificationOutputPath, ct));
                if (doc.RootElement.ValueKind != JsonValueKind.Object
                    || !doc.RootElement.TryGetProperty("checks", out JsonElement checksElement)
                    || checksElement.ValueKind != JsonValueKind.Array)
                    return new VerifyResult(false, [], stdout.ToString(), stderr.ToString() + "\nHARNESS: verification.json has no checks array", proc.ExitCode);

                var checks = new List<CheckResult>();
                foreach (JsonElement c in checksElement.EnumerateArray())
                {
                    if (c.ValueKind != JsonValueKind.Object
                        || !c.TryGetProperty("id", out JsonElement idElement)
                        || idElement.ValueKind != JsonValueKind.String
                        || !c.TryGetProperty("outcome", out JsonElement outcomeElement)
                        || outcomeElement.ValueKind != JsonValueKind.String)
                        return new VerifyResult(false, [], stdout.ToString(), stderr.ToString() + "\nHARNESS: malformed verifier check entry", proc.ExitCode);

                    string outcome = outcomeElement.GetString() ?? string.Empty;
                    if (outcome is not ("pass" or "fail" or "inconclusive"))
                        return new VerifyResult(false, [], stdout.ToString(), stderr.ToString() + $"\nHARNESS: invalid verifier outcome '{outcome}'", proc.ExitCode);

                    string kind = c.TryGetProperty("kind", out JsonElement kindElement) && kindElement.ValueKind == JsonValueKind.String
                        ? kindElement.GetString() ?? "objective"
                        : "objective";
                    checks.Add(new CheckResult(idElement.GetString() ?? "?", kind, outcome));
                }

                if (checks.Count == 0)
                    return new VerifyResult(false, [], stdout.ToString(), stderr.ToString() + "\nHARNESS: verifier produced an empty checks array", proc.ExitCode);
                return new VerifyResult(true, checks, stdout.ToString(), stderr.ToString(), 0);
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                return new VerifyResult(false, [], stdout.ToString(), stderr.ToString() + "\nHARNESS: bad verification.json: " + ex.Message, proc.ExitCode);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new VerifyResult(false, [], stdout.ToString(), stderr.ToString() + "\nHARNESS: " + ex.Message, -1);
        }
    }

    private static string? FindVerifierScript(string verifierDir, IReadOnlyList<string> arguments)
    {
        foreach (string arg in arguments)
        {
            if (!arg.StartsWith(verifierDir, StringComparison.Ordinal))
                continue;
            string relative = arg[verifierDir.Length..].TrimStart('/', '\\');
            if (relative.Length > 0 && File.Exists(arg))
                return arg;
        }

        return null;
    }
}
