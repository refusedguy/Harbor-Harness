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
        "Harbor.Tui.CellForge.UiDebug",
        "Harbor.Tui.CellForge.Host",
    ];

    internal const string CellForgeIvTReason =
        "Existing CellForge friends used by the CLI host and tests plus the extracted UiDebug dev harness (ADR-088 Phase 1 seam); any future friend must be added here explicitly.";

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

            foreach (Type type in cellForgeAssembly.GetTypes()
                         .Where(t => t.Namespace?.StartsWith("Harbor.Tui.CellForge.UiDebug", StringComparison.Ordinal) == true))
            {
                findings.Add($"{cellForge.Name} still defines UiDebug type '{type.FullName}'");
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
            ["Harbor.App.Cli", "Harbor.Tui.CellForge.UiDebug", "Harbor.Tui.CellForge.UiDebugExtra"],
            FrozenCellForgeInternalsVisibleTo);
        await Assert.That(ivt.Any(v => v.Contains("UiDebugExtra", StringComparison.Ordinal))).IsTrue()
            .Because("a new InternalsVisibleTo friend beyond the frozen allowlist must be reported");
    }

    [Test]
    public async Task UiDebugConsumers_AndCliConditionalBuild_AreWiredAsIntended()
    {
        string root = RequireRoot();
        IReadOnlyList<UiProjectFact> projects = EnumerateSrcFacts().OrderBy(p => p.Name, StringComparer.Ordinal).ToList();
        UiProjectFact cli = UiArchitectureProjectFacts.Read(
            Path.Combine(root, "apps", "Harbor.App.Cli", "Harbor.App.Cli.csproj"));
        UiProjectFact? cellForge = projects.FirstOrDefault(p => p.Name == UiDebugBoundaryProbe.CellForgeProject);
        UiProjectFact? debug = projects.FirstOrDefault(p => p.Name == "Harbor.Tui.CellForge.UiDebug");
        await Assert.That(cellForge).IsNotNull();
        await Assert.That(debug).IsNotNull()
            .Because("ADR-088 Phase 1 extracts UiDebug into its own src project");

        var findings = new List<string>();
        if (!cli.ProjectReferences.Contains("Harbor.Tui.CellForge.UiDebug", StringComparer.Ordinal))
        {
            findings.Add("Harbor.App.Cli must reference Harbor.Tui.CellForge.UiDebug for the dev ui-debug verb");
        }

        UiProjectFact tests = UiArchitectureProjectFacts.Read(
            Path.Combine(root, "tests", "Harbor.Tui.CellForge.Tests", "Harbor.Tui.CellForge.Tests.csproj"));
        if (!tests.ProjectReferences.Contains("Harbor.Tui.CellForge.UiDebug", StringComparer.Ordinal))
        {
            findings.Add("Harbor.Tui.CellForge.Tests must reference Harbor.Tui.CellForge.UiDebug for its debug tests");
        }

        UiProjectFact cliTests = UiArchitectureProjectFacts.Read(
            Path.Combine(root, "tests", "Harbor.App.Cli.Tests", "Harbor.App.Cli.Tests.csproj"));
        if (!cliTests.ProjectReferences.Contains("Harbor.Tui.CellForge.UiDebug", StringComparer.Ordinal))
        {
            findings.Add("Harbor.App.Cli.Tests must reference Harbor.Tui.CellForge.UiDebug for its gallery tests");
        }

        string cliXml = File.ReadAllText(Path.Combine(root, "apps", "Harbor.App.Cli", "Harbor.App.Cli.csproj"));
        if (!cliXml.Contains("<HarborWithUiDebug Condition=\"'$(HarborWithAot)' == 'true'\">false</HarborWithUiDebug>", StringComparison.Ordinal)
            || !cliXml.Contains("<HarborWithUiDebug Condition=\"'$(HARBOR_MINIMAL)' == 'true'\">false</HarborWithUiDebug>", StringComparison.Ordinal))
        {
            findings.Add("Harbor.App.Cli must force HarborWithUiDebug=false for HarborWithAot=true and HARBOR_MINIMAL=true");
        }

        if (!cliXml.Contains("<ItemGroup Condition=\"'$(HarborWithUiDebug)' == 'true'\">", StringComparison.Ordinal)
            || !cliXml.Contains("<Compile Remove=\"Commands/UiDebugVerb.cs\"", StringComparison.Ordinal))
        {
            findings.Add("Harbor.App.Cli must condition the UiDebug ProjectReference and compile-remove its verb files when disabled");
        }

        string pilot = File.ReadAllText(Path.Combine(root, "apps", "Harbor.App.Cli", "Commands", "CafPilotVerbs.cs"));
        if (!pilot.Contains("#if HARBOR_WITH_UI_DEBUG", StringComparison.Ordinal))
        {
            findings.Add("CafPilotVerbs must guard the ui-debug verb registration with HARBOR_WITH_UI_DEBUG");
        }

        await Assert.That(findings).IsEmpty().Because(string.Join(" | ", findings));
    }
}
