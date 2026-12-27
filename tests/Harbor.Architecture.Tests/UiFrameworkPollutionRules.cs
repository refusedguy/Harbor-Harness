// UiFrameworkPollutionRules.cs — ADR-088 Phase 0 shrink-only anti-pollution
// ledger for the reusable Harbor.Ui.Framework* library.
//
// Today's tree is not generic: the live inventory has 122 files and 202
// top-level Harbor-specific types under src/Harbor.Ui.Framework*. Moving them
// is the F1-F7 phases; Phase 0 freezes the debt so no new Harbor type, domain
// assembly reference, forbidden project/package edge or InternalsVisibleTo
// friend can land before the migration. Every ledger row names the exact file,
// exact top-level types and why the debt exists; removing or moving a type
// requires removing its row in the same PR. The detector, freeze tables and
// ledger comparison are driven by synthetic controls too, so a matcher that
// silently stops matching fails here instead of leaving a green hole.

using System.Text.RegularExpressions;

namespace Harbor.Architecture.Tests;

/// <summary>Harbor-specificity detector for the generic framework source scan.</summary>
internal static class UiFrameworkPollutionProbe
{
    internal const string ProjectionProject = "Harbor.Ui.Framework.Projection";
    internal const string SessionsProject = "Harbor.Ui.Framework.Sessions";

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
        + @"QuestionForm\w*|Mascot\w*|AgentPhase|AgentReducer|AgentEvent|AgentState|"
        + @"SessionId|SessionStatus\w*|SessionInfo|SessionTab|SessionTree\w*|SessionSidebar\w*|SessionList\w*|"
        + @"SessionFactory|SessionManager|SessionSwitcher|SessionLifecycle\w*|SessionGitTracker|SessionLog|"
        + @"SessionEventRouter|SessionContext|SessionReducer|SessionOptionalFactories|IChatViewBinder|"
        + @"WorktreeJump\w*|ProviderAuth\w*|ProviderPanel\w*|PluginPanel\w*|ProviderId|ModelRef|"
        + @"ToolCallState|ToolCallSnapshot|ToolCallKey|ToolCallProjection|ToolCallViewModel|"
        + @"OverlayIds|SlashCommand\w*|CommandSource|UiStrings\w*|HarborEnv|"
        + @"TuiEffect\w*|TuiPanel\w*|ITuiPanel\w*|PanelContext|PanelServices|IPanelProvider|IPanelRegistry|"
        + @"IPanelSessionGateway|IFileTreeLoader|IGitQuery|GitService|GitSessionInfo|FileTreeLoader|"
        + @"FileTreeSnapshot|PrCommentCard|Markup\w*|QuickSwitchSlots|StatusBarText|ShellStatus|"
        + @"SetupChecklist\w*|SkillFreshness\w*|SubagentsModel|StatusProjector|StatusBarFacts|ChatColorSlot|"
        + @"ChatRolePresentation|ContextUsage|IAgentRunner|IApprovalCoordinator|"
        + @"UiState|UiStore|DefaultUiProjector|UiScreenModel|UiHeaderModel|UiTranscriptModel|UiInputModel|"
        + @"UiStatusBarModel|UiRenderedLine|UiRevisionFingerprint|PanelRows|PanelExtractor\w*|"
        + @"PanelDescriptor\w*|ChatStreamingPresenter|ChatLineViewModel|ChatViewModelBase|SessionItemViewModel|"
        + @"StatusMappers|TokenUsageViewModel|StoreSubscriberViewModel|IWorkspaceCommands|"
        + @"DiagnosticIssue|SessionStatusTracker|DiffPreview\w*"
        + @")\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>A declaration at column zero (all Ui.Framework files use file-scoped namespaces).</summary>
    private static readonly Regex TopLevelDeclaration = new(
        @"^(?:(?:public|internal|private|protected|sealed|abstract|static|partial|file|readonly|ref|unsafe|new|extern)\s+)*"
        + @"(?:(?:class|struct|interface|enum)\s+|record\s+(?:(?:class|struct)\s+)?)(?<name>[A-Za-z_][A-Za-z0-9_]*)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    internal static string ProjectOf(string repoRelativePath)
    {
        string normalized = repoRelativePath.Replace('\\', '/');
        const string Prefix = "src/";
        if (!normalized.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return string.Empty;
        }

        int slash = normalized.IndexOf('/', Prefix.Length);
        return slash < 0 ? normalized[Prefix.Length..] : normalized[Prefix.Length..slash];
    }

    internal static bool IsHarborSpecific(string repoRelativePath, string rawSource)
    {
        string project = ProjectOf(repoRelativePath);
        if (project is ProjectionProject or SessionsProject)
        {
            return true;
        }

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
            "Harbor.Ui.Framework.Projection",
            "Harbor.Ui.Framework.Services",
            "Harbor.Ui.Framework.Sessions",
            "Harbor.Ui.Framework.State",
            "Harbor.Ui.Framework.ViewModels",
        ],
        ["Harbor.Ui.Framework.Abstractions"] = ["Harbor.Abstractions", "Harbor.Extensions"],
        ["Harbor.Ui.Framework.Projection"] =
        [
            "Harbor.Abstractions",
            "Harbor.DesignSystem",
            "Harbor.Extensions",
            "Harbor.Ui.Framework.Abstractions",
            "Harbor.Ui.Framework.State",
        ],
        ["Harbor.Ui.Framework.Rendering"] = ["Harbor.Abstractions.Contracts", "Harbor.DesignSystem", "Harbor.Extensions"],
        ["Harbor.Ui.Framework.Services"] =
        [
            "Harbor.Abstractions",
            "Harbor.Extensions",
            "Harbor.Ui.Framework.Abstractions",
            "Harbor.Ui.Framework.State",
        ],
        ["Harbor.Ui.Framework.Sessions"] =
        [
            "Harbor.Abstractions",
            "Harbor.Extensions",
            "Harbor.Ui.Framework.Abstractions",
            "Harbor.Ui.Framework.Services",
            "Harbor.Ui.Framework.State",
            "Harbor.Ui.Framework.ViewModels",
        ],
        ["Harbor.Ui.Framework.State"] =
        [
            "Harbor.Abstractions",
            "Harbor.Extensions",
            "Harbor.Ui.Framework.Abstractions",
            "Harbor.Ui.Framework.Rendering",
        ],
        ["Harbor.Ui.Framework.ViewModels"] =
        [
            "Harbor.Abstractions",
            "Harbor.Ui.Framework.Abstractions",
            "Harbor.Ui.Framework.Rendering",
            "Harbor.Ui.Framework.Services",
            "Harbor.Ui.Framework.State",
        ],
    };

