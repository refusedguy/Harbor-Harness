// FullLayerMatrixTests.cs — table-driven layer rules for EVERY main-solution
// Harbor src assembly (ROP-D Z2).
//
// Before this file existed, ~28 of the ~46 src projects had zero architecture
// rules: only the assemblies that happened to have a typeof() probe somewhere
// in LayerDependencyTests/NetArchLayerRules were covered. This matrix closes
// the gap with one data table plus two derived checks:
//
//   1. Per-assembly: actual Assembly.GetReferencedAssemblies() ⊆ Allowed set.
//   2. Table-level: the Allowed sets themselves must respect the layer rules
//      (Presentation ↛ Infrastructure/Application, Infrastructure ↛
//      Presentation, Domain ↛ nothing but Domain) except entries listed in
//      DocumentedExceptions with a reason.
//
// A new src project therefore needs BOTH a ProjectReference in the .csproj and
// a row here — otherwise AllSrcAssembliesAreCovered fails loudly. See
// docs/ARCHITECTURE_LAYERS.md §2 for the canonical matrix this encodes.
//
// Out of scope by design — see OutOfScopeAssemblies for the authoritative list
// with a reason per entry. EnforcerIntegrityTests.SrcProjects_AreAllClassified
// fails when a src project is in neither this table nor that list, so the
// "out of scope" set can no longer grow silently (the #450 regression class).

namespace Harbor.Architecture.Tests;

public class FullLayerMatrixTests
{
    /// <summary>Layers a src assembly can belong to.</summary>
    internal enum Layer
    {
        /// <summary>Pure contracts / BCL-only helpers. Bottom of the pyramid.</summary>
        Domain,
        /// <summary>UI framework family + concrete renderers (Tui.*, Desktop.*, Ui.Framework.*).</summary>
        Presentation,
        /// <summary>Use-case orchestration: Application, Registries, plugin contract/runtime surface.</summary>
        Application,
        /// <summary>Implementations: providers, storage, tools, IPC endpoints, telemetry, plugin machinery.</summary>
        Infrastructure,
        /// <summary>DI wiring over everything (Harbor.Hosting). Unrestricted.</summary>
        CompositionRoot,
    }

    internal sealed record Row(Layer Layer, string[] Allowed);

    /// <summary>
    ///     src projects deliberately NOT on the matrix, each with the reason. Every
    ///     entry must have a non-empty reason —
    ///     <c>EnforcerIntegrityTests.SrcProjects_AreAllClassified</c> enforces it.
    /// </summary>
    internal static readonly Dictionary<string, string> OutOfScopeAssemblies = new(StringComparer.Ordinal)
    {
        // Roslyn source-generator project (referenced with
        // OutputItemType=Analyzer by the projects that need generated code). It
        // produces no runtime assembly, so there is no layer edge to constrain.
        ["Harbor.CodeGen"] = "Source-generator project; consumed via OutputItemType=Analyzer, emits no runtime assembly.",

        // The architecture rules as compiler extensions (#1842). The same shape
        // as the source generator above: a build-time Roslyn component that
        // every product project consumes with OutputItemType=Analyzer and
        // ReferenceOutputAssembly=false, so it produces no runtime edge and
        // there is nothing to constrain.
        ["Harbor.Arch.Analyzers"] = "Build-time Roslyn analyzer project (the repository's own architecture rules); consumed via OutputItemType=Analyzer, produces no runtime assembly.",

        // #2424: the markup-DSL generator is another build-time Roslyn
        // component. It binds IR contracts at compile time and emits code into
        // its consumer; no runtime assembly of its own ships.
        ["Harbor.Tui.CellForge.CodeGen"] = "Build-time Roslyn source generator for the CellForge markup DSL; emits code into its consumer, produces no runtime assembly.",

        // Harbor.Plugins.Host.csproj produces the assembly 'harbor-plugins-host'
        // (OutputType=Exe): an out-of-process MCP stdio server, i.e. an
        // app/composition root like apps/*. It may reference anything.
        ["Harbor.Plugins.Host"] = "OutputType=Exe out-of-process MCP stdio server (assembly 'harbor-plugins-host') — a composition root.",
    };

    /// <summary>
    ///     <c>src/</c> folders that hold shared source but produce no assembly —
    ///     their files are <c>&lt;Compile Include&gt;</c>-linked into several
    ///     projects, so there is nothing to put on the matrix. Tracked here so the
    ///     "no csproj" case is an explicit, checked statement rather than an
    ///     unlisted directory.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         #456: the entries are folder → reason (rather than a bare name) because a folder
    ///         whose only defense is its own comment is one refactor from being deleted, and a
    ///         deleted consumer leaves the folder compiling into nothing.
    ///     </para>
    ///     <para>
    ///         <see cref="SharedSourceLinkRules" /> is what holds this list honest: every
    ///         csproj-less source directory must appear here, and every entry must have a
    ///         consumer. Without it the list is a comment with a type — a new shared-source
    ///         folder, or a dropped <c>Compile</c> item, changes nothing a test can see.
    ///     </para>
    /// </remarks>
    internal static readonly Dictionary<string, string> SharedSourceFolders = new(StringComparer.Ordinal)
    {
        // The chat-completions SSE pump and wire parser, shared by four sibling provider
        // assemblies. The matrix forbids Infrastructure→Infrastructure references (see
        // NetArchLayerRules.ForbiddenForInfrastructure, which names all four providers and all
        // three storage backends), so there is no way for one provider to reference another;
        // the single source travels as linked files instead. Linked into all four providers;
        // the SSE pump, chunk decoder and HTTP envelope reach all four, while OpenAiWire and
        // OpenAiImageContent reach only the two OpenAI-format ones, because Anthropic and
        // Ollama have their own wire types; ProviderArguments reaches the three builders that
        // emit OpenAI-shaped `arguments` (Ollama included).
        ["Harbor.Providers.Shared"] =
            "Four sibling provider assemblies must share one SSE pump, chunk decoder, HTTP "
            + "envelope and wire parser, and the layer matrix forbids Infrastructure→Infrastructure "
            + "project references, so the code is <Compile Include>-linked rather than referenced. "
            + "Linked into the four providers; OpenAiWire/OpenAiImageContent reach only OpenAI + "
            + "OpenAiCompatible, whose wire format Anthropic and Ollama do not share, while "
            + "ProviderArguments reaches OpenAI, OpenAiCompatible and Ollama.",

        // #456: this folder was here before the issue was filed and was not on the list at
        // all, so nothing in the enforcer read it. It was declared with the gap spelled out:
        // Harbor.Storage.Memory linked NEITHER file and hand-wrote the same literals ELEVEN
        // times (nine SessionNotFound, two MessageNotFound). #887 closed that — Memory now
        // links SessionStoreErrors.cs, so all three stores share the failure texts — so the
        // reason below states which file reaches which store instead.
        ["Harbor.Storage.Shared"] =
            "The three session stores must share one set of canonical failure texts, and the "
            + "layer matrix forbids Infrastructure→Infrastructure project references, so the "
            + "code is <Compile Include>-linked rather than referenced. SessionStoreErrors "
            + "reaches all three. SessionLockStrip reaches Jsonl and Sqlite; SessionStatsAggregator "
            + "reaches Jsonl alone, because Sqlite and Memory persist the metadata record instead "
            + "of folding it from message history. Memory links SessionStoreErrors and NEITHER of "
            + "the other two: it takes lock (list) on its per-session List rather than a "
            + "SemaphoreSlim stripe over a store-owned dictionary, so there is no strip to share.",
    };

