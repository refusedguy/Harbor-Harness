// UiFrameworkPollutionRules.cs — ADR-088 Phase 0 shrink-only anti-pollution
// ledger for the reusable Harbor.Ui.Framework* library.
//
// ADR-088 F7 retires the last two ledger rows: the generic framework now holds
// zero Harbor-specific files or top-level types. The detector, freeze tables,
// closure purity check and ledger comparison stay in place so no new Harbor
// type, domain assembly reference, forbidden project/package edge,
// InternalsVisibleTo friend or renderer/App closure edge can land. Synthetic
// controls prove the matcher still fires instead of leaving a green hole.

using System.Text.RegularExpressions;

namespace Harbor.Architecture.Tests;

/// <summary>Harbor-specificity detector for the generic framework source scan.</summary>
internal static class UiFrameworkPollutionProbe
{
    /// <summary>References to the Harbor domain facade or its contract models.</summary>
    private static readonly Regex HarborDomainReference = new(
        @"Harbor\.Abstractions(?:\.|\b)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>
    ///     Product vocabulary that makes a type Harbor-specific even when it
    ///     imports no Harbor namespace directly (slash commands, strings,
    ///     overlay ids, renderer widgets, state machines, ...).
    /// </summary>
    private static readonly Regex ProductVocabulary = new(
        @"\b(?:"
        + @"ChatDomainState|ChatAppMsg|ChatAppReducer|ChatAction|ChatKeyMap|EnterKeyPolicy|ChatRole|ChatLine|"
        + @"HarborUiState|HarborWorkspaceState|HarborAppMsg|HarborAppReducer|HarborChatReducer|HarborChatReducerPlugin|HarborUiStore|HarborEffect\w*|"
        + @"QuestionForm\w*|Mascot\w*|AgentPhase|AgentReducer|AgentEvent|AgentState|"
        + @"SessionId|SessionStatus\w*|SessionInfo|SessionTab|SessionTree\w*|SessionSidebar\w*|SessionList\w*|"
        + @"SessionFactory|SessionManager|SessionSwitcher|SessionLifecycle\w*|SessionGitTracker|SessionLog|"
        + @"SessionEventRouter|SessionContext|SessionReducer|SessionOptionalFactories|IChatViewBinder|"
        + @"WorktreeJump\w*|ProviderAuth\w*|ProviderPanel\w*|PluginPanel\w*|ProviderId|ModelRef|"
        + @"ToolCallState|ToolCallSnapshot|ToolCallKey|ToolCallProjection|ToolCallViewModel|"
        + @"OverlayIds|SlashCommand\w*|CommandSource|UiStrings\w*|HarborEnv|"
        + @"TuiEffect\w*|ITuiPanel\w*|PanelContext|PanelServices|IPanelProvider|IPanelRegistry|"
        + @"IPanelSessionGateway|IFileTreeLoader|IGitQuery|GitService|GitSessionInfo|FileTreeLoader|"
        + @"FileTreeSnapshot|PrCommentCard|Markup\w*|QuickSwitchSlots|StatusBarText|ShellStatus|"
        + @"SetupChecklist\w*|SkillFresh\w*|SubagentsModel|StatusProjector|StatusBarFacts|ChatColorSlot|"
        + @"ChatRolePresentation|ContextUsage|IAgentRunner|IApprovalCoordinator|"
        + @"UiState|DefaultUiProjector|UiScreenModel|UiHeaderModel|UiTranscriptModel|UiInputModel|"
        + @"UiStatusBarModel|UiRenderedLine|UiRevisionFingerprint|PanelRows|PanelExtractor\w*|"
        + @"PanelDescriptor\w*|ChatStreamingPresenter|ChatLineViewModel|ChatViewModelBase|SessionItemViewModel|"
        + @"StatusMappers|TokenUsageViewModel|IWorkspaceCommands|"
        + @"DiagnosticIssue|SessionStatusTracker|DiffPreview\w*"
        + @")\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>A declaration at column zero (all Ui.Framework files use file-scoped namespaces).</summary>
    private static readonly Regex TopLevelDeclaration = new(
        @"^(?:(?:public|internal|private|protected|sealed|abstract|static|partial|file|readonly|ref|unsafe|new|extern)\s+)*"
        + @"(?:(?:class|struct|interface|enum)\s+|record\s+(?:(?:class|struct)\s+)?)(?<name>[A-Za-z_][A-Za-z0-9_]*)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    internal static bool IsHarborSpecific(string repoRelativePath, string rawSource)
    {
        _ = repoRelativePath;
        string stripped = SourceScan.StripComments(rawSource);
        return HarborDomainReference.IsMatch(stripped) || ProductVocabulary.IsMatch(stripped);
    }

    internal static string[] TopLevelTypes(string rawSource)
    {
        string stripped = SourceScan.StripComments(rawSource);
        var names = new List<string>();

        foreach (string line in stripped.Split('\n'))
        {
            Match match = TopLevelDeclaration.Match(line);
            if (match.Success)
            {
                names.Add(match.Groups["name"].Value);
            }
        }

        names.Sort(StringComparer.Ordinal);
        return [.. names];
    }

    internal static Dictionary<string, string[]> CollectDebt(
        IEnumerable<(string Path, string Source)> files)
    {
        var result = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach ((string path, string source) in files)
        {
            if (!IsHarborSpecific(path, source))
            {
                continue;
            }

            string[] types = TopLevelTypes(source);
            if (types.Length > 0)
            {
                result[path] = types;
            }
        }

        return result;
    }

    internal static IReadOnlyList<UiTextSource> ReadCurrentSources(string root)
    {
        var files = new List<UiTextSource>();
        foreach (string csproj in RepoPaths.EnumerateSrcProjects())
        {
            string projectDir = Path.GetFileName(Path.GetDirectoryName(csproj)!);
            if (!projectDir.StartsWith("Harbor.Ui.Framework", StringComparison.Ordinal))
            {
                continue;
            }

            foreach (string file in RepoPaths.EnumerateCsFiles(projectDir))
            {
                string? source = SourceScan.TryReadAllText(file);
                if (source is not null)
                {
                    files.Add(new UiTextSource(SourceScan.Relative(file), source));
                }
            }
        }

        return files;
    }

    internal static readonly Regex ForbiddenGenericReference = new(
        @"^(?:Harbor\.Tui(?:\.|$)|Harbor\.Terminal(?:\.|$)|Harbor\.Ui\.App(?:\.|$)"
        + @"|Harbor\.Application$|Harbor\.AgentRuntime$|Harbor\.Hosting$|Harbor\.PolicyConfig$|Harbor\.SessionContext$"
        + @"|Avalonia(?:\.|$)|PresentationFramework$|PresentationCore$|WindowsBase$"
        + @"|System\.Windows(?:\.|$)|Microsoft\.UI\.Xaml(?:\.|$)|Microsoft\.Maui(?:\.|$)"
        + @"|Microsoft\.AspNetCore\.Components(?:\.|$))",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    internal static bool IsForbiddenGenericReference(string name) =>
        ForbiddenGenericReference.IsMatch(name);
}

/// <summary>One repo-relative source file, raw text, for detector controls.</summary>
internal readonly record struct UiTextSource(string Path, string Source);

/// <summary>
///     Shrink-only ledger and freeze rules for <c>src/Harbor.Ui.Framework*</c>:
///     no new Harbor-specific type, domain-assembly reference, forbidden
///     project/package edge or InternalsVisibleTo friend.
/// </summary>
public sealed class UiFrameworkPollutionRules
{
    internal static readonly Dictionary<string, string[]> FrozenProjectReferences = new(StringComparer.Ordinal)
    {
        ["Harbor.Ui.Framework"] =
        [
            "Harbor.Ui.Framework.Abstractions",
            "Harbor.Ui.Framework.Services",
            "Harbor.Ui.Framework.State",
            "Harbor.Ui.Framework.ViewModels",
        ],
        ["Harbor.Ui.Framework.Abstractions"] = [],
        ["Harbor.Ui.Framework.Rendering"] = ["Harbor.DesignSystem", "Harbor.Extensions"],
        ["Harbor.Ui.Framework.Services"] =
        [
            "Harbor.Ui.Framework.State",
            "Harbor.Ui.Framework.ViewModels",
        ],
        ["Harbor.Ui.Framework.State"] =
        [
            "Harbor.Ui.Framework.Rendering",
            "Harbor.Ui.Framework.ViewModels",
        ],
        ["Harbor.Ui.Framework.ViewModels"] = ["Harbor.Ui.Framework.Rendering"],
    };

    internal static readonly Dictionary<string, string[]> FrozenPackageReferences = new(StringComparer.Ordinal)
    {
        ["Harbor.Ui.Framework"] = [],
        ["Harbor.Ui.Framework.Abstractions"] = ["Microsoft.Extensions.Logging.Abstractions"],
        ["Harbor.Ui.Framework.Rendering"] = [],
        ["Harbor.Ui.Framework.Services"] = ["CSharpFunctionalExtensions"],
        ["Harbor.Ui.Framework.State"] =
            ["CSharpFunctionalExtensions", "Microsoft.Extensions.Logging.Abstractions"],
        ["Harbor.Ui.Framework.ViewModels"] = ["CommunityToolkit.Mvvm", "Microsoft.Extensions.Logging.Abstractions"],
    };

    internal static readonly Dictionary<string, (string[] Friends, string Reason)> FrozenInternalsVisibleTo =
        new(StringComparer.Ordinal)
        {
            ["Harbor.Ui.Framework"] =
            (
                Array.Empty<string>(),
                "Aggregator meta-package declares no InternalsVisibleTo friends; keep the friend list empty."
            ),
            ["Harbor.Ui.Framework.Abstractions"] =
            (
                Array.Empty<string>(),
                "ADR-088 F7 trimmed the stale pre-split desktop/contrib friends; no assembly needs internals from the generic contracts."
            ),
            ["Harbor.Ui.Framework.Rendering"] =
            (
                ["Harbor.Tui.CellForge", "Harbor.Tui.CellForge.Tests"],
                "Documented zero-allocation fast-path friends CellForge (RenderRange/BlockMath/SegWidth) and CellForge.Tests (ScreenBuffer internals/BlockMath/MarkdownBlockParser); new friends need ADR review."
            ),
            ["Harbor.Ui.Framework.Services"] =
            (
                Array.Empty<string>(),
                "ADR-088 F7 trimmed the stale pre-split desktop/contrib friends; the generic services declare no internals consumed elsewhere."
            ),
            ["Harbor.Ui.Framework.State"] =
            (
                Array.Empty<string>(),
                "ADR-088 F7 trimmed the stale pre-split desktop, contrib and test friends; the generic state engine exposes no internal contract across assemblies."
            ),
            ["Harbor.Ui.Framework.ViewModels"] =
            (
                Array.Empty<string>(),
                "ADR-088 F7 trimmed the stale pre-split desktop/contrib friends; the generic view-models declare no internals consumed elsewhere."
            ),
        };

    private static string RequireRoot() =>
        RepoPaths.RepoRoot ?? throw new InvalidOperationException(
            "Harbor.slnx not found above " + AppContext.BaseDirectory
            + " — the Ui.Framework pollution ledger reads the tree and cannot run without it.");

    [Test]
    public async Task NoNewHarborSpecificCode_EscapesTheLedger()
    {
        string root = RequireRoot();
        IReadOnlyList<UiTextSource> sources = UiFrameworkPollutionProbe.ReadCurrentSources(root);
        Dictionary<string, string[]> current = UiFrameworkPollutionProbe.CollectDebt(
            sources.Select(s => (s.Path, s.Source)));

        await Assert.That(sources.Count).IsGreaterThan(80)
            .Because($"the Ui.Framework source walk must see the surviving generic source set (>80 files); saw {sources.Count}");
        await Assert.That(UiFrameworkPollutionLedger.Rows).IsEmpty()
            .Because("ADR-088 F7 retires the shrink-only ledger: the generic library has zero Harbor-specific debt.");

        string offenses = string.Join(" | ", current.Select(kv => $"{kv.Key} [{string.Join(", ", kv.Value)}]"));
        await Assert.That(current.Count).IsEqualTo(0)
            .Because("Harbor-specific code in src/Harbor.Ui.Framework* is not allowed; move it to Harbor.Ui.App, "
                + "the CellForge widget layer or another owning project. Offending files: " + offenses);
    }

    [Test]
    public async Task Ledger_Rows_AreLiveAndStillHarborSpecific()
    {
        string root = RequireRoot();
        IReadOnlyList<UiTextSource> sources = UiFrameworkPollutionProbe.ReadCurrentSources(root);
        Dictionary<string, string[]> current = UiFrameworkPollutionProbe.CollectDebt(
            sources.Select(s => (s.Path, s.Source)));

        var stale = new List<string>();
        foreach (UiFrameworkDebtRow row in UiFrameworkPollutionLedger.Rows)
        {
            string fullPath = Path.Combine(root, row.File.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(fullPath))
            {
                stale.Add($"{row.File}: file no longer exists — drop the row");
                continue;
            }

            if (!current.TryGetValue(row.File, out string[]? actualTypes))
            {
                stale.Add($"{row.File}: no longer detected as Harbor-specific — drop the row");
                continue;
            }

            foreach (string missing in row.Types.Where(t => !actualTypes.Contains(t, StringComparer.Ordinal)))
            {
                stale.Add($"{row.File}::{missing}: type moved or deleted — drop the type from the row");
            }
        }

        await Assert.That(stale).IsEmpty()
            .Because("the pollution ledger is shrink-only and bidirectional: removed/moved debt must be removed "
                + "from the ledger in the same PR. Stale rows: " + string.Join(" | ", stale));

        IReadOnlyList<string> reasonFailures = ExemptionReason.RowsWithoutAReason(
            "UiFrameworkPollutionLedger.Rows",
            UiFrameworkPollutionLedger.Rows.Select(r => (r.File, new ExemptionReason.Row(r.Reason, null))));
        await Assert.That(reasonFailures).IsEmpty()
            .Because(string.Join(Environment.NewLine, reasonFailures));
    }

    internal static bool IsAllowedGenericClosureProject(string name) =>
        string.Equals(name, "Harbor.Extensions", StringComparison.Ordinal)
        || string.Equals(name, "Harbor.DesignSystem", StringComparison.Ordinal)
        || name.StartsWith("Harbor.Ui.Framework", StringComparison.Ordinal);

    internal static readonly string[] AllowedGenericTestClosureNames =
    [
        "Harbor.Abstractions",
        "Harbor.Abstractions.Contracts",
        "Harbor.DesignSystem",
        "Harbor.Extensions",
        "Harbor.TestKit.Support",
        "Harbor.Ui.Framework",
        "Harbor.Ui.Framework.Abstractions",
        "Harbor.Ui.Framework.Rendering",
        "Harbor.Ui.Framework.Services",
        "Harbor.Ui.Framework.State",
        "Harbor.Ui.Framework.Tests",
        "Harbor.Ui.Framework.ViewModels",
    ];

    internal static List<string> FindClosurePollution(
        string project,
        IReadOnlyDictionary<string, string[]> edges,
        Func<string, bool> allowed)
    {
        var findings = new List<string>();
        foreach (string dep in UiArchitectureProjectFacts.ClosureNames(project, edges))
        {
            if (!allowed(dep))
            {
                findings.Add($"{project} reaches forbidden project '{dep}'");
            }
        }

        return findings;
    }

    [Test]
    public async Task GenericFrameworkAndTests_Closure_IsDisjointFromRenderersAndUiApp()
    {
        string root = RequireRoot();
        var edges = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (string csproj in BuildGraphProbe.DiskCsprojs(root))
        {
            UiProjectFact fact = UiArchitectureProjectFacts.Read(csproj);
            edges[fact.Name] = fact.ProjectReferences;
        }

        await Assert.That(edges.ContainsKey("Harbor.Ui.Framework.Tests")).IsTrue()
            .Because("the generic test project is the headless compile/runtime proof and must stay on disk");

        var findings = new List<string>();
        foreach (string name in edges.Keys
                     .Where(n => n.StartsWith("Harbor.Ui.Framework", StringComparison.Ordinal)
                         && !string.Equals(n, "Harbor.Ui.Framework.Tests", StringComparison.Ordinal))
                     .OrderBy(n => n, StringComparer.Ordinal))
        {
            findings.AddRange(FindClosurePollution(name, edges, IsAllowedGenericClosureProject));
        }

        findings.AddRange(FindClosurePollution(
            "Harbor.Ui.Framework.Tests",
            edges,
            name => AllowedGenericTestClosureNames.Contains(name, StringComparer.Ordinal)));

        await Assert.That(findings).IsEmpty()
            .Because("the generic framework and its test project must close over generic framework modules and minimal "
                + "Domain contracts only; no Harbor.Ui.App, TUI renderer, Terminal, Application or infrastructure project "
                + "may enter either closure. Findings: " + string.Join(" | ", findings));

        // Controls: the same predicate flags a planted App/TUI edge and accepts a clean generic edge.
        var polluted = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["Harbor.Ui.Framework.Tests"] = ["Harbor.Ui.Framework", "Harbor.Ui.App"],
            ["Harbor.Ui.Framework"] = [],
            ["Harbor.Ui.App"] = [],
        };
        List<string> pollutedFindings = FindClosurePollution(
            "Harbor.Ui.Framework.Tests", polluted, name => AllowedGenericTestClosureNames.Contains(name, StringComparer.Ordinal));
        await Assert.That(pollutedFindings.Count).IsEqualTo(1)
            .Because("a planted Harbor.Ui.App reference must be reported once, got: " + string.Join(" | ", pollutedFindings));

        var clean = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["Harbor.Ui.Framework.State"] = ["Harbor.Ui.Framework.Rendering", "Harbor.Ui.Framework.ViewModels"],
            ["Harbor.Ui.Framework.Rendering"] = ["Harbor.DesignSystem", "Harbor.Extensions"],
            ["Harbor.Ui.Framework.ViewModels"] = ["Harbor.Ui.Framework.Rendering"],
            ["Harbor.DesignSystem"] = [],
            ["Harbor.Extensions"] = [],
        };
        await Assert.That(FindClosurePollution("Harbor.Ui.Framework.State", clean, IsAllowedGenericClosureProject)).IsEmpty()
            .Because("the allowed generic closure must stay quiet");
    }

    [Test]
    public async Task Detector_FiresOnPlantedHarborSpecificCode_AndStaysQuietOnGenericCode()
    {
        // Positive controls: domain namespace reference and product marker vocabulary.
        await Assert.That(UiFrameworkPollutionProbe.IsHarborSpecific(
                "src/Harbor.Ui.Framework.State/Probe.cs",
                "using Harbor.Abstractions.Models;\npublic sealed record ProbeState;"))
            .IsTrue().Because("a Harbor.Abstractions reference is Harbor-specific pollution");

        await Assert.That(UiFrameworkPollutionProbe.IsHarborSpecific(
                "src/Harbor.Ui.Framework.Services/Probe.cs",
                "public sealed record OverlayIds;"))
            .IsTrue().Because("product vocabulary (OverlayIds) is Harbor-specific even without a using");

        await Assert.That(UiFrameworkPollutionProbe.IsHarborSpecific(
                "src/Harbor.Ui.Framework.State/Probe.cs",
                "public sealed record HarborWorkspaceState;"))
            .IsTrue().Because("the Harbor workspace slice belongs in Harbor.Ui.App, not the generic shell");

        // Negative controls: generic primitives, comments and the allowed helper leaf.
        await Assert.That(UiFrameworkPollutionProbe.IsHarborSpecific(
                "src/Harbor.Ui.Framework.Rendering/Probe.cs",
                "public readonly record struct Cell(int X);\npublic sealed class ScreenBuffer {}"))
            .IsFalse().Because("generic cell/screen primitives must not be classified as Harbor-specific");

        await Assert.That(UiFrameworkPollutionProbe.IsHarborSpecific(
                "src/Harbor.Ui.Framework.Rendering/Probe.cs",
                "// Harbor.Abstractions AgentEvent SessionInfo — prose only\npublic sealed record GenericBlock;"))
            .IsFalse().Because("comments must not trip the detector");

        await Assert.That(UiFrameworkPollutionProbe.IsHarborSpecific(
                "src/Harbor.Ui.Framework.State/Probe.cs",
                "using Harbor.Extensions;\nusing Harbor.DesignSystem;\npublic sealed record FrameworkUiState;"))
            .IsFalse().Because("Harbor.Extensions and Harbor.DesignSystem are the allowed generic leaves");

        string[] plantedTypes = UiFrameworkPollutionProbe.TopLevelTypes(
            "public sealed record First;\n    private sealed class Nested {}\npublic interface ISecond {}");
        await Assert.That(plantedTypes.SequenceEqual(new[] { "First", "ISecond" }, StringComparer.Ordinal)).IsTrue()
            .Because("the type parser must see top-level declarations only, sorted: got " + string.Join(", ", plantedTypes));
    }

    [Test]
    public async Task ProjectAndPackageReferences_AreFrozenAgainstForbiddenEdges()
    {
        IReadOnlyList<UiProjectFact> projects = RepoPaths.EnumerateSrcProjects()
            .Where(p => Path.GetFileName(Path.GetDirectoryName(p)!).StartsWith("Harbor.Ui.Framework", StringComparison.Ordinal))
            .Select(UiArchitectureProjectFacts.Read)
            .OrderBy(p => p.Name, StringComparer.Ordinal)
            .ToList();

        await Assert.That(projects.Count).IsEqualTo(FrozenProjectReferences.Count)
            .Because("every src/Harbor.Ui.Framework* project must be in the freeze table; add one row deliberately");

        var findings = new List<string>();
        foreach (UiProjectFact project in projects)
        {
            if (!FrozenProjectReferences.TryGetValue(project.Name, out string[]? allowedRefs))
            {
                findings.Add($"{project.Name}: not in FrozenProjectReferences");
            }
            else if (!project.ProjectReferences.SequenceEqual(allowedRefs.Order(StringComparer.Ordinal), StringComparer.Ordinal))
            {
                findings.Add($"{project.Name}: ProjectReferences [{string.Join(", ", project.ProjectReferences)}] "
                    + $"!= frozen [{string.Join(", ", allowedRefs.Order(StringComparer.Ordinal))}]");
            }

            if (!FrozenPackageReferences.TryGetValue(project.Name, out string[]? allowedPackages))
            {
                findings.Add($"{project.Name}: not in FrozenPackageReferences");
            }
            else if (!project.PackageReferences.SequenceEqual(allowedPackages.Order(StringComparer.Ordinal), StringComparer.Ordinal))
            {
                findings.Add($"{project.Name}: PackageReferences [{string.Join(", ", project.PackageReferences)}] "
                    + $"!= frozen [{string.Join(", ", allowedPackages.Order(StringComparer.Ordinal))}]");
            }

            foreach (string reference in project.ProjectReferences.Concat(project.PackageReferences)
                         .Where(UiFrameworkPollutionProbe.IsForbiddenGenericReference))
            {
                findings.Add($"{project.Name}: forbidden generic-library reference '{reference}'");
            }
        }

        foreach (string stale in FrozenProjectReferences.Keys.Where(k => projects.All(p => p.Name != k)))
        {
            findings.Add($"{stale}: stale FrozenProjectReferences row — project no longer exists");
        }

        await Assert.That(findings).IsEmpty()
            .Because("src/Harbor.Ui.Framework* references are frozen for ADR-088 Phase 0; "
                + "no new repo/package edge may land before the migration, and a removed edge drops its ledger row. "
                + string.Join(" | ", findings));

        // Matcher controls: forbidden edges fire; allowed generic leaves stay quiet.
        await Assert.That(UiFrameworkPollutionProbe.IsForbiddenGenericReference("Harbor.Tui.CellForge")).IsTrue();
        await Assert.That(UiFrameworkPollutionProbe.IsForbiddenGenericReference("Harbor.Application")).IsTrue();
        await Assert.That(UiFrameworkPollutionProbe.IsForbiddenGenericReference("Harbor.AgentRuntime")).IsTrue();
        await Assert.That(UiFrameworkPollutionProbe.IsForbiddenGenericReference("Avalonia.Wpf")).IsTrue();
        await Assert.That(UiFrameworkPollutionProbe.IsForbiddenGenericReference("Harbor.Ui.App")).IsTrue();
        await Assert.That(UiFrameworkPollutionProbe.IsForbiddenGenericReference("Harbor.Extensions")).IsFalse();
        await Assert.That(UiFrameworkPollutionProbe.IsForbiddenGenericReference("Harbor.DesignSystem")).IsFalse();
    }

    [Test]
    public async Task InternalsVisibleTo_FriendLists_AreFrozen()
    {
        IReadOnlyList<UiProjectFact> projects = RepoPaths.EnumerateSrcProjects()
            .Where(p => Path.GetFileName(Path.GetDirectoryName(p)!).StartsWith("Harbor.Ui.Framework", StringComparison.Ordinal))
            .Select(UiArchitectureProjectFacts.Read)
            .OrderBy(p => p.Name, StringComparer.Ordinal)
            .ToList();

        var findings = new List<string>();
        foreach (UiProjectFact project in projects)
        {
            if (!FrozenInternalsVisibleTo.TryGetValue(project.Name, out (string[] Friends, string Reason) expected))
            {
                findings.Add($"{project.Name}: not in FrozenInternalsVisibleTo");
                continue;
            }

            findings.AddRange(UiArchitectureProjectFacts.FindIvTDrift(
                project.Name, project.InternalsVisibleTo, expected.Friends));
        }

        foreach (string stale in FrozenInternalsVisibleTo.Keys.Where(k => projects.All(p => p.Name != k)))
        {
            findings.Add($"{stale}: stale FrozenInternalsVisibleTo row — project no longer exists");
        }

        IReadOnlyList<string> reasons = ExemptionReason.RowsWithoutAReason(
            "FrozenInternalsVisibleTo",
            FrozenInternalsVisibleTo.Select(kv => (kv.Key, new ExemptionReason.Row(kv.Value.Reason, null))));

        await Assert.That(findings).IsEmpty()
            .Because("InternalsVisibleTo friends are an API/permission edge; the generic library's lists are frozen "
                + "and only shrink in ADR-088 F7. " + string.Join(" | ", findings));
        await Assert.That(reasons).IsEmpty().Because(string.Join(Environment.NewLine, reasons));

        // Control: a planted new friend is reported; an allowed subset is clean.
        List<string> planted = UiArchitectureProjectFacts.FindIvTDrift(
            "Harbor.Ui.Framework.State",
            ["Harbor.App.Avalonia", "Harbor.Ui.App", "Harbor.Tui.CellForge"],
            ["Harbor.App.Avalonia"]);
        await Assert.That(planted.Count).IsEqualTo(2)
            .Because("two planted extra friends must be reported, got: " + string.Join(" | ", planted));
        await Assert.That(planted.Any(p => p.Contains("Harbor.Ui.App", StringComparison.Ordinal))).IsTrue()
            .Because("the planted Harbor.Ui.App friend must be named by the guard");
    }
}
