// UiAppLayerBoundaryRules.cs — ADR-088 boundary for Harbor.Ui.App*.
// The project was added by ADR-088 F1 and now holds Harbor services, session
// orchestration (F2) and the projection layer (F3); the rules discover src/Harbor.Ui.App* by
// directory name, fail if the live project disappears from discovery, and
// planted synthetic project graphs and synthetic sources prove every rule can
// fire while today's tree stays green.

using System.Text.RegularExpressions;

namespace Harbor.Architecture.Tests;

internal sealed record UiBoundaryViolation(string Project, string Rule, string Detail);

internal static class UiAppBoundaryProbe
{
    internal static readonly string[] AllowedDomainProjectReferences =
    [
        "Harbor.Abstractions",
        "Harbor.Abstractions.Contracts",
        "Harbor.Diagnostics.Abstractions",
        "Harbor.Extensions",
        "Harbor.Ipc.Abstractions",
        "Harbor.DesignSystem",
    ];

    // ADR-088 keeps Harbor.Ui.App free of every renderer contract. An exception,
    // if ever needed, must be written here with a reason and be liveness-checked.
    internal static readonly Dictionary<string, string> AllowedTerminalReferenceExceptions = new(StringComparer.Ordinal);

    internal static readonly string[] ForbiddenPackagePrefixes =
    [
        "Avalonia",
        "PresentationFramework",
        "PresentationCore",
        "WindowsBase",
        "System.Windows",
        "Microsoft.UI.Xaml",
        "Microsoft.Maui",
        "Microsoft.AspNetCore.Components",
        "Mono.Android",
        "Xamarin.",
    ];

    private static readonly string[] ForbiddenProjectPrefixes =
    [
        "Harbor.Tui",
        "Harbor.Terminal",
        "Avalonia",
        "Harbor.Storage.",
        "Harbor.Providers.",
        "Harbor.Tools.",
        "Harbor.Plugins.",
        "Microsoft.UI.Xaml",
        "Microsoft.Maui",
        "Microsoft.AspNetCore.Components",
        "System.Windows",
    ];

    private static readonly string[] ForbiddenProjectExact =
    [
        "Harbor.Application",
        "Harbor.AgentRuntime",
        "Harbor.PolicyConfig",
        "Harbor.SessionContext",
        "Harbor.Hosting",
        "Harbor.Registries",
        "Harbor.Permissions",
        "Harbor.Hooks",
        "Harbor.Onboarding",
        "Harbor.ChangeTracking",
        "Harbor.Intelligence",
        "Harbor.Ipc.Client",
        "Harbor.Ipc.InProcess",
        "Harbor.Ipc.Server",
        "Harbor.Plugins.Abstractions",
    ];