    /// <summary>
    ///     Projects referenced as source generators (OutputItemType=Analyzer).
    ///     A generator is a build-time dependency, not a layer edge, so it is
    ///     excluded from the matrix — but it must be declared here, so that a
    ///     NEW analyzer reference cannot slip past unnoticed.
    /// </summary>
    /// <remarks>
    ///     #1842 adds the second entry: the architecture rules as compiler
    ///     extensions. The declaration covers both shapes on purpose — the
    ///     rule asks "is this analyzer reference a known build-time component",
    ///     and the answer for a generator and for an analyzer is the same.
    /// </remarks>
    internal static readonly string[] SourceGeneratorProjects = ["Harbor.CodeGen", "Harbor.Arch.Analyzers"];

    // The single source of truth for "which src assemblies exist AND are under
    // enforcement". LayerDependencyTests.AllExpectedHarborAssembliesAreLoaded
    // consumes this list too.
    public static readonly string[] AllSrcAssemblies =
    [
        // Domain
        "Harbor.Abstractions.Contracts",
        "Harbor.Diagnostics.Abstractions",
        "Harbor.Extensions",
        "Harbor.Abstractions",
        "Harbor.Ipc.Abstractions",
        "Harbor.Ui.Framework.Abstractions",
        // Presentation
        "Harbor.Terminal.Abstractions",
        "Harbor.Ui.App",
        "Harbor.Ui.Framework",
        "Harbor.Ui.Framework.State",
        "Harbor.Ui.Framework.Services",
        "Harbor.Ui.Framework.ViewModels",
        "Harbor.Ui.Framework.Rendering",
        "Harbor.DesignSystem",
        "Harbor.Tui.AnsiPlain",
        "Harbor.Tui.CellForge.Engine",
        "Harbor.Tui.CellForge",
        // ADR-088 H1-H2: non-packable TUI adapter host (loop, input, frame
        // renderer, presenters, commands) over Ui.App and the renderer family.
        "Harbor.Tui.CellForge.Host",
        // ADR-088 Phase 1: non-packable headless UI debug harness extracted out
        // of the shipping renderer.
        "Harbor.Tui.CellForge.UiDebug",
        // #1617: the syntax-highlight + themes cluster (CodeSyntaxTokenizer /
        // ILanguageSupport family / CodeHighlightPalette / CodeTokenizer facade,
        // JsonThemeLoader / ThemeFileWatcher) as its own Presentation sibling.
        "Harbor.Tui.CellForge.Syntax",
        // #1618: the prompt-engine pair (ListPromptEngine / FormPromptEngine,
        // SC7+SC6 #1215/#1214) as its own Presentation sibling.
        "Harbor.Tui.CellForge.Prompts",
        // Wave 5: the extracted chat-agnostic CellForge primitive layer.
        "Harbor.Tui.CellForge.Primitives",
        // W15: pre-diff effect engine and software 2D raster siblings.
        "Harbor.Tui.CellForge.Effects",
        "Harbor.Tui.CellForge.Raster",
        // Application
        "Harbor.Application", "Harbor.ChangeTracking",
        // #1626: the Intelligence assembly — read-only git probes (first leaf,
        // moved out of Harbor.Application/Git), the provider health-check
        // (second leaf, moved out of Harbor.Application/Providers), the
        // default file-tree policy (third leaf, moved out of
        // Harbor.Application/Filesystem), the skill-freshness seeder (fourth
        // leaf, moved out of Harbor.Application/Skills) and the image-attachment
        // probe + reader (fifth leaf, moved out of Harbor.Application/Attachments),
        // all verbatim.
        "Harbor.Intelligence",
        // #1614: first-run wizard + setup-checklist detection, one-way leaf
        // over Harbor.Application's configuration family (0 reverse edges).
        "Harbor.Onboarding",
        "Harbor.Hooks", "Harbor.Permissions", "Harbor.AgentRuntime",
        // #1625: the configuration family (HarborConfig / JsonConfigStore /
        // AuthStore / ProviderPresets / the normalizer), extracted from
        // Harbor.Application — the last piece of the PolicyConfig cohort.
        "Harbor.PolicyConfig",
        // #1624: session-context cohort (compaction/prompt/tracker + workspace
        // probes + session fork), extracted from Harbor.Application.
        "Harbor.SessionContext",
        "Harbor.Registries",
        "Harbor.Plugins.Abstractions",
        "Harbor.Plugins.Runtime",
        // Infrastructure
        "Harbor.Providers.OpenAiCompatible",
        "Harbor.Providers.Anthropic",
        "Harbor.Providers.OpenAI",
        "Harbor.Providers.Ollama",
        "Harbor.Storage.Jsonl",
        "Harbor.Storage.Memory",
        "Harbor.Storage.Sqlite",
        "Harbor.Tools.Builtin",
        "Harbor.Lsp",
        "Harbor.Terminal.Pty",
        "Harbor.Logging",
        "Harbor.Transport.Remote",
        "Harbor.Telemetry.Core",
        "Harbor.Telemetry.Otlp",
        "Harbor.Ipc.Client",
        "Harbor.Ipc.InProcess",
        "Harbor.Ipc.Operations",
        "Harbor.Ipc.Server",
        "Harbor.Plugins.Storage",
        "Harbor.Plugins.Compilation",
        "Harbor.Plugins.Instantiation",
        "Harbor.Plugins.Registration",
        "Harbor.Plugins.Hosting",
        // CompositionRoot
        "Harbor.Hosting",
    ];

    /// <summary>
    ///     One (from → to) edge that violates the naive layer rules. Unlike a
    ///     project-granular allow, an exception is <b>file-scoped</b>: only the
    ///     source files listed in <see cref="Sites" /> may bind a type from the
    ///     target assembly. A new file reaching into the target assembly fails
    ///     <c>EnforcerIntegrityTests.DocumentedExceptions_AreScopedToNamedFiles</c>,
    ///     so an exception can no longer hide future violations.
    /// </summary>
    internal sealed record DocumentedException(string Target, string Reason, string[] Sites);

    // (from → to) edges that violate the naive layer rules but are accepted,
    // each with its reason. Anything NOT listed here is a hard failure.
    internal static readonly Dictionary<string, DocumentedException[]> DocumentedExceptions = new()
    {
        // ITuiPlugin / TUI vocabulary lives in Terminal.Abstractions by design;
        // plugin-surface assemblies legitimately reach Presentation for it.
        //
        // #620: IPluginBackendAxes.cs is listed for the same reason and the same
        // reason it is a NAMED site and not a project-granular excuse — the
        // ITuiBackendPlugin axis is defined by its door, and that door's payload
        // is a Func<ITuiRenderer>. It is the renderer equivalent of ITuiPlugin,
        // not a widening: #620's ExtensionAxisRegistrationRule is what found the axis
        // half-open, and this file is the plugin-author half of it.
        ["Harbor.Plugins.Abstractions"] =
        [
            new DocumentedException(
                "Harbor.Terminal.Abstractions",
                "ITuiPlugin and ITuiRenderer are TUI vocabulary; the plugin contract surface must name them.",
                ["IPluginLoadHost.cs", "IPluginBackendAxes.cs"]),
            new DocumentedException(
                "Harbor.Ui.App",
                "ADR-088 F5b moved the panel provider contracts to Harbor.Ui.App.Panels; plugin manifests describe those payloads.",
                ["IPluginLoadHost.cs"]),
        ],
        ["Harbor.Plugins.Compilation"] =
        [
            new DocumentedException(
                "Harbor.Terminal.Abstractions",
                "Compile-time reference passing builds ITuiPlugin vocabulary for the plugin.",
                ["PluginAssemblyReferences.cs"]),
        ],
        ["Harbor.Plugins.Registration"] =
        [
            new DocumentedException(
                "Harbor.Terminal.Abstractions",
                "ITuiPlugin is TUI vocabulary; the registrar registers TUI plugins, the #1758 recorder forwards the same doors, and the #1722 marker table names the marker the registrar dispatches.",
                ["PluginAxisMarkers.cs", "PluginRegistrar.cs", "RecordingPluginLoadHost.cs"]),
            new DocumentedException(
                "Harbor.Ui.App",
                "ADR-088 F5b moved the panel contracts to Harbor.Ui.App.Panels; registered TUI plugins carry those payloads, the #1758 recorder forwards the panel door, and the #1722 marker table names the panel marker.",
                ["PanelRegistryPluginAdapter.cs", "PluginAxisMarkers.cs", "RecordingPluginLoadHost.cs"]),
        ],
        // #1722: the inventory decorator IMPLEMENTS the load host, so it has to
        // forward every door the interface declares — including the TUI, the
        // renderer and the panel doors, whose payload types live in the
        // presentation-side assemblies. It is a decorator: it forwards the
        // host's own Result unchanged, and the recording is what the live
        // composition is projected from.
        ["Harbor.Plugins.Hosting"] =
        [
            new DocumentedException(
                "Harbor.Terminal.Abstractions",
                "The #1722 inventory decorator implements IPluginLoadHost, so it forwards the TUI and the renderer doors; the payload types are TUI vocabulary.",
                ["PluginInventoryLoadHost.cs"]),
            new DocumentedException(
                "Harbor.Ui.App",
                "ADR-088 F5b moved the panel contracts to Harbor.Ui.App.Panels; the #1722 inventory decorator implements IPluginLoadHost, so it forwards the panel door.",
                ["PluginInventoryLoadHost.cs"]),
        ],
    };

