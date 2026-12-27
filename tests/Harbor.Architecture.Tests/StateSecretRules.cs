// StateSecretRules.cs — ADR-088 Phase 0 structural secret guard and sentinel
// test scaffolding.
//
// Raw provider/onboarding keys are not allowed in immutable UI state, records,
// snapshots or debug artifacts. The existing raw-key holders in
// ProviderAuthStateMachine/ProviderAuthModels and OnboardingFlow are frozen in
// a shrink-only debt allowlist; any new sensitive field in those auth files,
// UiDebug or the future Harbor.Ui.App* fails immediately. The sentinel helper
// is the reusable test scaffold for the later state/snapshot/manifest/frame/
// trace/log assertions.

using System.Text.RegularExpressions;

namespace Harbor.Architecture.Tests;

internal sealed record SecretFieldFinding(string File, string Member, string Type);

internal sealed record SecretDebtRow(string File, string Member, string Reason)
{
    internal string Key => $"{File}::{Member}";
}

/// <summary>
///     Scanner for raw secret-shaped fields. Sensitive names are exact Key,
///     ApiKey, Secret, Password, Token or a *ApiKey/*Secret/*Password/*Token
///     variant; bool/int counters and masked/resource-key names are excluded.
/// </summary>
internal static class StateSecretProbe
{
    private static readonly Regex RejectedScalarType = new(
        @"^(?:bool|int|long|short|byte|double|float|decimal|char|DateTime|DateTimeOffset|TimeSpan|Guid)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex SensitiveMemberName = new(
        @"^(?:_)?(?:key|api_?key|secret|password|token|.*(?:api_?key|secret|password|access_?token|auth_?token|refresh_?token))$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private static readonly Regex SensitiveMemberType = new(
        @"^(?:.*(?:ApiKey|Secret|Password).*|ProviderAuthSaveRequest)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private static readonly Regex TopLevelTypeDeclaration = new(
        @"^(?:(?:public|internal|private|protected|sealed|abstract|static|partial|file|readonly|ref|unsafe|new|extern)\s+)*"
        + @"(?:(?:class|struct|interface|enum)\s+|record\s+(?:(?:class|struct)\s+)?)(?<name>[A-Za-z_][A-Za-z0-9_]*)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex MemberDeclaration = new(
        @"^(?:(?:public|internal|private|protected|static|readonly|required|const|volatile|new|virtual|override|sealed|partial|async)\s+)*"
        + @"(?<type>[A-Za-z_][\w.]*(?:<[^>;=]+>)?(?:\?)?(?:\[\])?)\s+(?<name>[A-Za-z_]\w*)\s*(?:\{|=>|;|=|$)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex RecordDeclaration = new(
        @"\brecord\s+(?:(?:class|struct)\s+)?(?<name>[A-Za-z_]\w*)[^{(;]*\((?<params>.*?)\)\s*(?::[^{;]+)?(?:\{|;|where)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.Singleline);

    private static readonly Regex RecordParameter = new(
        @"^(?:\[[^\]]*\]\s*)*(?<type>[A-Za-z_][\w.]*(?:<[^>]+>)?\??(?:\[\])?)\s+(?<name>[A-Za-z_]\w*)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static string NormalizeType(string type) => type.Trim().TrimEnd('?').Replace("[]", string.Empty, StringComparison.Ordinal);

    private static bool IsSensitive(string type, string name)
    {
        string normalized = NormalizeType(type);
        if (RejectedScalarType.IsMatch(normalized))
        {
            return false;
        }

        return SensitiveMemberName.IsMatch(name) || SensitiveMemberType.IsMatch(normalized);
    }

    internal static string[] ScopedFiles(string root)
    {
        var files = new HashSet<string>(StringComparer.Ordinal);

        foreach (string csproj in RepoPaths.EnumerateSrcProjects())
        {
            string projectDir = Path.GetFileName(Path.GetDirectoryName(csproj)!);
            if (UiArchitectureProjectFacts.IsUiAppProjectName(projectDir))
            {
                foreach (string file in RepoPaths.EnumerateCsFiles(projectDir))
                {
                    files.Add(SourceScan.Relative(file));
                }
            }
            else if (UiArchitectureProjectFacts.IsUiDebugProjectName(projectDir))
            {
                foreach (string file in RepoPaths.EnumerateCsFiles(projectDir)
                             .Where(f => Path.GetFileName(f).Contains("Snapshot", StringComparison.Ordinal)))
                {
                    files.Add(SourceScan.Relative(file));
                }
            }
        }

        string widgetsDir = Path.Combine(root, "src", "Harbor.Tui.CellForge", "Chat", "Widgets");
        if (Directory.Exists(widgetsDir))
        {
            foreach (string file in Directory.GetFiles(widgetsDir, "ProviderAuth*.cs"))
            {
                files.Add(SourceScan.Relative(file));
            }
        }

        string nestedUiDebug = Path.Combine(root, "src", "Harbor.Tui.CellForge", "UiDebug");
        if (Directory.Exists(nestedUiDebug))
        {
            foreach (string file in Directory.GetFiles(nestedUiDebug, "*Snapshot*.cs", SearchOption.AllDirectories))
            {
                files.Add(SourceScan.Relative(file));
            }
        }

        string onboarding = Path.Combine(root, "src", "Harbor.Tui.CellForge", "Chat", "Onboarding", "OnboardingFlow.cs");
        if (File.Exists(onboarding))
        {
            files.Add(SourceScan.Relative(onboarding));
        }

        return [.. files.OrderBy(f => f, StringComparer.Ordinal)];
    }

    internal static List<SecretFieldFinding> ScanSource(string displayPath, string rawSource)
    {
        string stripped = SourceScan.StripComments(rawSource);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var findings = new List<SecretFieldFinding>();
        string? currentType = null;

        foreach (string line in stripped.Split('\n'))
        {
            string trimmed = line.Trim();
            int indent = line.Length - line.TrimStart().Length;
            if (indent == 0)
            {
                Match typeMatch = TopLevelTypeDeclaration.Match(trimmed);
                if (typeMatch.Success)
                {
                    currentType = typeMatch.Groups["name"].Value;
                    continue;
                }
            }

            if (currentType is null || trimmed.Length == 0 || indent is 0 or > 4)
            {
                continue;
            }

            Match member = MemberDeclaration.Match(trimmed);
            if (!member.Success)
            {
                continue;
            }

            string tail = trimmed.EndsWith(';') || trimmed.EndsWith('{') || trimmed.EndsWith('}') ? trimmed : string.Empty;
            if (tail.Length == 0)
            {
                continue;
            }

            string type = member.Groups["type"].Value;
            string name = member.Groups["name"].Value;
            if (!IsSensitive(type, name))
            {
                continue;
            }

            string memberKey = $"{currentType}.{name}";
            if (seen.Add(memberKey))
            {
                findings.Add(new SecretFieldFinding(displayPath, memberKey, type));
            }
        }

        foreach (Match recordMatch in RecordDeclaration.Matches(stripped))
        {
            string recordName = recordMatch.Groups["name"].Value;
            foreach (string parameter in recordMatch.Groups["params"].Value.Split(','))
            {
                string part = parameter.Trim();
                int equals = part.IndexOf('=');
                if (equals >= 0)
                {
                    part = part[..equals].Trim();
                }

                Match parameterMatch = RecordParameter.Match(part);
                if (!parameterMatch.Success)
                {
                    continue;
                }

                string type = parameterMatch.Groups["type"].Value;
                string name = parameterMatch.Groups["name"].Value;
                if (!IsSensitive(type, name))
                {
                    continue;
                }

                string memberKey = $"{recordName}.{name}";
                if (seen.Add(memberKey))
                {
                    findings.Add(new SecretFieldFinding(displayPath, memberKey, type));
                }
            }
        }

        return findings;
    }

    internal static List<SecretFieldFinding> ScanCurrentTree(string root)
    {
        var findings = new List<SecretFieldFinding>();
        foreach (string displayPath in ScopedFiles(root))
        {
            string fullPath = Path.Combine(root, displayPath.Replace('/', Path.DirectorySeparatorChar));
            string? source = SourceScan.TryReadAllText(fullPath);
            if (source is not null)
            {
                findings.AddRange(ScanSource(displayPath, source));
            }
        }

        return findings
            .OrderBy(f => f.File, StringComparer.Ordinal)
            .ThenBy(f => f.Member, StringComparer.Ordinal)
            .ToList();
    }
}

/// <summary>Shrink-only allowlist of raw-secret fields that exist before ADR-088 S5.</summary>
internal static class StateSecretDebtLedger
{
    internal static readonly SecretDebtRow[] Rows =
    [
        new(
            "src/Harbor.Tui.CellForge/Chat/Onboarding/OnboardingFlow.cs",
            "OnboardingFlow._apiKey",
            "Onboarding flow still stores the raw API key field; replace with a host secret buffer and masked result (ADR-088 S5)."),
        new(
            "src/Harbor.Tui.CellForge/Chat/Onboarding/OnboardingFlow.cs",
            "OnboardingResult.ApiKey",
            "Onboarding result carries the raw API key to the host; replace with an opaque secret token or masked result (ADR-088 S5)."),
        new(
            "src/Harbor.Tui.CellForge/Chat/Widgets/ProviderAuthModels.cs",
            "ProviderAuthSaveRequest.Key",
            "Raw provider key still travels in the save request record; the host secret buffer replaces it when provider auth moves to Harbor.Ui.App (ADR-088 S5)."),
        new(
            "src/Harbor.Tui.CellForge/Chat/Widgets/ProviderAuthStateMachine.cs",
            "ProviderAuthStateMachine._key",
            "Mutable key buffer currently lives in the auth state machine; moves to a host secret buffer outside HarborUiState (ADR-088 S5)."),
        new(
            "src/Harbor.Tui.CellForge/Chat/Widgets/ProviderAuthStateMachine.cs",
            "ProviderAuthStateMachine._pendingSave",
            "Pending save retains the raw-key request; replace with an opaque secret token or reference outside state snapshots (ADR-088 S5)."),
    ];
}

/// <summary>Sentinel helper shared by future state, snapshot, manifest, trace and log leak tests.</summary>
internal static class SecretSentinel
{
    internal const string DefaultSentinel = "sk-SENTINEL-DO-NOT-LEAK";

    internal static IReadOnlyList<string> FindLeaks(
        string sentinel,
        IEnumerable<(string Artifact, string Text)> artifacts) =>
    [
        .. artifacts
            .Where(a => a.Text.Contains(sentinel, StringComparison.Ordinal))
            .Select(a => a.Artifact)
            .OrderBy(a => a, StringComparer.Ordinal)
    ];
}

/// <summary>Structural secret-field guard for future UI state and artifact snapshots.</summary>
public sealed class StateSecretRules
{
    private static string RequireRoot() =>
        RepoPaths.RepoRoot ?? throw new InvalidOperationException(
            "Harbor.slnx not found above " + AppContext.BaseDirectory
            + " — the state secret guard reads source files and cannot run without the checkout.");

    [Test]
    public async Task NoNewRawSecretField_EntersUiStateOrSnapshots()
    {
        string root = RequireRoot();
        string[] files = StateSecretProbe.ScopedFiles(root);
        List<SecretFieldFinding> findings = StateSecretProbe.ScanCurrentTree(root);

        await Assert.That(files.Length).IsGreaterThanOrEqualTo(4)
            .Because("the secret scope must see the auth/onboarding debt files and any future Ui.App/UiDebug source");
        await Assert.That(findings.Count).IsGreaterThanOrEqualTo(1)
            .Because("the scanner must still find the recorded pre-migration raw-key fields");

        var ledger = StateSecretDebtLedger.Rows.ToDictionary(r => r.Key, StringComparer.Ordinal);
        var findingsByKey = findings.ToDictionary(f => $"{f.File}::{f.Member}", StringComparer.Ordinal);

        List<string> unlisted = findingsByKey.Keys
            .Where(key => !ledger.ContainsKey(key))
            .OrderBy(k => k, StringComparer.Ordinal)
            .Select(k => $"{k} ({findingsByKey[k].Type})")
            .ToList();
        await Assert.That(unlisted).IsEmpty()
            .Because("raw keys/secrets must never enter immutable UI state, records, snapshots or debug artifacts; "
                + "only the reviewed pre-S5 debt rows are allowed. New findings: " + string.Join(" | ", unlisted));

        List<string> stale = ledger.Keys
            .Where(key => !findingsByKey.ContainsKey(key))
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToList();
        await Assert.That(stale).IsEmpty()
            .Because("the raw-secret debt ledger is shrink-only: fixed or moved fields must drop their row. Stale: "
                + string.Join(", ", stale));

        IReadOnlyList<string> reasons = ExemptionReason.RowsWithoutAReason(
            "StateSecretDebtLedger.Rows",
            StateSecretDebtLedger.Rows.Select(r => (r.Key, new ExemptionReason.Row(r.Reason, null))));
        await Assert.That(reasons).IsEmpty().Because(string.Join(Environment.NewLine, reasons));
    }

    [Test]
    public async Task SecretScanner_FiresOnPlantedRawFields_AndIgnoresMaskedOrCounterFields()
    {
        const string planted = """
            namespace Harbor.Ui.App.State;
            public sealed record SecretState(string ApiKey, string? Password);
            public sealed class AuthState
            {
                private string _key = string.Empty;
                private string _secret = string.Empty;
                private ProviderAuthSaveRequest? _pendingSave;
            }
            """;
        List<SecretFieldFinding> findings = StateSecretProbe.ScanSource(
            "src/Harbor.Ui.App/State/SecretState.cs", planted);
        string[] members = [.. findings.Select(f => f.Member)];
        foreach (string expected in new[]
                 {
                     "SecretState.ApiKey", "SecretState.Password",
                     "AuthState._key", "AuthState._secret", "AuthState._pendingSave",
                 })
        {
            await Assert.That(members.Contains(expected, StringComparer.Ordinal)).IsTrue()
                .Because($"the planted raw secret field '{expected}' must be reported; got: {string.Join(", ", members)}");
        }

        const string benign = """
            namespace Harbor.Ui.App.State;
            public sealed record TokenUsage(long TokensIn, long TokensOut, long ContextTokens);
            public sealed record MaskedAuth(string KeyFieldMask, int KeyLength, bool RequiresApiKey, bool HasKey);
            public sealed class State {
                private string? _keyPageUrl;
                private string? _brushKey;
                private int _tokenCount;
                // private string _apiKey; a comment is not a field
            }
            """;
        await Assert.That(StateSecretProbe.ScanSource("src/Harbor.Ui.App/State/Benign.cs", benign)).IsEmpty()
            .Because("token counters, masks, lengths, booleans, keys naming resources and comments are not raw secrets");
    }

    [Test]
    public async Task SentinelScanner_FindsPlantedSecretAcrossStateSnapshotManifestFrameTraceAndLogText()
    {
        const string sentinel = SecretSentinel.DefaultSentinel;
        var artifacts = new (string Artifact, string Text)[]
        {
            ("state-snapshot.json", "{\"auth\":{\"key\":\"" + sentinel + "\"}}"),
            ("manifest.json", "{\"provider\":\"" + sentinel + "\"}"),
            ("frames/overlay-provider-auth-f01.txt", "API key: " + sentinel),
            ("trace.jsonl", "{\"tag\":\"" + sentinel + "\"}"),
            ("harbor.log", "saved provider key " + sentinel),
        };
        IReadOnlyList<string> leaks = SecretSentinel.FindLeaks(sentinel, artifacts);
        await Assert.That(leaks.Count).IsEqualTo(artifacts.Length)
            .Because("the sentinel scaffold must flag every artifact shape that carries the raw key; got: "
                + string.Join(", ", leaks));

        var clean = new (string Artifact, string Text)[]
        {
            ("state-snapshot.json", "{\"auth\":{\"keyLength\":12,\"mask\":\"••••••••••••\"}}"),
            ("harbor.log", "saved provider key (length 12)"),
        };
        await Assert.That(SecretSentinel.FindLeaks(sentinel, clean)).IsEmpty()
            .Because("masked/length-only output must pass the sentinel check");
    }
}