    internal static readonly Regex ForbiddenSourceTypeReference = new(
        @"\b(?:"
        + @"Harbor\.Tui(?:\.[A-Za-z_]\w*)*|Harbor\.Terminal(?:\.[A-Za-z_]\w*)*|"
        + @"Avalonia(?:\.[A-Za-z_]\w*)*|System\.Windows(?:\.[A-Za-z_]\w*)*|"
        + @"Microsoft\.UI\.Xaml(?:\.[A-Za-z_]\w*)*|Microsoft\.AspNetCore\.Components(?:\.[A-Za-z_]\w*)*|"
        + @"Harbor\.Ui\.Framework\.Rendering\.(?:Cell|ScreenBuffer|Rect|BlockPaintContext|IChatBlock|CellDiff\w*)|"
        + @"ScreenBuffer|BlockPaintContext|IChatBlock|Cell|Rect"
        + @")\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    internal static bool IsForbiddenProjectReference(string reference)
    {
        if (AllowedTerminalReferenceExceptions.ContainsKey(reference))
        {
            return false;
        }

        if (ForbiddenProjectExact.Contains(reference, StringComparer.Ordinal))
        {
            return true;
        }

        return ForbiddenProjectPrefixes.Any(prefix => reference.StartsWith(prefix, StringComparison.Ordinal));
    }

    internal static bool IsAllowedProjectReference(string reference)
    {
        if (IsForbiddenProjectReference(reference))
        {
            return false;
        }

        if (AllowedDomainProjectReferences.Contains(reference, StringComparer.Ordinal))
        {
            return true;
        }

        return string.Equals(reference, "Harbor.Ui.Framework", StringComparison.Ordinal)
            || reference.StartsWith("Harbor.Ui.Framework.", StringComparison.Ordinal)
            || string.Equals(reference, "Harbor.Ui.App", StringComparison.Ordinal)
            || reference.StartsWith("Harbor.Ui.App.", StringComparison.Ordinal);
    }

    internal static bool IsForbiddenPackageReference(string package) =>
        ForbiddenPackagePrefixes.Any(prefix => package.StartsWith(prefix, StringComparison.Ordinal));

    internal static bool IsForbiddenClosureName(string projectName) =>
        projectName.StartsWith("Harbor.Tui", StringComparison.Ordinal)
        || projectName.StartsWith("Harbor.Terminal", StringComparison.Ordinal)
        || projectName.StartsWith("Avalonia", StringComparison.Ordinal)
        || projectName.StartsWith("System.Windows", StringComparison.Ordinal)
        || projectName.StartsWith("Microsoft.UI.Xaml", StringComparison.Ordinal)
        || projectName.StartsWith("Microsoft.Maui", StringComparison.Ordinal)
        || projectName.StartsWith("Microsoft.AspNetCore.Components", StringComparison.Ordinal);

    /// <summary>
    ///     ADR-088 Phase 5 headless replacement proof: the only accepted home
    ///     for a renderer-free adapter test. Its closure is Harbor.Ui.App,
    ///     Domain contracts and the generic Ui.Framework modules.
    /// </summary>
    internal const string HeadlessProofProject = "Harbor.Ui.App.Headless.Tests";

    internal static bool IsAllowedHeadlessProofClosure(string projectName) =>
        string.Equals(projectName, HeadlessProofProject, StringComparison.Ordinal)
        || string.Equals(projectName, "Harbor.Ui.App", StringComparison.Ordinal)
        || AllowedDomainProjectReferences.Contains(projectName, StringComparer.Ordinal)
        || projectName.StartsWith("Harbor.Ui.Framework", StringComparison.Ordinal);

    internal static List<UiBoundaryViolation> CheckProject(UiProjectFact project)
    {
        var findings = new List<UiBoundaryViolation>();

        if (project.IsPackable)
        {
            findings.Add(new UiBoundaryViolation(project.Name, "UI-APP-NOT-PACKABLE",
                "Harbor.Ui.App* must stay non-packable (ADR-088); product UI state is not a reusable package."));
        }

        foreach (string reference in project.ProjectReferences)
        {
            if (IsForbiddenProjectReference(reference))
            {
                findings.Add(new UiBoundaryViolation(project.Name, "UI-APP-FORBIDDEN-REFERENCE", reference));
            }
            else if (!IsAllowedProjectReference(reference))
            {
                findings.Add(new UiBoundaryViolation(project.Name, "UI-APP-UNALLOWED-REFERENCE",
                    reference + " is not in the ADR-088 allowed Domain/generic-framework reference set"));
            }
        }

        foreach (string package in project.PackageReferences.Where(IsForbiddenPackageReference))
        {
            findings.Add(new UiBoundaryViolation(project.Name, "UI-APP-FORBIDDEN-PACKAGE", package));
        }

        return findings;
    }

    internal static string BlankCommentsAndLiterals(string source)
    {
        string stripped = SourceScan.StripComments(source);
        stripped = Regex.Replace(stripped, "@\"(?:\"\"|[^\"])*\"", "\"\"");
        stripped = Regex.Replace(stripped, "\"(?:\\\\.|[^\"\\\\\\n])*\"", "\"\"");
        stripped = Regex.Replace(stripped, "'(?:\\\\.|[^'\\\\\\n])*'", "''");
        return stripped;
    }

    internal static List<UiBoundaryViolation> CheckSourceFile(string displayPath, string rawSource)
    {
        var findings = new List<UiBoundaryViolation>();
        string code = BlankCommentsAndLiterals(rawSource);
        foreach (Match match in ForbiddenSourceTypeReference.Matches(code))
        {
            findings.Add(new UiBoundaryViolation(displayPath, "UI-APP-FORBIDDEN-TYPE", match.Value));
        }

        return findings;
    }

    internal static List<UiBoundaryViolation> CheckClosure(
        string projectName,
        IReadOnlyDictionary<string, string[]> edges)
    {
        var findings = new List<UiBoundaryViolation>();
        foreach (string reached in UiArchitectureProjectFacts.ClosureNames(projectName, edges))
        {
            if (!string.Equals(reached, projectName, StringComparison.Ordinal) && IsForbiddenClosureName(reached))
            {
                findings.Add(new UiBoundaryViolation(projectName, "UI-APP-CLOSURE-LEAK", reached));
            }
        }

        return findings;
    }
}

/// <summary>Boundary guard for Harbor.Ui.App*.</summary>
public sealed class UiAppLayerBoundaryRules
{
    private static string RequireRoot() =>
        RepoPaths.RepoRoot ?? throw new InvalidOperationException(
            "Harbor.slnx not found above " + AppContext.BaseDirectory
            + " — the Ui.App boundary guard reads csproj files and cannot run without the checkout.");