    internal static readonly Dictionary<string, Row> Matrix = new()
    {
        // ---- Domain -------------------------------------------------------
        ["Harbor.Abstractions.Contracts"] = new(Layer.Domain, []),
        ["Harbor.Diagnostics.Abstractions"] = new(Layer.Domain, []),
        ["Harbor.Extensions"] = new(Layer.Domain, []),
        ["Harbor.Abstractions"] = new(Layer.Domain, ["Harbor.Abstractions.Contracts"]),
        ["Harbor.Ipc.Abstractions"] = new(Layer.Domain, ["Harbor.Abstractions"]),
        // #450: the ProjectReference to Harbor.Abstractions is declared but the
        // assembly binds no type from it (the IL gate confirms no AssemblyRef), so
        // the row is narrowed to empty and the reference is listed as
        // declared-but-unbound. An earlier attempt to keep the entry, on the
        // theory that the SDK-generated AssemblyInfo forces the reference, was
        // wrong — the compiled reference list is the authority.
        // ADR-088 F1/F7: the Harbor-specific ports, strings, slash commands and
        // overlay ids moved to Harbor.Ui.App; LogRow now uses the BCL guard and
        // ToolCallState moved to Harbor.Ui.App.State, so the generic contracts
        // close over BCL/logging only.
        ["Harbor.Ui.Framework.Abstractions"] = new(Layer.Domain, []),

        // ---- Presentation -------------------------------------------------
        // #450: "Harbor.Ui.Framework" was permitted here but never used. The
        // project is an empty meta-package shell (no .cs files at all), so no
        // consumer can bind a type from it and Roslyn never emits the
        // AssemblyRef — the edge was unenforceable permission. Removed; the leaf
        // Ui.Framework.* modules are the real dependencies.
        ["Harbor.Terminal.Abstractions"] = new(Layer.Presentation, ["Harbor.Abstractions", "Harbor.Extensions"]), // #1553 partial: Ensure.NotNull guard helper
        ["Harbor.Ui.Framework"] = new(Layer.Presentation, []),
        ["Harbor.Ui.Framework.State"] = new(Layer.Presentation,
            [
                // Adr-088 F5a/F5b: the generic store keeps the damage rect
                // primitive from Rendering; IStateSource<TState> lives here and
                // ViewModels depends on State, so this module no longer reaches
                // ViewModels. F5c keeps the generic TuiPanel layout vocabulary
                // (Harbor.Ui.Framework.Panels) here.
                "Harbor.Ui.Framework.Rendering"]),
        // #594 removed the `Harbor.Ui.Framework.Reducers` row outright. It was
        // the second home for the AgentEvent → UI-state fold, and nothing ever
        // built a renderer on it: no composition root constructed its AppStore,
        // so the edge it declared here was permission for a branch with no
        // caller. Its one live-looking consumer, EventBusAppStoreDispatcher, went
        // with it. The rows that remain below are the real dependencies.
        // #667: `FileTreeLoader` implements `IFileTreeLoader`, which lives beside
        // `PanelServices` in the State assembly — so this row already permitted
        // the edge and the reference is genuine, not a new permission. The
        // direction is the point and it is the reason the split was done this
        // way round: the INTERFACE is in State, the implementation in Services.
        // Naming the concrete loader in `PanelServices` would have needed the
        // reverse edge and a project cycle.
        // ADR-088 F1/F2 moved the Harbor services and palettes to Harbor.Ui.App,
        // so Services now binds only the generic Ui.Framework.State dispatcher
        // contract (IDispatcherAdapter<HarborUiState>); it is a Presentation leaf over State.
        ["Harbor.Ui.Framework.Services"] = new(Layer.Presentation,
            ["Harbor.Ui.Framework.State"]),
        // ADR-088 F4 moved the Harbor-specific view-models (chat, tool, session,
        // token, diff base, status mappers, cost animator) to Harbor.Ui.App.
        // What remains is generic: StoreSubscriberViewModel<TState>, QueryHistory,
        // CommandPalettePolicies and the two diff VMs. #679: DiffViewModel and
        // SideBySideDiffViewModel.Compute project the core line-level LCS
        // (Rendering.Widgets.LineDiff) instead of comparing left[i]/right[i],
        // so the one remaining edge is Rendering (Presentation → Presentation).
        ["Harbor.Ui.Framework.ViewModels"] = new(Layer.Presentation,
            ["Harbor.Ui.Framework.Rendering", "Harbor.Ui.Framework.State"]),
        // Renderer-agnostic shared layer: cell/screen primitives, input
        // vocabulary and chat widgets consumed by every renderer backend.
        // Leaf Presentation library over the HDS token catalog (DesignSystem)
        // and motion tokens (Desktop.Animations) backing ChatPalette/PanelFx
        // (ChatPalette + the cell-style primitives physically live in the
        // DesignSystem package assembly now).
        // #33 T1: KeyEventMapper (Input/) translates raw keys to the BCL-only
        // UiKeyDto vocabulary (IKeyVocabulary) so every renderer shares one key
        // meaning — State consumes it via KeyEventAdapter, hence NO State edge
        // (and no Harbor.Ui.App edge: State→Rendering plus Rendering→Ui.App
        // would be an MSBuild cycle; the old Projection edge was unrealized and
        // its project retired in ADR-088 F3).
        ["Harbor.Ui.Framework.Rendering"] = new(Layer.Presentation,
            ["Harbor.DesignSystem", // ChatPalette/PanelFx tokens live in the DesignSystem assembly.
                "Harbor.Extensions"]), // #1553/#ADR-088 F6: Ensure + UnicodeDisplayWidth helpers.
        // HDS v1 token catalog — standalone leaf: ZERO Harbor references. The
        // design-system package ships RgbColor (under the historical Projection
        // namespace) plus the cell-style primitives and ChatPalette, so
        // Projection/Rendering/CellForge/apps all resolve them from here.
        ["Harbor.DesignSystem"] = new(Layer.Presentation, []),
        // ADR-088 F1/F2/F3/F4/F5b: Harbor UI application layer — non-packable
        // Presentation row holding Harbor ports, strings, slash commands, overlay
        // ids, the session orchestration cluster, palettes, Harbor file-tree/git/
        // status services, the projection layer (IUiProjector, DefaultUiProjector,
        // UiScreenModel, PanelRows, status facts, ...), the Harbor TEA state/effects,
        // the panel provider/plugin/context contracts and the Harbor view-models.
        // SessionContext.StatusText and the moved VMs bind StatusMappers in this
        // assembly (F4). DesignSystem supplies RgbColor to the moved StyledSpan;
        // DiffViewModelBase binds Rendering.Widgets.LineDiff/UnifiedDiffParser,
        // hence the Rendering edge. ADR-088 S6 moves the client host/controllers
        // here over the IHarborClient role contracts in Harbor.Ipc.Abstractions;
        // the concrete IPC implementations stay out. It may reference Domain and
        // the generic Ui.Framework modules only; App boundary rules enforce it.
        // Harbor.Ui.Framework.Sessions retired in F2 and Projection in F3.
        ["Harbor.Ui.App"] = new(Layer.Presentation,
            ["Harbor.Abstractions", "Harbor.DesignSystem", "Harbor.Extensions", "Harbor.Ipc.Abstractions",
             "Harbor.Ui.Framework.Abstractions", "Harbor.Ui.Framework.Rendering",
             "Harbor.Ui.Framework.Services", "Harbor.Ui.Framework.State",
             "Harbor.Ui.Framework.ViewModels"]),
        // #450: "Harbor.Terminal.Abstractions" and "Harbor.Ui.Framework" were both
        // permitted but never referenced. Terminal.Abstractions is dead permission
        // (no file names the ITuiRenderer/ITuiView vocabulary); Ui.Framework is an
        // empty assembly (see the Terminal.Abstractions row). The leaf
        // Ui.Framework.* modules below are what this project actually binds.
        //
        // The Harbor.Desktop.* family and the Avalonia app moved to
        // contrib/desktop-avalonia; the config contracts moved into
        // Harbor.PolicyConfig and the view-model bases / animations moved into
        // Harbor.Ui.Framework.ViewModels and Harbor.DesignSystem.
        // renderer-unification Phase 4: Ansi + Plain merged into one assembly;
        // styling flows through IEscapeCodeStrategy (Ansi / Null impls).
        // Issue #77: chat writes land in the DI-shared UiStore (Presentation→
        // Presentation edge, same as CellForge.Engine).
        ["Harbor.Tui.AnsiPlain"] = new(Layer.Presentation,
            ["Harbor.Abstractions", "Harbor.Terminal.Abstractions", "Harbor.Ui.App", "Harbor.Ui.Framework.State"]),
        // CellForge engine (issue #33 split): input/parsing/capabilities/cell
        // primitives. A standalone leaf: ZERO Harbor references (#436). The
        // vocabulary it uses (cells, keys, probe) lives here now as
        // engine-owned ports (verbatim copies under Harbor.Tui.CellForge.*);
        // the chat-owned rendering (prompt/composer/markdown/overlay/layout/
        // image-layer) moved to Harbor.Tui.CellForge/Chat/Rendering, which
        // references both sides. The host boundary is explicit: ScreenSession
        // paints a Rendering grid and the flush copies it cell-for-cell into
        // the engine staging buffer; keys convert Engine->Rendering once at
        // the REPL loop entry; wheel ticks arrive as the engine UiKeyDto.
        //
        // #435 removed Harbor.Ui.Framework.State + Harbor.Abstractions (the
        // latter dead-by-fact, the former via the #162/#435 BCL vocabularies).
        // #436 removes the last two edges below. The #1009 caveat is checked
        // and cleared: Contracts reached the engine ONLY transitively (State
        // until #435, Rendering->Contracts after); with both edges gone no
        // Harbor assembly is reachable at all — direct or transitive — so the
        // BCL-only claim in the csproj is now simply true.
        ["Harbor.Tui.CellForge.Engine"] = new(Layer.Presentation, []),
        // CellForge owns its own input+render stack; reuses Presentation-state
        // streaming buffers (StreamingSync/ChunkedBuffer) and the shared
        // renderer-agnostic layer. Terminal.Abstractions supplies the
        // ITuiRenderer/BaseTuiRenderer adapter surface (Phase 2).
        // DesignSystem supplies the HDS v1 token catalog for ChatPalette and
        // RgbColor; Desktop.Animations supplies the motion tokens (PanelFx);
        // the projection layer moved to Harbor.Ui.App in ADR-088 F3.
        // TOP-1 #27 (CF-A-001 follow-up): Services/ViewModels/Sessions (sibling
        // Presentation modules: toasts/dialogs/overlays, shared VMs, session
        // orchestration) + Ui.Framework.Abstractions (Domain contracts) are the
        // panel-integration surface for epic B-K; Presentation->Presentation and
        // Presentation->Domain edges satisfy MatrixTable_RespectsLayerRules.
        ["Harbor.Tui.CellForge"] = new(Layer.Presentation,
            [
                "Harbor.Abstractions", "Harbor.Terminal.Abstractions",
                "Harbor.Tui.CellForge.Engine",
                // Wave 5: the chat shell binds the extracted generic primitive layer.
                "Harbor.Tui.CellForge.Primitives",
                "Harbor.Ui.Framework.State",
                "Harbor.Ui.Framework.Rendering",
                "Harbor.Ui.Framework.Services",
                "Harbor.Ui.Framework.Abstractions",
                "Harbor.Ui.App",
                "Harbor.DesignSystem", "Harbor.Extensions",
                // #1617: Presentation→Presentation sibling holding the extracted
                // syntax-highlight + themes cluster; realized by
                // AssistantMarkdownBlock binding CodeTokenizer.
                "Harbor.Tui.CellForge.Syntax",
                // #1618: Presentation→Presentation sibling holding the extracted
                // prompt-engine pair; realized by DialogSelectList building
                // ListPromptState<string>.
                "Harbor.Tui.CellForge.Prompts",
                // W15: pre-diff effect batch on ScreenSession and welcome raster contracts.
                "Harbor.Tui.CellForge.Effects",
                "Harbor.Tui.CellForge.Raster", ]),
        // #1617: Harbor.Tui.CellForge.Syntax — Presentation-layer sibling like
        // Harbor.Tui.CellForge.Engine: the verbatim extraction of the CellForge
        // syntax-highlight + themes cluster (issue body files: CodeSyntaxTokenizer
        // + ILanguageSupport/BuiltinLanguageSupports/LanguageSupportRegistry +
        // CodeHighlightPalette + CodeTokenizer facade, JsonThemeLoader +
        // ThemeFileWatcher). The namespaces stay Harbor.Tui.CellForge.* verbatim,
        // so the consumers' usings did not move with the code. The vocabulary it
        // binds is Rendering (spans paint into Rendering grids — the UIR pin) and
        // DesignSystem (HarborTheme/ThemeJson/TerminalColorPalette/IThemeStore);
        // Harbor.Extensions is the Ensure-guard Domain helper leaf the same way
        // #1615's Permissions row grants it, and the Result/Maybe railway rides
        // CSharpFunctionalExtensions transitively through Extensions→Abstractions
        // while the code binds it directly.
        ["Harbor.Tui.CellForge.Syntax"] = new(Layer.Presentation,
            [ "Harbor.Extensions", "Harbor.Ui.Framework.Rendering", "Harbor.DesignSystem" ]),
        // #1618: Harbor.Tui.CellForge.Prompts — Presentation-layer sibling exactly
        // like the Syntax row above: the verbatim extraction of the CellForge
        // prompt-engine pair (issue body files: ListPromptEngine + FormPromptEngine,
        // the SC7 List-prompt / SC6 TextPrompt port pair behind the type: dialog
        // widgets). The namespace stays Harbor.Tui.CellForge.Widgets verbatim, so
        // DialogFormWidgets kept its usings and only this row + CellForge's mirror
        // edge were recorded. The vocabulary it binds is the key surface
        // (KeyEvent/KeyCode/KeyModifiers.AcceptsTypedChar, one Rendering/Input
        // namespace imported once in the sibling's GlobalUsings.cs) and the
        // Ensure-guard Domain helper leaf — no painting, no palette, no theme
        // store, no Result/Maybe railway: the pair is BCL + two direct edges.
        ["Harbor.Tui.CellForge.Prompts"] = new(Layer.Presentation,
            [ "Harbor.Extensions", "Harbor.Ui.Framework.Rendering" ]),
        // Wave 5: Harbor.Tui.CellForge.Primitives — the extracted chat-agnostic
        // CellForge primitive layer (generic widgets/forms, layout/chrome/input,
        // and the neutral GenericPalette). It keeps exactly the reviewed edges: the
        // BCL-only Engine leaf and the two shared presentation libraries (Rendering,
        // DesignSystem), with no Abstractions/Application/Registries/AgentRuntime/
        // SessionContext/Permissions/Plugins or chat-shell edge.
        ["Harbor.Tui.CellForge.Primitives"] = new(Layer.Presentation,
            [ "Harbor.Tui.CellForge.Engine", "Harbor.Ui.Framework.Rendering", "Harbor.DesignSystem" ]),
        // W15: Harbor.Tui.CellForge.Effects — pre-diff cell-buffer effect engine.
        // Presentation sibling over the BCL-only Engine leaf; no chat or design
        // system edges.
        ["Harbor.Tui.CellForge.Effects"] = new(Layer.Presentation, ["Harbor.Tui.CellForge.Engine"]),
        // W15: Harbor.Tui.CellForge.Raster — software 2D raster and welcome scene
        // contracts. Presentation sibling over the BCL-only Engine leaf.
        ["Harbor.Tui.CellForge.Raster"] = new(Layer.Presentation, ["Harbor.Tui.CellForge.Engine"]),
        // ADR-088 H1-H2: Harbor.Tui.CellForge.Host — the non-packable TUI
        // adapter host. Presentation-layer host over the CellForge renderer
        // family, Harbor.Ui.App and the role contracts; it never binds
        // Application/Infrastructure or daemon clients directly.
        ["Harbor.Tui.CellForge.Host"] = new(Layer.Presentation,
            [
                "Harbor.Abstractions",
                "Harbor.DesignSystem",
                "Harbor.Extensions",
                "Harbor.Ipc.Abstractions",
                "Harbor.Terminal.Abstractions",
                "Harbor.Tui.CellForge",
                "Harbor.Tui.CellForge.Engine",
                "Harbor.Tui.CellForge.Effects",
                "Harbor.Tui.CellForge.Primitives",
                "Harbor.Tui.CellForge.Prompts",
                "Harbor.Tui.CellForge.Raster",
                "Harbor.Tui.CellForge.Syntax",
                "Harbor.Ui.App",
                "Harbor.Ui.Framework.Abstractions",
                "Harbor.Ui.Framework.Rendering",
                "Harbor.Ui.Framework.Services",
                "Harbor.Ui.Framework.State",
            ]),
        // ADR-088 Phase 1: Harbor.Tui.CellForge.UiDebug — the non-packable
        // headless UI debug harness. Presentation-layer dev harness over the
        // CellForge renderer family, the shared UI framework vocabulary, the
        // moved Harbor projection layer in Harbor.Ui.App and the Domain
        // contracts; the shipping renderer has no edge back to it.
        ["Harbor.Tui.CellForge.UiDebug"] = new(Layer.Presentation,
            [
                "Harbor.Abstractions",
                "Harbor.DesignSystem",
                // ADR-088 S3: the headless model-picker controller talks through
                // the catalog role contract (IHarborCatalogClient) in UiDebug.
                "Harbor.Ipc.Abstractions",
                "Harbor.Tui.CellForge",
                "Harbor.Tui.CellForge.Engine",
                "Harbor.Tui.CellForge.Primitives",
                "Harbor.Tui.CellForge.Raster",
                "Harbor.Terminal.Abstractions",
                "Harbor.Ui.App",
                "Harbor.Ui.Framework.Abstractions",
                "Harbor.Ui.Framework.Rendering",
                "Harbor.Ui.Framework.Services",
                "Harbor.Ui.Framework.State",
            ]),

        // ---- Application ----------------------------------------------------
        // #1625: the configuration family (Configuration/*) left this assembly
        // for Harbor.PolicyConfig, and with it the Harbor.Permissions edge:
        // the only thing that bound the permissions subdomain here was
        // PermissionConfigStoreAdapter, which implements the #1615 seam over
        // IConfigStore and moved with the rest of Configuration/. Nothing in
        // the residue names a Harbor.Permissions type, so the edge is gone
        // rather than merely unused.
        // #1626: the Git cohort left for Harbor.Intelligence; Extensions is
        // bound again for the digest formatter in ToolOutputSpillLayout.
        ["Harbor.Application"] = new(Layer.Application,
            ["Harbor.Abstractions", "Harbor.Extensions"]),
        // #1626: Harbor.Intelligence — the Intelligence assembly. First leaf:
        // the verbatim extraction of Harbor.Application/Git (read-only git
        // probes). Second leaf: Harbor.Application/Providers/ProviderHealthCheck
        // (the IProviderHealthCheck adapter). Third leaf:
        // Harbor.Application/Filesystem/DefaultFileTreePolicy (the IFileTreePolicy
        // adapter). Fourth leaf: Harbor.Application/Skills/SkillFreshnessSeeder
        // (the BCL-only skill-lock snapshot seeder). Fifth leaf:
        // Harbor.Application/Attachments/ImageProbe + ImageAttachmentReader
        // (the magic-byte image probe and the vision-aware attachment reader).
        // All bind the contract vocabulary from Abstractions; the git probes also
        // use the pooled builders from Extensions. Never Application, Infrastructure
        // or Presentation. Namespaces stay Harbor.Application.Git /
        // Harbor.Application.Providers / Harbor.Application.Filesystem /
        // Harbor.Application.Skills / Harbor.Application.Attachments so consumers
        // keep their usings (same convention as #1623/#1613/#1625).
        ["Harbor.Intelligence"] = new(Layer.Application,
            ["Harbor.Abstractions", "Harbor.Extensions"]),
        // #1613: Harbor.Hooks — Application-layer sibling like Harbor.Registries:
        // the hook runner binds ToolResult (Domain) + BCL + Logging only; edge is Contracts (Hooks resolves no facade-level type).
        ["Harbor.Hooks"] = new(Layer.Application, ["Harbor.Abstractions.Contracts"]),
        // #1616: verified-change pipeline, verbatim extract from Harbor.Application;
        // reads (never re-exports) its run vocabulary — Application keeps it so Application stays a leaf over Abstractions.
        ["Harbor.ChangeTracking"] = new(Layer.Application, ["Harbor.Application", "Harbor.Extensions", "Harbor.Abstractions.Contracts",
            // #1624: the run records (IsolatedWorkspace / RunManifest / RunState) moved
            // with the session-context cohort.
            "Harbor.SessionContext"]),
        // #1615: Harbor.Permissions — Application-layer sibling like Harbor.Registries,
        // the verbatim extraction of Application/Permissions. PermissionService /
        // ApprovalCoordinator / the path policies bind the contracts-assembly
        // vocabulary, the Harbor.Extensions Ensure.* leaf (Domain, the same edge
        // Harbor.Application's own row carries) plus BCL/Logging only; the
        // whole-config IConfigStore surface is cut at the seam and arrives
        // pre-adapted as IPermissionConfigStore.
        // The Harbor.Application row above grants the mirror edge — realized in IL by
        // PermissionConfigStoreAdapter implementing the subdomain's seam
        // (Application→Application is allowed by MatrixTable_RespectsLayerRules).
        ["Harbor.Permissions"] = new(Layer.Application,
            ["Harbor.Abstractions", "Harbor.Extensions"]),
        // #1614: Harbor.Onboarding — Application-layer one-way leaf like Hooks, but
        // with a real edge INTO the configuration family: the wizard binds
        // AuthStore, IConfigStore, JsonConfigStore and ProviderPresets (the issue's
        // "→Configuration" arrow). 0 reverse edges: nothing in src/ names the leaf
        // except the composition root (Harbor.Hosting registers the wizard in
        // CoreModule). The Contracts edge derives from Harbor.Abstractions
        // (ProviderId/ModelRef) via ExpandAllowed.
        // #1625: that configuration family left Harbor.Application for
        // Harbor.PolicyConfig, so the one edge the leaf carries now points
        // there instead — the leaf never reached into Harbor.Application for
        // anything else.
        ["Harbor.Onboarding"] = new(Layer.Application,
            ["Harbor.PolicyConfig", "Harbor.Abstractions"]),
        // #1625: Harbor.PolicyConfig — the configuration family (HarborConfig,
        // JsonConfigStore, AuthStore, ProviderPresets, the normalizer, the
        // step-budget projection), extracted verbatim from
        // Harbor.Application/Configuration. It binds the contract vocabulary
        // (AgentDefinition, ProviderId / ModelRef / AgentName, PermissionRule),
        // the Harbor.Extensions Ensure.* leaf (Domain) and the #1615 seam port
        // IPermissionConfigStore — the one edge INTO Harbor.Permissions, which
        // is the shape of a subdomain seam: the port is declared by the
        // permissions side and implemented here.
        ["Harbor.PolicyConfig"] = new(Layer.Application,
            ["Harbor.Abstractions", "Harbor.Permissions"]),
        ["Harbor.AgentRuntime"] = new(Layer.Application, ["Harbor.Abstractions", "Harbor.Diagnostics.Abstractions", "Harbor.Extensions",
            // #1623: the extracted loop binds IHookRunner (UserHookGates, CompactionBehavior,
            // ToolDispatcher) — the edge Application keeps on its own row, plus Diagnostics
            // Abstractions for the telemetry measurements the loop publishes.
            "Harbor.Hooks", "Harbor.Application",
            // #1624: the loop reads the session-context cohort — CompactionView,
            // CachingSystemPromptBuilder, MessageConverter, WorkspaceContextSource.
            "Harbor.SessionContext"]),
        // #1624: session-context cohort (Sessions/* — CompactionService, CompactionPolicy,
        // CompactionView, SystemPromptBuilder, CachingSystemPromptBuilder, MessageConverter,
        // TokenTracker, WorkspaceContextSource, WorkspaceInspector, SessionForkService,
        // IsolatedWorkspace, ToolResultContextTrim — plus the ISkillProvider default),
        // verbatim extract from Harbor.Application, one-way edge; reads the residue
        // vocabulary (Resilience contracts for the summary retry, the workspace-context
        // service) via the Application reference and nothing else. Application binds no
        // moved type, so the edge cannot close into a cycle.
        ["Harbor.SessionContext"] = new(Layer.Application, ["Harbor.Abstractions", "Harbor.Extensions",
            "Harbor.Application"]),
        // #1623: agent loop (Agents/AgentLoop..RunBudgetTracker, Agents/Pipeline/*, Resilience impls) —
        // verbatim extract from Harbor.Application, one-way edge; reads the loop vocabulary
        // (Hooks/Sessions/Resources/Telemetry/Resilience contracts) via the Application reference and nothing else.
        ["Harbor.Registries"] = new(Layer.Application, ["Harbor.Abstractions"]),
        ["Harbor.Plugins.Abstractions"] = new(Layer.Application, ["Harbor.Abstractions"]),
        // Runtime is the composition surface over the plugin machinery stack
        // (Host/Storage/Compilation/Instantiation/Registration are its family);
        // classified Infrastructure-plugins rather than Application because of
        // those intra-family edges.
        ["Harbor.Plugins.Runtime"] = new(Layer.Infrastructure,
        [
            "Harbor.Plugins.Hosting", "Harbor.Plugins.Storage",
            "Harbor.Plugins.Compilation", "Harbor.Plugins.Instantiation",
            "Harbor.Plugins.Registration", "Harbor.Plugins.Abstractions",
            "Harbor.Abstractions",
        ]),

        // ---- Infrastructure ---------------------------------------------------
        ["Harbor.Providers.OpenAiCompatible"] = new(Layer.Infrastructure, ["Harbor.Abstractions"]),
        ["Harbor.Providers.Anthropic"] = new(Layer.Infrastructure, ["Harbor.Abstractions"]),
        ["Harbor.Providers.OpenAI"] = new(Layer.Infrastructure, ["Harbor.Abstractions"]),
        ["Harbor.Providers.Ollama"] = new(Layer.Infrastructure, ["Harbor.Abstractions"]),
        ["Harbor.Storage.Jsonl"] = new(Layer.Infrastructure, ["Harbor.Abstractions", "Harbor.Extensions"]),
        ["Harbor.Storage.Memory"] = new(Layer.Infrastructure, ["Harbor.Abstractions"]),
        ["Harbor.Storage.Sqlite"] = new(Layer.Infrastructure, ["Harbor.Abstractions"]),
        ["Harbor.Tools.Builtin"] = new(Layer.Infrastructure,
            ["Harbor.Abstractions", "Harbor.Extensions"]),
        ["Harbor.Lsp"] = new(Layer.Infrastructure, ["Harbor.Abstractions"]),
        // #672: the PTY host owns the spawn, so it also owns the seam the desktop
        // pane launches through and the PermissionRuleset that gates it. That
        // contract (ITerminalPaneLauncher) and PermissionRuleset are both in the
        // Domain facade, which Infrastructure may reference — the direction the
        // whole Infrastructure section already uses. Application cannot hold the
        // implementation instead: it sits a layer ABOVE this assembly.
        ["Harbor.Terminal.Pty"] = new(Layer.Infrastructure, ["Harbor.Abstractions"]),
        ["Harbor.Logging"] = new(Layer.Infrastructure, []),
        ["Harbor.Transport.Remote"] = new(Layer.Infrastructure, ["Harbor.Abstractions.Contracts"]),
        ["Harbor.Telemetry.Core"] = new(Layer.Infrastructure,
            ["Harbor.Diagnostics.Abstractions", "Harbor.Abstractions"]),
        // #450: the IL gate proved this assembly emits no AssemblyRef for
        // Telemetry.Core, so the permission was dead weight.
        ["Harbor.Telemetry.Otlp"] = new(Layer.Infrastructure, []),
        ["Harbor.Ipc.Client"] = new(Layer.Infrastructure,
            ["Harbor.Ipc.Abstractions", "Harbor.Abstractions"]),
        // #450: the IL-based checks proved the Ipc.Abstractions edge is real for
        // InProcess (the in-memory transport binds the shared IPC channel
        // contracts) — an earlier narrowing of this row was wrong and reverted.
        // ADR-088 I2: both endpoints call the shared Harbor.Ipc.Operations layer.
        ["Harbor.Ipc.InProcess"] = new(Layer.Infrastructure,
            ["Harbor.Ipc.Abstractions", "Harbor.Abstractions", "Harbor.Ipc.Operations"]),
        ["Harbor.Ipc.Operations"] = new(Layer.Infrastructure,
            [
                "Harbor.Ipc.Abstractions", "Harbor.Abstractions", "Harbor.Application",
                // ADR-088 I3: InteractionBroker attaches to the concrete PermissionService.
                "Harbor.Permissions",
                "Harbor.Intelligence", "Harbor.PolicyConfig", "Harbor.SessionContext",
                "Harbor.Ui.Framework.Abstractions",
            ]),
        // #450: "Harbor.Application" was permitted but never referenced — an
        // Infrastructure → Application edge that was pure dead permission.
        // ADR-088 I2: the server handlers now call Harbor.Ipc.Operations for the
        // new session/run/settings/auth/panel-data surface.
        ["Harbor.Ipc.Server"] = new(Layer.Infrastructure,
            ["Harbor.Ipc.Abstractions", "Harbor.Abstractions", "Harbor.Ipc.Operations"]),
        // #1734: the manifest reader reads the configuration schema a plugin
        // declares (PluginConfigSchema, PluginConfigField, PluginConfigValue).
        // That vocabulary is contract vocabulary, and the sibling plugin layers
        // (Compilation, Instantiation, Registration) already reference it: the
        // storage layer was the only one of the family that did not, because
        // until now it had nothing of its own to read.
        ["Harbor.Plugins.Storage"] = new(Layer.Infrastructure,
            ["Harbor.Plugins.Abstractions", "Harbor.Abstractions", "Harbor.Extensions"]),
        ["Harbor.Plugins.Compilation"] = new(Layer.Infrastructure,
            ["Harbor.Plugins.Abstractions", "Harbor.Abstractions"]),
        ["Harbor.Plugins.Instantiation"] = new(Layer.Infrastructure,
            ["Harbor.Plugins.Abstractions", "Harbor.Abstractions"]),
        ["Harbor.Plugins.Registration"] = new(Layer.Infrastructure,
            ["Harbor.Plugins.Abstractions", "Harbor.Plugins.Instantiation", "Harbor.Abstractions"]),
        // #450: Storage / Compilation / Instantiation / Registration were permitted
        // but never bound — PluginHost composes the machinery through the
        // Plugins.Abstractions contracts only. That is exactly the "declares 5
        // targets, uses 1" rot #450 was filed for; the four are removed here and
        // their ProjectReferences are tracked as known-vestigial edges.
        //
        // #1722: two of those edges are bound again, and for the reasons the
        // whole family is Infrastructure: the live-composition inventory reads
        // the ONE marker table the registrar dispatches on, so the snapshot and
        // the registrar cannot disagree about which axes a plugin carries, and
        // reading it names the plugin contract's facade (Harbor.Abstractions),
        // which is Domain and always allowed. The other two edges stay vestigial.
        //
        // #1732: Instantiation is permitted again, and the edge is REAL this
        // time: `PluginRuntimeVersions` states the two versions a plugin is
        // checked against (the Harbor version the instantiation layer hands
        // every plugin context, and the manifest schema version the contract
        // layer declares), so the assembly now binds the type and the IL gate
        // sees the reference. It is the same edge Registration already carries.
        //
        // #1738: the plugin INVENTORY (FileSystemPluginInventory) lives here —
        // the plugin runtime's composition root — and it names the manifest
        // reader in Harbor.Plugins.Storage. It is here and not in
        // Harbor.Plugins.Storage because the CLI composition root may not
        // reference the storage layer (slice 3), and the tool that reads the
        // inventory may not bind the plugin layers at all.
        ["Harbor.Plugins.Hosting"] = new(Layer.Infrastructure,
        [
            "Harbor.Abstractions",
            "Harbor.Plugins.Abstractions",
            "Harbor.Plugins.Instantiation",
            "Harbor.Plugins.Registration",
            "Harbor.Plugins.Storage",
        ]),
        // ---- CompositionRoot -----------------------------------------------
        ["Harbor.Hosting"] = new(Layer.CompositionRoot,
        [
            // Wires DI over the whole graph incl. contrib renderers — free tier.
            "Harbor.Abstractions", "Harbor.Abstractions.Contracts",
            "Harbor.Diagnostics.Abstractions", "Harbor.Telemetry.Core",
            "Harbor.Application", "Harbor.Onboarding", "Harbor.Hooks", "Harbor.Permissions", "Harbor.AgentRuntime", "Harbor.SessionContext", "Harbor.Registries",
            // #1626: TuiModule registers IGitQuery -> ProcessGitQuery and CoreModule
            // registers IProviderHealthCheck -> ProviderHealthCheck; the Avalonia
            // composition root registers IFileTreePolicy -> DefaultFileTreePolicy;
            // the CLI Repl binds SkillFreshnessSeeder (namespace preserved).
            "Harbor.Intelligence",
            // #1625: the configuration family — ConfigurationModule registers the
            // config stores and the #1615 PermissionConfigStoreAdapter.
            "Harbor.PolicyConfig",
            "Harbor.Terminal.Abstractions", "Harbor.Ui.Framework.State",
            // ADR-088 I2: IpcModule resolves IDiagnosticsPanel for the shared
            // daemon operations panel-data layer.
            "Harbor.Ui.Framework.Abstractions",
            // #667/ADR-088 F2: FileTreeLoader and GitService are registered in
            // TuiModule from Harbor.Ui.App.Services; Hosting no longer binds any
            // generic Ui.Framework.Services type directly.
            "Harbor.Ui.App",
            "Harbor.Storage.Jsonl", "Harbor.Storage.Memory", "Harbor.Tui.AnsiPlain",
            "Harbor.Tui.CellForge",
            // #536: the theme marketplace's persistence half — ThemeStore and
            // ThemeDirectoryWatcher, implementing the IThemeStore port that stayed
            // in the DesignSystem leaf. It is an edge UPWARD on purpose: the leaf
            // cannot hold the I/O (it is IsPackable with an EMPTY allowed set), and
            // Infrastructure may not reference Presentation, so the composition root
            // is the layer the move fits. Application cannot hold it either — it sits
            // below Infrastructure, and the whole Infrastructure section already uses
            // "outer → inner" edges. The reference is real (Harbor.Hosting.Themes
            // names HarborTheme, ThemeJson and IThemeStore), so the IL gate would
            // redden if this permission were dropped.
            "Harbor.DesignSystem",
            "Harbor.Providers.Ollama", "Harbor.Providers.OpenAiCompatible", "Harbor.Providers.Anthropic", "Harbor.Providers.OpenAI", "Harbor.Storage.Sqlite", "Harbor.Tools.Builtin", "Harbor.Lsp", "Harbor.Ipc.Abstractions",
            "Harbor.Ipc.InProcess", "Harbor.Ipc.Server", "Harbor.Ipc.Client", "Harbor.Ipc.Operations",
            // #450: "Harbor.Plugins.Runtime" was permitted but never bound —
            // the composition root composes the
            // plugin family through Plugins.Hosting/Abstractions and the session
            // slice through Hosting's own modules. Dead permission, removed.
            // #1055s3: Storage/Compilation/Instantiation/Registration were the
            // in-process compile pipeline; the composition root binds none of
            // them any more, so only the Hosting edge below stays.
            "Harbor.Plugins.Hosting",
            // #1738: the plugin INVENTORY. The composition root builds the one
            // FileSystemPluginInventory the agent-facing plugin_manager tool
            // and the /plugins panel both read — and the implementation lives
            // in Harbor.Plugins.Hosting, because the composition root may not
            // reference Harbor.Plugins.Storage (slice 3: the CLI assembly must
            // not bind the in-process compile pipeline).
            // LoadedPlugin handle (StartupPluginLoad/PluginReloadService):
            "Harbor.Plugins.Abstractions",
        ]),
    };

