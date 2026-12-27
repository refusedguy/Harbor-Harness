// UiRendererOwnershipRules.cs — ADR-088 Phase 0 boundary between the shipping
// CellForge renderer and the future Harbor.Tui.CellForge.UiDebug dev harness.
//
// Today UiDebug is a folder under src/Harbor.Tui.CellForge/UiDebug; Phase 1
// moves it to a non-packable Harbor.Tui.CellForge.UiDebug project. The guard
// stays green while the project is absent, activates when it appears, freezes
// the CellForge InternalsVisibleTo allowlist (the explicit friend table is the
// only permitted internals seam), and rejects any shipping reference back to
// the debug project. Synthetic controls prove each rule fires.

namespace Harbor.Architecture.Tests;

internal static class UiDebugBoundaryProbe
{
    internal const string CellForgeProject = "Harbor.Tui.CellForge";
    internal const string NestedUiDebugDirectory = "src/Harbor.Tui.CellForge/UiDebug";

    internal static List<string> FindShippingReferencesToUiDebug(
        string project,
        IEnumerable<string> references) =>
    [
        .. references
            .Where(r => UiArchitectureProjectFacts.IsUiDebugProjectName(r))
            .OrderBy(r => r, StringComparer.Ordinal)
            .Select(r => $"{project} references UiDebug project '{r}'")
    ];

    internal static List<string> FindPackagingViolations(UiProjectFact project)
    {
        var findings = new List<string>();
        if (!UiArchitectureProjectFacts.IsUiDebugProjectName(project.Name))
        {
            return findings;
        }

        if (project.IsPackable)
        {
            findings.Add($"{project.Name}: UiDebug must not be packable");
        }

        if (!project.HasExplicitNonPackableFlag)
        {
            findings.Add($"{project.Name}: csproj must declare <IsPackable>false</IsPackable>");
        }

        return findings;
    }

    internal static List<string> FindExtractionLeftovers(IEnumerable<string> nestedFiles) =>
    [
        .. nestedFiles
            .Where(f => f.Replace('\\', '/').StartsWith(NestedUiDebugDirectory + "/", StringComparison.Ordinal)
                        && f.EndsWith(".cs", StringComparison.Ordinal))
            .OrderBy(f => f, StringComparer.Ordinal)
            .Select(f => $"{f}: old UiDebug source still lives in Harbor.Tui.CellForge")
    ];
}

/// <summary>Shipping renderer versus UiDebug and the CellForge internals seam.</summary>
public sealed class UiRendererOwnershipRules
{
    internal static readonly string[] FrozenCellForgeInternalsVisibleTo =
    [
        "Harbor.App.Cli",
        "Harbor.App.Cli.Tests",
        "Harbor.Tui.CellForge.Tests",
    ];

    internal const string CellForgeIvTReason =
        "Existing CellForge friends used by the CLI host and tests; any future UiDebug friend must be added here explicitly.";

    private static string RequireRoot() =>
        RepoPaths.RepoRoot ?? throw new InvalidOperationException(
            "Harbor.slnx not found above " + AppContext.BaseDirectory
            + " — the UiDebug ownership guard reads csproj files and cannot run without the checkout.");

    private static IEnumerable<UiProjectFact> EnumerateSrcFacts() =>
        RepoPaths.EnumerateSrcProjects().Select(UiArchitectureProjectFacts.Read);

    [Test]
    public async Task CellForge_DoesNotReferenceUiDebug_AndItsInternalsVisibleToIsFrozen()
    {
        _ = RequireRoot();
        IReadOnlyList<UiProjectFact> projects = EnumerateSrcFacts().OrderBy(p => p.Name, StringComparer.Ordinal).ToList();
        UiProjectFact? cellForge = projects.FirstOrDefault(p => p.Name == UiDebugBoundaryProbe.CellForgeProject);
        await Assert.That(cellForge).IsNotNull()
            .Because("Harbor.Tui.CellForge must remain a src project for this boundary to have a subject");

        var findings = new List<string>();
        findings.AddRange(UiDebugBoundaryProbe.FindShippingReferencesToUiDebug(
            cellForge!.Name, cellForge.ProjectReferences));

        foreach (UiProjectFact project in projects.Where(p =>
                     p.Name.StartsWith("Harbor.Ui.Framework", StringComparison.Ordinal)
                     || UiArchitectureProjectFacts.IsUiAppProjectName(p.Name)))
        {
            findings.AddRange(UiDebugBoundaryProbe.FindShippingReferencesToUiDebug(
                project.Name, project.ProjectReferences));
        }

        findings.AddRange(UiArchitectureProjectFacts.FindIvTDrift(
            cellForge.Name, cellForge.InternalsVisibleTo, FrozenCellForgeInternalsVisibleTo));

        // The compiled shipping assembly must not carry a UiDebug AssemblyRef
        // either; today no UiDebug assembly exists, so this guard activates with
        // the extraction.
        IReadOnlyDictionary<string, Assembly> loaded = ArchitectureTestHelpers.LoadHarborAssemblies();
        if (loaded.TryGetValue(cellForge.Name, out Assembly? cellForgeAssembly))
        {
            foreach (string reference in ArchitectureTestHelpers.GetReferencedAssemblyNames(cellForgeAssembly)
                         .Where(UiArchitectureProjectFacts.IsUiDebugProjectName))
            {
                findings.Add($"{cellForge.Name} assembly references UiDebug assembly '{reference}'");
            }
        }

        await Assert.That(findings).IsEmpty()
            .Because("the shipping CellForge project and assembly must not reference UiDebug, and its "
                + "InternalsVisibleTo friends are an explicit allowlist: " + string.Join(" | ", findings));

        IReadOnlyList<string> reason = ExemptionReason.RowsWithoutAReason(
            "FrozenCellForgeInternalsVisibleTo",
            new (string Key, ExemptionReason.Row Row)[]
            {
                ("Harbor.Tui.CellForge", new ExemptionReason.Row(CellForgeIvTReason, null)),
            });
        await Assert.That(reason).IsEmpty().Because(string.Join(Environment.NewLine, reason));
    }