    internal static readonly Dictionary<string, string[]> FrozenPackageReferences = new(StringComparer.Ordinal)
    {
        ["Harbor.Ui.Framework"] = [],
        ["Harbor.Ui.Framework.Abstractions"] = ["Microsoft.Extensions.Logging.Abstractions"],
        ["Harbor.Ui.Framework.Projection"] = ["Microsoft.Extensions.Logging.Abstractions"],
        ["Harbor.Ui.Framework.Rendering"] = [],
        ["Harbor.Ui.Framework.Services"] = ["Microsoft.Extensions.Logging.Abstractions"],
        ["Harbor.Ui.Framework.Sessions"] = ["CSharpFunctionalExtensions", "Microsoft.Extensions.Logging.Abstractions"],
        ["Harbor.Ui.Framework.State"] =
            ["CommunityToolkit.Mvvm", "CSharpFunctionalExtensions", "Microsoft.Extensions.Logging.Abstractions"],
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
                [
                    "Harbor.App.Avalonia", "Harbor.App.Avalonia.Tests", "Harbor.App.Blazor", "Harbor.App.Cli",
                    "Harbor.App.Maui", "Harbor.App.Wpf", "Harbor.E2E.App.Avalonia", "Harbor.Tui.RazorConsole",
                    "Harbor.Tui.Termina", "Harbor.Tui.TerminalGui",
                ],
                "Legacy pre-split desktop and contrib friend list on the generic contracts; trim to documented friends in ADR-088 F7."
            ),
            ["Harbor.Ui.Framework.Projection"] =
            (
                [
                    "Harbor.App.Avalonia", "Harbor.App.Avalonia.Tests", "Harbor.App.Blazor", "Harbor.App.Cli",
                    "Harbor.App.Maui", "Harbor.App.Wpf", "Harbor.E2E.App.Avalonia", "Harbor.Tui.RazorConsole",
                    "Harbor.Tui.Termina", "Harbor.Tui.TerminalGui",
                ],
                "Legacy pre-split desktop and contrib friend list; the project retires with the F3 projection move."
            ),
            ["Harbor.Ui.Framework.Rendering"] =
            (
                ["Harbor.Tui.CellForge", "Harbor.Tui.CellForge.Engine", "Harbor.Tui.CellForge.Tests"],
                "Documented zero-allocation fast-path friends CellForge, Engine and CellForge.Tests; new friends need ADR review."
            ),
            ["Harbor.Ui.Framework.Services"] =
            (
                [
                    "Harbor.App.Avalonia", "Harbor.App.Avalonia.Tests", "Harbor.App.Blazor", "Harbor.App.Cli",
                    "Harbor.App.Maui", "Harbor.App.Wpf", "Harbor.E2E.App.Avalonia", "Harbor.Tui.RazorConsole",
                    "Harbor.Tui.Termina", "Harbor.Tui.TerminalGui",
                ],
                "Legacy pre-split desktop and contrib friend list on the generic services; trim to documented friends in ADR-088 F7."
            ),
            ["Harbor.Ui.Framework.Sessions"] =
            (
                [
                    "Harbor.App.Avalonia", "Harbor.App.Avalonia.Tests", "Harbor.App.Blazor", "Harbor.App.Cli",
                    "Harbor.App.Maui", "Harbor.App.Wpf", "Harbor.E2E.App.Avalonia", "Harbor.Tui.RazorConsole",
                    "Harbor.Tui.Termina", "Harbor.Tui.TerminalGui",
                ],
                "Legacy pre-split desktop and contrib friend list; the project moves to Harbor.Ui.App.Sessions in ADR-088 F2."
            ),
            ["Harbor.Ui.Framework.State"] =
            (
                [
                    "Harbor.App.Avalonia", "Harbor.App.Avalonia.Tests", "Harbor.App.Blazor", "Harbor.App.Cli",
                    "Harbor.App.Maui", "Harbor.App.Wpf", "Harbor.E2E.App.Avalonia", "Harbor.Tui.RazorConsole",
                    "Harbor.Tui.SpectreTui", "Harbor.Tui.Termina", "Harbor.Tui.TerminalGui", "Harbor.Tui.Tests",
                    "Harbor.Ui.Framework.Sessions",
                ],
                "Legacy pre-split desktop, contrib and test friends plus the Sessions sibling; trim in ADR-088 F5/F7."
            ),
            ["Harbor.Ui.Framework.ViewModels"] =
            (
                [
                    "Harbor.App.Avalonia", "Harbor.App.Avalonia.Tests", "Harbor.App.Blazor", "Harbor.App.Cli",
                    "Harbor.App.Maui", "Harbor.App.Wpf", "Harbor.E2E.App.Avalonia", "Harbor.Tui.RazorConsole",
                    "Harbor.Tui.Termina", "Harbor.Tui.TerminalGui",
                ],
                "Legacy pre-split desktop and contrib friend list on the generic view-models; trim to documented friends in ADR-088 F7."
            ),
        };

    private static string RequireRoot() =>
        RepoPaths.RepoRoot ?? throw new InvalidOperationException(
            "Harbor.slnx not found above " + AppContext.BaseDirectory
            + " — the Ui.Framework pollution ledger reads the tree and cannot run without it.");

    private static Dictionary<string, string[]> LedgerByFile()
    {
        var duplicates = UiFrameworkPollutionLedger.Rows
            .GroupBy(r => r.File, StringComparer.Ordinal)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToList();
        if (duplicates.Count > 0)
        {
            throw new InvalidOperationException("duplicate ledger files: " + string.Join(", ", duplicates));
        }

        return UiFrameworkPollutionLedger.Rows.ToDictionary(r => r.File, r => r.Types, StringComparer.Ordinal);
    }

    [Test]
    public async Task NoNewHarborSpecificCode_EscapesTheLedger()
    {
        string root = RequireRoot();
        IReadOnlyList<UiTextSource> sources = UiFrameworkPollutionProbe.ReadCurrentSources(root);
        Dictionary<string, string[]> current = UiFrameworkPollutionProbe.CollectDebt(
            sources.Select(s => (s.Path, s.Source)));
        Dictionary<string, string[]> ledger = LedgerByFile();

        await Assert.That(sources.Count).IsGreaterThan(100)
            .Because($"the Ui.Framework source walk must see >100 files; saw {sources.Count}");
        await Assert.That(current.Count).IsGreaterThanOrEqualTo(100)
            .Because($"the Harbor-specificity detector must see the frozen debt (122 files today); saw {current.Count}");
        await Assert.That(current.Values.Sum(t => t.Length)).IsGreaterThanOrEqualTo(150)
            .Because("the detector must still find the Harbor-specific types in the frozen ledger");

        var unlistedFiles = current.Keys
            .Where(file => !ledger.ContainsKey(file))
            .OrderBy(f => f, StringComparer.Ordinal)
            .Select(f => $"{f} [{string.Join(", ", current[f])}]")
            .ToList();
        await Assert.That(unlistedFiles).IsEmpty()
            .Because("new Harbor-specific code in src/Harbor.Ui.Framework* is not allowed; move it to the owning "
                + "new project (Harbor.Ui.App or the CellForge widget layer) or add a reviewed ledger row only "
                + "when the debt is real. Unlisted: " + string.Join(" | ", unlistedFiles));

        var unlistedTypes = new List<string>();
        foreach ((string file, string[] actualTypes) in current.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            if (!ledger.TryGetValue(file, out string[]? ledgered))
            {
                continue;
            }

            foreach (string type in actualTypes.Where(t => !ledgered.Contains(t, StringComparer.Ordinal)))
            {
                unlistedTypes.Add($"{file}::{type}");
            }
        }

        await Assert.That(unlistedTypes).IsEmpty()
            .Because("a new Harbor-specific top-level type in a ledgered file must be listed and reviewed; "
                + "unlisted: " + string.Join(", ", unlistedTypes));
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

    [Test]
    public async Task Detector_FiresOnPlantedHarborSpecificCode_AndStaysQuietOnGenericCode()
    {
        // Positive controls: domain namespace reference, marker vocabulary, and a
        // type in a project the ADR moves wholesale (Projection/Sessions).
        await Assert.That(UiFrameworkPollutionProbe.IsHarborSpecific(
                "src/Harbor.Ui.Framework.State/Probe.cs",
                "using Harbor.Abstractions.Models;\npublic sealed record ProbeState;"))
            .IsTrue().Because("a Harbor.Abstractions reference is Harbor-specific pollution");

        await Assert.That(UiFrameworkPollutionProbe.IsHarborSpecific(
                "src/Harbor.Ui.Framework.Services/Probe.cs",
                "public sealed record OverlayIds;"))
            .IsTrue().Because("product vocabulary (OverlayIds) is Harbor-specific even without a using");

        await Assert.That(UiFrameworkPollutionProbe.IsHarborSpecific(
                "src/Harbor.Ui.Framework.Projection/Projection/Probe.cs",
                "public sealed record GenericScreenModel;"))
            .IsTrue().Because("the whole Projection project is frozen debt in the ledger");

        await Assert.That(UiFrameworkPollutionProbe.IsHarborSpecific(
                "src/Harbor.Ui.Framework.Sessions/Sessions/Probe.cs",
                "public sealed record GenericSessionModel;"))
            .IsTrue().Because("the whole Sessions project is frozen debt in the ledger");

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