    /// <summary>
    ///     Every src assembly the matrix classifies as <see cref="Layer.Presentation" />,
    ///     in declaration order of <see cref="Matrix" />.
    /// </summary>
    /// <remarks>
    ///     Consumed by <c>PresentationCapabilityRules.cs</c> (#455) so the
    ///     Presentation capability rules and the reference matrix can never drift
    ///     apart: a new Presentation src project becomes capability-enforced the
    ///     moment it gets a matrix row — no second list to forget to update.
    /// </remarks>
    public static string[] PresentationLayerAssemblies()
        => Matrix.Where(kv => kv.Value.Layer == Layer.Presentation).Select(kv => kv.Key).ToArray();

    /// <summary>
    ///     Allowed set plus implicit edges:
    ///     - referencing <c>Harbor.Abstractions</c> implies
    ///       <c>Harbor.Abstractions.Contracts</c> (the facade re-exports contract
    ///       types, so consumer IL legitimately emits the Contracts AssemblyRef);
    ///     - plus this row's documented exceptions.
    /// </summary>
    internal static HashSet<string> ExpandAllowed(string name, Row row)
    {
        var allowed = row.Allowed.ToHashSet();
        if (allowed.Contains("Harbor.Abstractions"))
        {
            allowed.Add("Harbor.Abstractions.Contracts");
        }
        if (DocumentedExceptions.TryGetValue(name, out var exc))
        {
            allowed.UnionWith(exc.Select(e => e.Target));
        }
        return allowed;
    }

