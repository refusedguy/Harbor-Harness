// CellForgeWidgetLayerRules.cs — ADR-088 F6 guard for the Harbor cell-widget
// layer and the store-adapter/screen-model seam.
//
// The Harbor cell widgets (StatusViewModel, MascotPhases, ApprovalGateView,
// QuestionFormView) moved out of the generic Harbor.Ui.Framework.Rendering
// package into Harbor.Tui.CellForge/Widgets under Harbor.Tui.CellForge.Widgets.
// This guard pins the three structural facts that make the move real:
//
//   1. ONE HOME — each moved widget lives in the CellForge widget layer with
//      the Harbor.Tui.CellForge.Widgets namespace, the old Rendering copy is
//      gone, and generic Rendering no longer declares those types or references
//      Harbor.Abstractions.Contracts.
//   2. PRIMITIVES STAY PLAIN — the moved widget sources receive projected
//      view data and callbacks (including the plain QuestionFormState
//      snapshot that ADR-088 F5b moved to Harbor.Ui.App.State); they do not
//      read store/reducer types, projection, IPC, hosting, storage or provider
//      assemblies directly.
//   3. STORE ADAPTER / SCREEN-MODEL SEAM — CellForge already owns the store
//      adapter seam (IProjector<HarborUiState>, ChatScreenProjector,
//      GenericScreenProjector) and the screen-model viewport adapter
//      (CellForgeViewport : IUiViewport); generic Rendering owns none of it.
//
// Synthetic controls prove each detector fires on a planted violation and
// stays quiet on generic data/comments.

using System.Text.RegularExpressions;

namespace Harbor.Architecture.Tests;

internal static class CellForgeWidgetLayerProbe
{
    internal const string CellForgeProject = "Harbor.Tui.CellForge";
    internal const string WidgetLayerDirectory = "src/Harbor.Tui.CellForge/Widgets";
    internal const string WidgetLayerNamespace = "Harbor.Tui.CellForge.Widgets";
    internal const string GenericRenderingProject = "Harbor.Ui.Framework.Rendering";
    internal const string GenericRenderingDirectory = "src/Harbor.Ui.Framework.Rendering";
    internal const string CellForgeProjectDir = "Harbor.Tui.CellForge";
    internal const string GenericRenderingProjectDir = "Harbor.Ui.Framework.Rendering";

    /// <summary>The moved widget files: old Rendering path, new CellForge path, declared types.</summary>
    internal static readonly (string OldPath, string NewPath, string[] Types)[] MovedWidgets =
    [
        ("src/Harbor.Ui.Framework.Rendering/Widgets/StatusViewModel.cs",
            "src/Harbor.Tui.CellForge/Widgets/StatusViewModel.cs",
            ["StatusViewModel", "StatusBarWidget"]),
        ("src/Harbor.Ui.Framework.Rendering/Widgets/MascotPhases.cs",
            "src/Harbor.Tui.CellForge/Widgets/MascotPhases.cs",
            ["AgentPhase", "MascotReaction"]),
        ("src/Harbor.Ui.Framework.Rendering/Widgets/ApprovalGateView.cs",
            "src/Harbor.Tui.CellForge/Widgets/ApprovalGateView.cs",
            ["ApprovalChoice", "ApprovalGateView"]),
        ("src/Harbor.Ui.Framework.Rendering/Widgets/QuestionFormView.cs",
            "src/Harbor.Tui.CellForge/Widgets/QuestionFormView.cs",
            ["QuestionFormView"]),
    ];