    private static Dictionary<string, string[]> BuildSrcEdges()
    {
        var edges = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (string csproj in RepoPaths.EnumerateSrcProjects())
        {
            UiProjectFact fact = UiArchitectureProjectFacts.Read(csproj);
            edges[fact.Name] = fact.ProjectReferences;
        }

        return edges;
    }

    [Test]
    public async Task CurrentTree_UiAppProjects_AreInsideTheBoundary()
    {
        _ = RequireRoot();
        IReadOnlyList<UiProjectFact> projects = UiArchitectureProjectFacts.DiscoverUiAppProjects();
        Dictionary<string, string[]> edges = BuildSrcEdges();
        var findings = new List<UiBoundaryViolation>();

        await Assert.That(projects.Any(p => string.Equals(p.Name, "Harbor.Ui.App", StringComparison.Ordinal))).IsTrue()
            .Because("Harbor.Ui.App exists since ADR-088 F1; discovery losing it would make this guard vacuous");

        foreach (UiProjectFact project in projects)
        {
            findings.AddRange(UiAppBoundaryProbe.CheckProject(project));
            findings.AddRange(UiAppBoundaryProbe.CheckClosure(project.Name, edges));

            foreach (string file in RepoPaths.EnumerateCsFiles(project.Name))
            {
                string? source = SourceScan.TryReadAllText(file);
                if (source is not null)
                {
                    findings.AddRange(UiAppBoundaryProbe.CheckSourceFile(SourceScan.Relative(file), source));
                }
            }
        }

        await Assert.That(findings).IsEmpty()
            .Because("Harbor.Ui.App* must stay Presentation-only, renderer-free, non-packable and outside the "
                + "CellForge/TUI/GUI closure; violations: "
                + string.Join(" | ", findings.Select(f => $"{f.Project}: [{f.Rule}] {f.Detail}")));

        // Discovery controls: the predicate activates on the exact planned names
        // and does not swallow close neighbours.
        await Assert.That(UiArchitectureProjectFacts.IsUiAppProjectName("Harbor.Ui.App")).IsTrue();
        await Assert.That(UiArchitectureProjectFacts.IsUiAppProjectName("Harbor.Ui.App.Client")).IsTrue();
        await Assert.That(UiArchitectureProjectFacts.IsUiAppProjectName("Harbor.Ui.Apple")).IsFalse();
        await Assert.That(UiArchitectureProjectFacts.IsUiAppProjectName("Harbor.Ui.Framework")).IsFalse();
    }