    /// <summary>
    ///     Every src assembly's ACTUAL Harbor references must be a subset of its
    ///     declared Allowed set (plus documented exceptions). Fails listing each
    ///     unexpected edge, so one run reports all regressions.
    /// </summary>
    [Test]
    public async Task EverySrcAssembly_ReferenceSet_MatchesMatrix()
    {
        var loaded = ArchitectureTestHelpers.LoadHarborAssemblies();
        var failures = new List<string>();

        foreach (string name in AllSrcAssemblies)
        {
            if (!loaded.TryGetValue(name, out var asm))
            {
                failures.Add($"{name}: assembly not loaded — missing ProjectReference in Harbor.Architecture.Tests.csproj?");
                continue;
            }

            if (!Matrix.TryGetValue(name, out var row))
            {
                failures.Add($"{name}: no matrix row");
                continue;
            }

            var allowed = ExpandAllowed(name, row);
            foreach (string actualRef in ArchitectureTestHelpers.GetReferencedAssemblyNames(asm))
            {
                if (!actualRef.StartsWith("Harbor", StringComparison.Ordinal))
                {
                    continue;
                }
                if (!allowed.Contains(actualRef))
                {
                    failures.Add($"{name} -> {actualRef}: not in Allowed set (layer {row.Layer})");
                }
            }
        }

        await Assert.That(failures.Count).IsEqualTo(0)
            .Because(string.Join("\n", failures));
    }