    private static readonly Regex StoreOrDomainReference = new(
        @"\b(?:"
        + @"Harbor\.Ui\.App(?!\.State\b)(?:\.[A-Za-z_]\w*)*|Harbor\.Ipc(?:\.[A-Za-z_]\w*)*|"
        + @"Harbor\.Application|Harbor\.Hosting|Harbor\.Storage(?:\.[A-Za-z_]\w*)*|"
        + @"Harbor\.Providers(?:\.[A-Za-z_]\w*)*|Harbor\.Tools(?:\.[A-Za-z_]\w*)*|"
        + @"HarborUiStore|HarborUiState|HarborAppMsg|HarborAppReducer|HarborChatReducer\w*|HarborEffect\w*|"
        + @"ChatDomainState|FrameworkUiState|HarborWorkspaceState|FileTreeSnapshot|PrCommentCard|"
        + @"IHarborClient|IFrameSource|UiStore|UiState"
        + @")\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    internal static bool ReferencesStoreOrDomain(string rawSource)
    {
        string code = SourceScan.StripComments(rawSource);
        code = Regex.Replace(code, "@\"(?:\"\"|[^\"])*\"", "\"\"");
        code = Regex.Replace(code, "\"(?:\\\\.|[^\"\\\\\\n])*\"", "\"\"");
        return StoreOrDomainReference.IsMatch(code);
    }

    internal static bool DeclaresType(string rawSource, string typeName)
    {
        string code = SourceScan.StripComments(rawSource);
        var declaration = new Regex(
            @"\b(?:class|struct|interface|enum|record(?:\s+(?:class|struct))?)\s+"
            + Regex.Escape(typeName) + @"\b",
            RegexOptions.CultureInvariant);
        return declaration.IsMatch(code);
    }

    internal static List<string> FindMovedTypeDeclarations(
        IReadOnlyList<(string Path, string Source)> files,
        IEnumerable<string> typeNames)
    {
        var findings = new List<string>();
        foreach ((string path, string source) in files)
        {
            foreach (string type in typeNames)
            {
                if (DeclaresType(source, type))
                {
                    findings.Add($"{path} declares {type}");
                }
            }
        }

        return findings.OrderBy(f => f, StringComparer.Ordinal).ToList();
    }

    internal static bool DeclaresStoreAdapterSeam(string rawSource)
    {
        string code = SourceScan.StripComments(rawSource);
        return Regex.IsMatch(code, @"\binterface\s+IProjector\s*<\s*in\s+TState\s*>", RegexOptions.CultureInvariant)
            || Regex.IsMatch(code, @"\bclass\s+ChatScreenProjector\s*:\s*IProjector\s*<\s*HarborUiState\s*>", RegexOptions.CultureInvariant)
            || Regex.IsMatch(code, @"\bclass\s+GenericScreenProjector\s*:\s*IProjector\s*<\s*HarborUiState\s*>", RegexOptions.CultureInvariant)
            || Regex.IsMatch(code, @"\bclass\s+CellForgeViewport\s*:\s*IUiViewport\b", RegexOptions.CultureInvariant);
    }
}

/// <summary>ADR-088 F6 boundary for the CellForge widget layer and its store adapter seam.</summary>
public sealed class CellForgeWidgetLayerRules
{
    private static string RequireRoot() =>
        RepoPaths.RepoRoot ?? throw new InvalidOperationException(
            "Harbor.slnx not found above " + AppContext.BaseDirectory
            + " — the CellForge widget-layer guard reads the tree and cannot run without it.");

    private static IReadOnlyList<(string Path, string Source)> ReadSources(string projectDirName)
    {
        var sources = new List<(string Path, string Source)>();
        foreach (string file in RepoPaths.EnumerateCsFiles(projectDirName))
        {
            string? text = SourceScan.TryReadAllText(file);
            if (text is not null)
            {
                sources.Add((SourceScan.Relative(file), text));
            }
        }

        return sources;
    }