    [Test]
    public async Task HeadlessProofTests_Closure_IsRendererFreeAndMinimal()
    {
        string root = RequireRoot();
        string csproj = Path.Combine(
            root, "tests", UiAppBoundaryProbe.HeadlessProofProject,
            UiAppBoundaryProbe.HeadlessProofProject + ".csproj");
        await Assert.That(File.Exists(csproj)).IsTrue()
            .Because("the ADR-088 Phase 5 headless proof project must stay on disk");

        Dictionary<string, string[]> edges = BuildSrcEdges();
        UiProjectFact headless = UiArchitectureProjectFacts.Read(csproj);
        edges[headless.Name] = headless.ProjectReferences;

        var findings = new List<string>();
        findings.AddRange(UiAppBoundaryProbe.CheckClosure(headless.Name, edges)
            .Select(v => $"{v.Rule}: {v.Detail}"));
        foreach (string reached in UiArchitectureProjectFacts.ClosureNames(headless.Name, edges)
                     .Where(n => !UiAppBoundaryProbe.IsAllowedHeadlessProofClosure(n)))
        {
            findings.Add($"UI-HEADLESS-CLOSURE: unexpected project '{reached}'");
        }

        string projectDir = Path.Combine(root, "tests", headless.Name);
        foreach (string file in Directory.GetFiles(projectDir, "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                || file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            {
                continue;
            }

            string? source = SourceScan.TryReadAllText(file);
            if (source is not null)
            {
                findings.AddRange(UiAppBoundaryProbe.CheckSourceFile(SourceScan.Relative(file), source)
                    .Select(v => $"{v.Rule}: {v.Detail}"));
            }
        }

        await Assert.That(findings).IsEmpty()
            .Because("the headless proof test closure must stay on Ui.App + generic framework/Domain/Ipc.Abstractions "
                + "and never reach CellForge/TUI/GUI types: " + string.Join(" | ", findings));

        var polluted = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            [UiAppBoundaryProbe.HeadlessProofProject] = ["Harbor.Ui.App"],
            ["Harbor.Ui.App"] = ["Harbor.Tui.CellForge"],
            ["Harbor.Tui.CellForge"] = [],
        };
        await Assert.That(UiArchitectureProjectFacts.ClosureNames(UiAppBoundaryProbe.HeadlessProofProject, polluted)
                .Any(n => !UiAppBoundaryProbe.IsAllowedHeadlessProofClosure(n))).IsTrue()
            .Because("a planted transitive CellForge edge must fail the headless closure proof");
    }

    [Test]
    public async Task ProjectBoundary_FiresOnPlantedTuiAndGuiReferences()
    {
        var good = new UiProjectFact(
            "Harbor.Ui.App",
            ["Harbor.Abstractions", "Harbor.Abstractions.Contracts", "Harbor.Extensions",
             "Harbor.Ipc.Abstractions", "Harbor.Ui.Framework", "Harbor.Ui.Framework.State"],
            [],
            [],
            IsPackable: false,
            HasExplicitNonPackableFlag: true);
        await Assert.That(UiAppBoundaryProbe.CheckProject(good)).IsEmpty()
            .Because("domain contracts, Ipc.Abstractions and generic Ui.Framework are allowed Ui.App references");

        var bad = new UiProjectFact(
            "Harbor.Ui.App",
            ["Harbor.Tui.CellForge", "Harbor.Terminal.Abstractions", "Harbor.Application",
             "Harbor.AgentRuntime", "Harbor.Hosting", "Harbor.Storage.Jsonl", "Harbor.Ipc.Client"],
            ["Avalonia.Wpf", "Microsoft.UI.Xaml"],
            [],
            IsPackable: true,
            HasExplicitNonPackableFlag: false);
        List<UiBoundaryViolation> findings = UiAppBoundaryProbe.CheckProject(bad);

        foreach (string forbidden in new[]
                 {
                     "Harbor.Tui.CellForge", "Harbor.Terminal.Abstractions", "Harbor.Application",
                     "Harbor.AgentRuntime", "Harbor.Hosting", "Harbor.Storage.Jsonl", "Harbor.Ipc.Client",
                     "Avalonia.Wpf", "Microsoft.UI.Xaml",
                 })
        {
            await Assert.That(findings.Any(f => f.Detail == forbidden)).IsTrue()
                .Because($"the planted forbidden reference '{forbidden}' must be reported; got: "
                    + string.Join(" | ", findings.Select(f => f.Detail)));
        }

        await Assert.That(findings.Any(f => f.Rule == "UI-APP-NOT-PACKABLE")).IsTrue()
            .Because("a packable Harbor.Ui.App project must be rejected");
    }