    /// <summary>
    ///     Table-level guard: the Allowed sets themselves must respect the layer
    ///     rules, so a future matrix edit cannot smuggle a violation past check 1
    ///     by pre-declaring it as "allowed". Exceptions must go through
    ///     <see cref="DocumentedExceptions" /> with a reason instead.
    /// </summary>
    [Test]
    public async Task MatrixTable_RespectsLayerRules()
    {
        List<string> failures = FindMatrixLayerViolations(Matrix);

        await Assert.That(failures).IsEmpty();
    }

    /// <summary>
    ///     Planted wrong-edge control for the table-level rule check, mirroring
    ///     <c>NetArchLayerRules.PositiveControl_NetArchDependencyMatcher_ReportsARealReference</c>.
    ///     The check walks the Allowed sets and expects no violation; a check that
    ///     stopped resolving layer names would leave every row green. This test
    ///     derives real assembly names from the live matrix and plants one Domain →
    ///     Infrastructure edge through the same checker, which MUST report it.
    /// </summary>
    [Test]
    public async Task PositiveControl_MatrixTableChecker_ReportsAPlantedWrongEdge()
    {
        string domain = Matrix.First(kv => kv.Value.Layer == Layer.Domain).Key;
        string infrastructure = Matrix.First(kv => kv.Value.Layer == Layer.Infrastructure).Key;

        var planted = new Dictionary<string, Row>(Matrix, StringComparer.Ordinal)
        {
            [domain] = new Row(Layer.Domain, [infrastructure]),
        };

        List<string> failures = FindMatrixLayerViolations(planted);
        string expected = $"{domain} ({Layer.Domain}) -> {infrastructure} ({Layer.Infrastructure}): violates layer rules";

        await Assert.That(failures.Any(f => f.StartsWith(expected, StringComparison.Ordinal))).IsTrue()
            .Because(
                "a planted Domain -> Infrastructure edge must be reported by the same checker the "
                + "real matrix uses; a checker that reports nothing cannot enforce any row. Reported: "
                + string.Join("; ", failures));
    }