    [Test]
    public async Task MovedWidgets_LiveInCellForgeWidgetLayer_AndAreGoneFromGenericRendering()
    {
        string root = RequireRoot();
        var findings = new List<string>();

        foreach ((string oldPath, string newPath, string[] types) in CellForgeWidgetLayerProbe.MovedWidgets)
        {
            string newFull = Path.Combine(root, newPath.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(newFull))
            {
                findings.Add($"{newPath}: moved widget file is missing");
                continue;
            }

            string source = SharedSourceTreeSnapshot.ReadText(newFull);
            if (!source.Contains($"namespace {CellForgeWidgetLayerProbe.WidgetLayerNamespace};", StringComparison.Ordinal))
            {
                findings.Add($"{newPath}: must declare namespace {CellForgeWidgetLayerProbe.WidgetLayerNamespace}");
            }

            foreach (string type in types)
            {
                if (!CellForgeWidgetLayerProbe.DeclaresType(source, type))
                {
                    findings.Add($"{newPath}: no longer declares {type}");
                }
            }

            if (CellForgeWidgetLayerProbe.ReferencesStoreOrDomain(source))
            {
                findings.Add($"{newPath}: widget layer reads a store/domain/IPC type directly; "
                    + "primitives must receive plain projected view data + callbacks");
            }

            string oldFull = Path.Combine(root, oldPath.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(oldFull))
            {
                findings.Add($"{oldPath}: old generic Rendering copy is back; it would fork the widget type");
            }
        }

        IReadOnlyList<(string Path, string Source)> rendering = ReadSources(CellForgeWidgetLayerProbe.GenericRenderingProjectDir);
        await Assert.That(rendering.Count).IsGreaterThan(20)
            .Because("the generic Rendering source walk must reach the project; found " + rendering.Count);

        string[] allMovedTypes = CellForgeWidgetLayerProbe.MovedWidgets.SelectMany(m => m.Types).ToArray();
        findings.AddRange(CellForgeWidgetLayerProbe.FindMovedTypeDeclarations(rendering, allMovedTypes)
            .Select(f => f + " (generic Rendering must not declare Harbor cell-widget types)"));

        string renderingCsproj = Path.Combine(root, CellForgeWidgetLayerProbe.GenericRenderingDirectory, "Harbor.Ui.Framework.Rendering.csproj");
        UiProjectFact renderingFact = UiArchitectureProjectFacts.Read(renderingCsproj);
        if (renderingFact.ProjectReferences.Contains("Harbor.Abstractions.Contracts", StringComparer.Ordinal))
        {
            findings.Add("Harbor.Ui.Framework.Rendering still references Harbor.Abstractions.Contracts; "
                + "UnicodeDisplayWidth moved to Harbor.Extensions in ADR-088 F6");
        }

        await Assert.That(findings).IsEmpty()
            .Because("ADR-088 F6 moved the Harbor cell widgets to the CellForge widget layer and made "
                + "generic Rendering Harbor-contract-free: " + string.Join(" | ", findings));

        // Assembly-level proof: the moved types are declared by CellForge, not by generic Rendering.
        IReadOnlyDictionary<string, System.Reflection.Assembly> loaded = ArchitectureTestHelpers.LoadHarborAssemblies();
        await Assert.That(loaded.ContainsKey(CellForgeWidgetLayerProbe.CellForgeProject)).IsTrue();
        await Assert.That(loaded.ContainsKey(CellForgeWidgetLayerProbe.GenericRenderingProject)).IsTrue();
        foreach (string type in allMovedTypes)
        {
            string full = $"{CellForgeWidgetLayerProbe.WidgetLayerNamespace}.{type}";
            await Assert.That(loaded[CellForgeWidgetLayerProbe.CellForgeProject].GetType(full, throwOnError: false))
                .IsNotNull().Because($"CellForge must own {full}");
            await Assert.That(loaded[CellForgeWidgetLayerProbe.GenericRenderingProject].GetType(full, throwOnError: false))
                .IsNull().Because($"generic Rendering must no longer own {full}");
            string oldFull = $"Harbor.Ui.Framework.Rendering.Widgets.{type}";
            await Assert.That(loaded[CellForgeWidgetLayerProbe.GenericRenderingProject].GetType(oldFull, throwOnError: false))
                .IsNull().Because($"generic Rendering must no longer declare the old {oldFull} type");
        }

        foreach (string type in new[] { "QuestionFormState", "QuestionAnswerState", "QuestionOption", "QuestionItem", "QuestionAnswer" })
        {
            string full = $"Harbor.Ui.Framework.Rendering.Widgets.{type}";
            await Assert.That(loaded[CellForgeWidgetLayerProbe.GenericRenderingProject].GetType(full, throwOnError: false))
                .IsNull().Because($"generic Rendering must no longer own {full}");
        }
    }