    [Test]
    public async Task UiDebugSource_HasASingleDiscoverableHome()
    {
        string root = RequireRoot();
        string nestedDir = Path.Combine(root, UiDebugBoundaryProbe.NestedUiDebugDirectory.Replace('/', Path.DirectorySeparatorChar));
        int nestedCount = Directory.Exists(nestedDir)
            ? Directory.GetFiles(nestedDir, "*.cs", SearchOption.AllDirectories).Length
            : 0;

        IReadOnlyList<UiProjectFact> debugProjects = UiArchitectureProjectFacts.DiscoverUiDebugProjects();
        int projectFiles = debugProjects.Sum(p => Directory.GetFiles(
            Path.Combine(root, "src", p.Name), "*.cs", SearchOption.AllDirectories).Length);

        await Assert.That(nestedCount + projectFiles).IsGreaterThan(0)
            .Because("UiDebug code must live in the nested folder before extraction or in the extracted project after it");

        if (debugProjects.Count > 0)
        {
            var findings = new List<string>();
            foreach (UiProjectFact project in debugProjects)
            {
                findings.AddRange(UiDebugBoundaryProbe.FindPackagingViolations(project));
            }

            string[] leftovers = Directory.Exists(nestedDir)
                ? Directory.GetFiles(nestedDir, "*.cs", SearchOption.AllDirectories).Select(SourceScan.Relative).ToArray()
                : Array.Empty<string>();
            findings.AddRange(UiDebugBoundaryProbe.FindExtractionLeftovers(leftovers));

            foreach (UiProjectFact project in EnumerateSrcFacts())
            {
                if (string.Equals(project.Name, UiDebugBoundaryProbe.CellForgeProject, StringComparison.Ordinal)
                    || project.Name.StartsWith("Harbor.Ui.Framework", StringComparison.Ordinal)
                    || UiArchitectureProjectFacts.IsUiAppProjectName(project.Name))
                {
                    findings.AddRange(UiDebugBoundaryProbe.FindShippingReferencesToUiDebug(
                        project.Name, project.ProjectReferences));
                }
            }

            await Assert.That(findings).IsEmpty()
                .Because("the extracted UiDebug project must be non-packable, CellForge-free and leave no "
                    + "duplicate source behind: " + string.Join(" | ", findings));
        }
    }

    [Test]
    public async Task BoundaryControls_FireOnPlantedUiDebugEdgesAndPackaging()
    {
        List<string> shippingRef = UiDebugBoundaryProbe.FindShippingReferencesToUiDebug(
            UiDebugBoundaryProbe.CellForgeProject,
            ["Harbor.Ui.Framework.State", "Harbor.Tui.CellForge.UiDebug"]);
        await Assert.That(shippingRef.Count).IsEqualTo(1)
            .Because("a planted CellForge -> UiDebug project reference must be reported, got: "
                + string.Join(" | ", shippingRef));

        await Assert.That(UiDebugBoundaryProbe.FindShippingReferencesToUiDebug(
                UiDebugBoundaryProbe.CellForgeProject, ["Harbor.Ui.Framework.State"])).IsEmpty()
            .Because("a non-UiDebug reference must stay quiet");

        var packableDebug = new UiProjectFact(
            "Harbor.Tui.CellForge.UiDebug", [], [], [], IsPackable: true, HasExplicitNonPackableFlag: false);
        List<string> packaging = UiDebugBoundaryProbe.FindPackagingViolations(packableDebug);
        await Assert.That(packaging.Count).IsGreaterThanOrEqualTo(2)
            .Because("a packable UiDebug project without explicit IsPackable=false must be rejected");

        var cleanDebug = new UiProjectFact(
            "Harbor.Tui.CellForge.UiDebug", [], [], [], IsPackable: false, HasExplicitNonPackableFlag: true);
        await Assert.That(UiDebugBoundaryProbe.FindPackagingViolations(cleanDebug)).IsEmpty()
            .Because("a non-packable UiDebug project is the allowed shape");

        List<string> leftovers = UiDebugBoundaryProbe.FindExtractionLeftovers(
            ["src/Harbor.Tui.CellForge/UiDebug/UiDebugSession.cs", "src/Harbor.Tui.CellForge/Chat/Other.cs"]);
        await Assert.That(leftovers.Count).IsEqualTo(1)
            .Because("only the old nested UiDebug source is a leftover, not another CellForge file");

        List<string> ivt = UiArchitectureProjectFacts.FindIvTDrift(
            UiDebugBoundaryProbe.CellForgeProject,
            ["Harbor.App.Cli", "Harbor.Tui.CellForge.UiDebug"],
            FrozenCellForgeInternalsVisibleTo);
        await Assert.That(ivt.Any(v => v.Contains("UiDebug", StringComparison.Ordinal))).IsTrue()
            .Because("a new UiDebug friend must require an explicit allowlist update");
    }
}
