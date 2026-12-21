using System.Text;
using System.Text.RegularExpressions;
using CSharpFunctionalExtensions;

namespace Harbor.Evals.Reporting;

internal sealed class SecretFinding
{
    public string Path { get; init; } = string.Empty;
    public int Line { get; init; }
    public string Kind { get; init; } = string.Empty;
}

internal sealed class SecretScanReport
{
    public int FilesScanned { get; init; }
    public List<SecretFinding> Findings { get; init; } = [];
}

internal static class SecretScanner
{
    private static readonly (string Kind, Regex Pattern)[] SecretShapes =
    [
        ("openai_style_key", new Regex(@"sk-[A-Za-z0-9_\-]{16,}", RegexOptions.CultureInvariant)),
        ("kilocode_key", new Regex(@"klo_[A-Za-z0-9_\-]{16,}", RegexOptions.CultureInvariant)),
        ("github_token", new Regex(@"(?:ghp_|github_pat_)[A-Za-z0-9_]{20,}", RegexOptions.CultureInvariant)),
        ("aws_access_key", new Regex(@"AKIA[0-9A-Z]{16}", RegexOptions.CultureInvariant)),
        ("private_key_block", new Regex(@"-----BEGIN [A-Z ]*PRIVATE KEY-----", RegexOptions.CultureInvariant)),
    ];

    public static Result<SecretScanReport> ScanPath(string path, IEnumerable<string>? knownSecrets = null)
    {
        if (string.IsNullOrWhiteSpace(path))
            return Result.Failure<SecretScanReport>("Path for secret scan is empty.");
        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return Result.Failure<SecretScanReport>($"Invalid path '{path}': {ex.Message}");
        }

        if (File.Exists(fullPath))
            return ScanFile(fullPath, Path.GetFileName(fullPath), knownSecrets);
        if (!Directory.Exists(fullPath))
            return Result.Failure<SecretScanReport>($"Path not found for secret scan: {fullPath}");

        string[] secrets = NormalizeSecrets(knownSecrets);
        var findings = new List<SecretFinding>();
        int scanned = 0;
        try
        {
            IEnumerable<string> files = Directory.EnumerateFiles(fullPath, "*", SearchOption.AllDirectories)
                .OrderBy(file => Validation.EvalPath.Normalize(Path.GetRelativePath(fullPath, file)), StringComparer.Ordinal);
            foreach (string file in files)
            {
                Result<SecretScanReport> fileScan = ScanFile(file, Validation.EvalPath.Normalize(Path.GetRelativePath(fullPath, file)), secrets);
                if (fileScan.IsFailure)
                    return Result.Failure<SecretScanReport>(fileScan.Error);
                SecretScanReport fileReport = fileScan.Value;
                scanned++;
                findings.AddRange(fileReport.Findings);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Result.Failure<SecretScanReport>($"Cannot scan '{fullPath}': {ex.Message}");
        }

        return Result.Success(new SecretScanReport { FilesScanned = scanned, Findings = findings });
    }

    private static Result<SecretScanReport> ScanFile(string path, string displayPath, IEnumerable<string>? knownSecrets)
    {
        string[] secrets = NormalizeSecrets(knownSecrets);
        var findings = new List<SecretFinding>();
        try
        {
            using var reader = new StreamReader(path, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            int lineNumber = 0;
            while (reader.ReadLine() is { } line)
            {
                lineNumber++;
                if (ContainsKnownSecret(line, secrets))
                    findings.Add(new SecretFinding { Path = displayPath, Line = lineNumber, Kind = "known_env_secret" });
                foreach ((string kind, Regex pattern) in SecretShapes)
                {
                    if (pattern.IsMatch(line))
                        findings.Add(new SecretFinding { Path = displayPath, Line = lineNumber, Kind = kind });
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Result.Failure<SecretScanReport>($"Cannot scan '{displayPath}': {ex.Message}");
        }

        return Result.Success(new SecretScanReport { FilesScanned = 1, Findings = findings });
    }

    private static bool ContainsKnownSecret(string line, string[] secrets)
    {
        foreach (string secret in secrets)
        {
            if (line.Contains(secret, StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    private static string[] NormalizeSecrets(IEnumerable<string>? secrets) => (secrets ?? [])
        .Where(secret => !string.IsNullOrWhiteSpace(secret) && secret.Length >= 8)
        .Distinct(StringComparer.Ordinal)
        .OrderByDescending(secret => secret.Length)
        .ToArray();
}