    private static List<string> FindMatrixLayerViolations(IReadOnlyDictionary<string, Row> matrix)
    {
        string? Family(string asm) => asm switch
        {
            var n when n.StartsWith("Harbor.Plugins.", StringComparison.Ordinal) => "plugins",
            var n when n.StartsWith("Harbor.Ipc.", StringComparison.Ordinal) => "ipc",
            var n when n.StartsWith("Harbor.Telemetry.", StringComparison.Ordinal) => "telemetry",
            _ => null,
        };

        var layers = matrix.ToDictionary(kv => kv.Key, kv => kv.Value.Layer);
        var failures = new List<string>();

        foreach (var (from, row) in matrix)
        {
            foreach (string to in row.Allowed)
            {
                if (!layers.TryGetValue(to, out var toLayer))
                {
                    // contrib renderers referenced by Hosting — out of matrix scope.
                    if (row.Layer == Layer.CompositionRoot) continue;
                    failures.Add($"{from} -> {to}: target has no matrix row");
                    continue;
                }

                bool ok = row.Layer switch
                {
                    Layer.Domain => toLayer == Layer.Domain,
                    Layer.Presentation => toLayer is Layer.Domain or Layer.Presentation,
                    Layer.Application => toLayer is Layer.Domain or Layer.Application,
                    Layer.Infrastructure => toLayer is Layer.Domain or Layer.Application
                        || (toLayer == Layer.Infrastructure && Family(to) == Family(from)),
                    Layer.CompositionRoot => true,
                    _ => false,
                };

                if (!ok)
                {
                    failures.Add(
                        $"{from} ({row.Layer}) -> {to} ({toLayer}): violates layer rules; " +
                        "move to DocumentedExceptions with a reason if legitimate");
                }
            }
        }

        return failures;
    }