    [Test]
    public async Task SourceRule_FiresOnPlantedRendererAndGuiTypes_NotOnGenericOrComments()
    {
        const string planted = """
            using Harbor.Tui.CellForge;
            using Avalonia.Controls;
            public sealed class BadState {
                private ScreenBuffer _buffer = new();
                private Rect _rect;
                private Cell _cell;
                private Harbor.Terminal.Abstractions.SomeTerminalPort? _port;
            }
            """;
        List<UiBoundaryViolation> violations = UiAppBoundaryProbe.CheckSourceFile("src/Harbor.Ui.App/State/BadState.cs", planted);
        foreach (string token in new[] { "Harbor.Tui.CellForge", "Avalonia.Controls", "ScreenBuffer", "Rect", "Cell", "Harbor.Terminal" })
        {
            await Assert.That(violations.Any(v => v.Detail.Contains(token, StringComparison.Ordinal))).IsTrue()
                .Because($"the planted renderer/GUI type '{token}' must be reported; got: "
                    + string.Join(" | ", violations.Select(v => v.Detail)));
        }

        const string clean = """
            using Harbor.Extensions;
            public sealed record StateSlice(int Width, string Label)
            {
                // ScreenBuffer and Rect mentioned only in prose are not code.
                public static string Text => "Cell Rect";
            }
            """;
        await Assert.That(UiAppBoundaryProbe.CheckSourceFile("src/Harbor.Ui.App/State/Clean.cs", clean)).IsEmpty()
            .Because("comments, string literals and generic identifiers like Width must stay quiet");
    }

    [Test]
    public async Task ClosureProof_FiresOnIndirectTuiDependency_AndAcceptsAllowedChain()
    {
        Dictionary<string, string[]> planted = new(StringComparer.Ordinal)
        {
            ["Harbor.Ui.App"] = ["Harbor.Ui.Framework.State"],
            ["Harbor.Ui.Framework.State"] = ["Harbor.Tui.CellForge"],
            ["Harbor.Tui.CellForge"] = [],
        };
        List<UiBoundaryViolation> violations = UiAppBoundaryProbe.CheckClosure("Harbor.Ui.App", planted);
        await Assert.That(violations.Any(v => v.Detail == "Harbor.Tui.CellForge")).IsTrue()
            .Because("an indirect Ui.App -> Ui.Framework.State -> CellForge edge must fail the closure proof");

        Dictionary<string, string[]> clean = new(StringComparer.Ordinal)
        {
            ["Harbor.Ui.App"] = ["Harbor.Ui.Framework.State", "Harbor.Abstractions"],
            ["Harbor.Ui.Framework.State"] = ["Harbor.Extensions"],
            ["Harbor.Abstractions"] = [],
            ["Harbor.Extensions"] = [],
        };
        await Assert.That(UiAppBoundaryProbe.CheckClosure("Harbor.Ui.App", clean)).IsEmpty()
            .Because("a Domain + generic framework closure is the allowed shape");
    }
}