    [Test]
    public async Task StoreAdapterAndScreenModelSeam_LiveInCellForge_NotGenericRendering()
    {
        _ = RequireRoot();
        IReadOnlyList<(string Path, string Source)> cellForge = ReadSources(CellForgeWidgetLayerProbe.CellForgeProjectDir);
        IReadOnlyList<(string Path, string Source)> rendering = ReadSources(CellForgeWidgetLayerProbe.GenericRenderingProjectDir);

        string cellForgeCode = string.Join('\n', cellForge.Select(s => s.Source));
        await Assert.That(CellForgeWidgetLayerProbe.DeclaresStoreAdapterSeam(
                File.ReadAllText(Path.Combine(
                    RepoPaths.RepoRoot!,
                    "src/Harbor.Tui.CellForge/Chat/Projection/ScreenProjectors.cs"))))
            .IsTrue().Because("CellForge must own the store adapter seam IProjector<HarborUiState>");
        await Assert.That(CellForgeWidgetLayerProbe.DeclaresStoreAdapterSeam(
                File.ReadAllText(Path.Combine(
                    RepoPaths.RepoRoot!,
                    "src/Harbor.Tui.CellForge/Generic/GenericScreenProjector.cs"))))
            .IsTrue().Because("GenericScreenProjector must implement IProjector<HarborUiState>");
        await Assert.That(CellForgeWidgetLayerProbe.DeclaresStoreAdapterSeam(
                File.ReadAllText(Path.Combine(
                    RepoPaths.RepoRoot!,
                    "src/Harbor.Tui.CellForge/Chat/Adapters/CellForgeViewport.cs"))))
            .IsTrue().Because("CellForgeViewport must implement IUiViewport over the projected screen model");

        await Assert.That(rendering.Any(s => CellForgeWidgetLayerProbe.DeclaresStoreAdapterSeam(s.Source))).IsFalse()
            .Because("generic Rendering is a leaf and must not own a store adapter or screen-model viewport");
        await Assert.That(cellForgeCode.Contains("IProjector<HarborUiState>", StringComparison.Ordinal)).IsTrue();
    }

    [Test]
    public async Task Controls_DetectPlantedViolations_AndStayQuietOnPlainWidgetData()
    {
        // Declared-type detector: fires on a planted Rendering copy, quiet on a generic comment.
        await Assert.That(CellForgeWidgetLayerProbe.DeclaresType(
                "public sealed class StatusViewModel {}",
                "StatusViewModel"))
            .IsTrue().Because("a planted class must be detected");
        await Assert.That(CellForgeWidgetLayerProbe.DeclaresType(
                "// StatusViewModel moved out of Rendering\npublic sealed class GenericBlock {}",
                "StatusViewModel"))
            .IsFalse().Because("comments are prose, not declarations");

        // Store/domain detector: fires on a planted store access, quiet on plain view data + callback text.
        await Assert.That(CellForgeWidgetLayerProbe.ReferencesStoreOrDomain(
                "using Harbor.Ui.App.Projection;\nvar snapshot = store.State;"))
            .IsTrue().Because("a widget that reads Ui.App projection types violates the primitive boundary");
        await Assert.That(CellForgeWidgetLayerProbe.ReferencesStoreOrDomain(
                "using Harbor.Ui.Framework.State;\npublic sealed class Widget { public string Text { get; init; } = \"UiState\"; }"))
            .IsFalse().Because("plain data, immutable snapshots, strings and comments are allowed in the primitive layer");
        await Assert.That(CellForgeWidgetLayerProbe.ReferencesStoreOrDomain(
                "using Harbor.Ui.App.State;\npublic sealed class Widget { public QuestionFormState? Snapshot { get; init; } }"))
            .IsFalse().Because("the plain QuestionFormState data models moved to Harbor.Ui.App.State are widget view data");
        await Assert.That(CellForgeWidgetLayerProbe.ReferencesStoreOrDomain(
                "using Harbor.Ui.App.State;\nvar store = new HarborUiStore(...);"))
            .IsTrue().Because("a widget reading the Harbor store types violates the primitive boundary");

        // Seam detector: fires on the real adapter shape, quiet on a plain data record.
        await Assert.That(CellForgeWidgetLayerProbe.DeclaresStoreAdapterSeam(
                "public sealed class CellForgeViewport : IUiViewport {}"))
            .IsTrue().Because("a screen-model viewport adapter is part of the store adapter seam");
        await Assert.That(CellForgeWidgetLayerProbe.DeclaresStoreAdapterSeam(
                "public readonly record struct Cell(int X);"))
            .IsFalse().Because("a generic cell primitive is not a store adapter");
    }
}