    /// <summary>
    ///     Every exception entry must actually be needed by its row's Allowed
    ///     set complement — i.e. correspond to a real current reference — so the
    ///     exception list cannot rot into blanket permissions.
    /// </summary>
    [Test]
    public async Task DocumentedExceptions_AllCurrentlyRealized()
    {
        var loaded = ArchitectureTestHelpers.LoadHarborAssemblies();
        var failures = new List<string>();

        foreach (var (from, excs) in DocumentedExceptions)
        {
            if (!loaded.TryGetValue(from, out var asm))
            {
                failures.Add($"{from}: assembly not loaded but has exception entries");
                continue;
            }

            var refs = ArchitectureTestHelpers.GetReferencedAssemblyNames(asm);
            foreach (var exc in excs)
            {
                if (!refs.Contains(exc.Target))
                {
                    failures.Add($"{from} -> {exc.Target}: exception is stale (reference no longer exists); remove it");
                }
            }
        }

        await Assert.That(failures.Count).IsEqualTo(0)
            .Because(string.Join("\n", failures));
    }

    /// <summary>
    ///     Coverage guard: every assembly named in <see cref="AllSrcAssemblies" />
    ///     must have a matrix row, and vice versa. Adding a src project without
    ///     enforcement fails here loudly instead of silently skipping.
    /// </summary>
    [Test]
    public async Task Matrix_CoversExactlyTheSrcInventory()
    {
        var inventory = AllSrcAssemblies.ToHashSet();
        var rows = Matrix.Keys.ToHashSet();

        var missingRows = inventory.Except(rows).ToList();
        var orphanRows = rows.Except(inventory).ToList();

        await Assert.That(missingRows).IsEmpty();
        await Assert.That(orphanRows).IsEmpty();
    }

    [Test]
    public async Task IpcOperationsAssembly_IsClassifiedInfrastructure()
    {
        Assembly operations = typeof(Harbor.Ipc.Operations.HarborDaemonOperations).Assembly;
        string name = operations.GetName().Name!;

        await Assert.That(Matrix.ContainsKey(name)).IsTrue()
            .Because($"the shared IPC operations assembly '{name}' must have a matrix row");
        await Assert.That(Matrix[name].Layer).IsEqualTo(Layer.Infrastructure);
    }
}
