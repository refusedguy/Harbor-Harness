using Harbor.Abstractions.Models;
using Harbor.Application.Agents;
using Harbor.Registries.Tools;
using Harbor.Plugins.Hosting;
using Harbor.Plugins.Runtime;
using Harbor.Providers.Anthropic;
using Harbor.Providers.Ollama;
using Harbor.Providers.OpenAI;
using Harbor.Providers.OpenAiCompatible;
using Harbor.Storage.Jsonl;
using Harbor.Storage.Memory;
using Harbor.Storage.Sqlite;
using Harbor.Tools.Builtin;
using Harbor.Tui.AnsiPlain;
using Harbor.Ui.Framework.State;
using Harbor.Abstractions.Models;
using Harbor.Terminal.Abstractions.Renderers;
// AgentLoop — now lives in Harbor.Application.dll, kept in Harbor.Application.Agents namespace for backward compat
// InMemoryMcpRegistry — now lives in Harbor.Registries.dll, kept in Harbor.Registries.Tools namespace for backward compat
// Alternative TUI renderers (Spectre/Fullscreen/SpectreTui/TerminalGui/Termina/RazorConsole)
// moved to contrib/tui in sprint 2 — outside the main solution's layer scope.

namespace Harbor.Architecture.Tests;
/// <summary>
///     Layer-dependency tests — mechanically enforce the layering invariants
///     declared in <c>docs/ARCHITECTURE_LAYERS.md</c> §2 (the canonical
///     allowed/forbidden reference matrix).
/// </summary>
/// <remarks>
///     <para>
///         Each test loads a Harbor assembly via a type defined in it, then calls
///         <see cref="Assembly.GetReferencedAssemblies" /> to verify the dependency
///         direction. The tests intentionally use plain reflection — no NetArchTest
///         DSL and no IL reading — so THIS file needs nothing beyond the BCL.
///         The project does declare <c>Mono.Cecil</c>, but for the capability
///         rules (PresentationCapabilityRules.cs, RendererEventSeamRule.cs);
///         this file does not use it.
///     </para>
///     <para>
///         <b>Why these tests exist:</b> the previous build had stale
///         <c>&lt;ProjectReference Include="..\Harbor.Core\..." /&gt;</c> entries in
///         every Infrastructure project (Providers.*, Storage.*) and in
///         Harbor.Scripting, even though no <c>using Harbor.Core.*</c> appeared in
///         the code. These vestigial references violated the Clean Architecture
///         rule "Infrastructure depends on Domain only". The architecture tests
///         catch such regressions before they reach <c>main</c>.
///     </para>
///     <para>
///         The Harbor.Core assembly those stale entries pointed at was itself an
///         empty facade and was deleted in #451 — the reason those references
///         were vestigial in the first place. The names below therefore refer to
///         the layer, not to a project: "Application layer" means
///         Harbor.Application + Harbor.Registries.
///     </para>
/// </remarks>
public class LayerDependencyTests
{
    // The set of "Application or Infrastructure" Harbor assemblies that the Domain
    // layer (Harbor.Abstractions, Harbor.Terminal.Abstractions) must NOT reference.
    // Harbor.Application and Harbor.Registries are Application-layer assemblies
    // that the Domain layer must also not reference.
    internal static readonly string[] NonDomainHarborAssemblies =
    [
        "Harbor.Application",
        // #1614: onboarding one-way leaf, Application-layer sibling like Hooks.
        "Harbor.Onboarding",
        "Harbor.Hooks",
        "Harbor.Permissions",
        // #1625: the configuration family, an Application-layer sibling.
        "Harbor.PolicyConfig",
        "Harbor.Registries",
        "Harbor.Plugins.Runtime",
        "Harbor.Providers.OpenAiCompatible",
        "Harbor.Providers.Anthropic",
        "Harbor.Providers.OpenAI",
        "Harbor.Providers.Ollama",
        "Harbor.Storage.Jsonl",
        "Harbor.Storage.Memory",
        "Harbor.Storage.Sqlite",
        "Harbor.Tools.Builtin",
        "Harbor.App.Cli"
    ];

    // The set of Harbor assemblies that Infrastructure projects must NOT reference.
    // (Infrastructure → Domain only; never Application, never other Infrastructure,
    // never Presentation.)
    internal static readonly string[] NonDomainNonSelfHarborAssemblies =
    [
        "Harbor.Application",
        // #1614: onboarding one-way leaf, Application-layer sibling like Hooks.
        "Harbor.Onboarding",
        "Harbor.Hooks",
        "Harbor.Permissions",
        // #1625: the configuration family, an Application-layer sibling.
        "Harbor.PolicyConfig",
        "Harbor.Registries",
        "Harbor.Plugins.Runtime",
        "Harbor.App.Cli"
    ];

    /// <summary>
    ///     Harbor.Abstractions (Domain) must reference ZERO other Harbor assemblies.
    /// </summary>
    [Test]
    public async Task Abstractions_HasNoHarborProjectReferences()
    {
        var asm = typeof(Session).Assembly;
        var violations = ArchitectureTestHelpers.FindForbiddenReferences(asm, NonDomainHarborAssemblies);
        await Assert.That(violations).IsEmpty();
    }

    /// <summary>
    ///     Harbor.Terminal.Abstractions (Domain vocabulary: ITuiRenderer,
    ///     ITuiRenderContext, ViewRegistry) may reference Harbor.Abstractions and
    ///     the Ui.Framework family it is layered on, but nothing else from Harbor.
    ///     ROP-D Z2: this test previously probed <c>typeof(UiStore)</c>, which
    ///     lives in Harbor.Ui.Framework.State (Presentation) — Terminal.Abstractions
    ///     itself had zero layer rules. The known
    ///     Terminal.Abstractions → Harbor.Ui.Framework edge is documented tech debt
    ///     (see docs/ROADMAP.md "Circular project reference workaround").
    /// </summary>
    [Test]
    public async Task TuiAbstractions_ReferencesOnlyAbstractions()
    {
        var asm = typeof(ITuiRenderContext).Assembly;
        string[] forbidden = NonDomainHarborAssemblies
            .Where(n => n != "Harbor.Abstractions")
            .ToArray();
        var violations = ArchitectureTestHelpers.FindForbiddenReferences(asm, forbidden);
        await Assert.That(violations).IsEmpty();
    }

    /// <summary>
    ///     Harbor.Ui.Framework.State (Presentation state store) may reference
    ///     Harbor.Abstractions + Harbor.Ui.Framework.Abstractions only — NOT
    ///     Application / Infrastructure / sibling Presentation projects.
    /// </summary>
    [Test]
    public async Task UiFrameworkState_ReferencesOnlyAbstractionsFamily()
    {
        var asm = typeof(UiStore<UiState, AppMsg, TuiEffect>).Assembly;
        string[] forbidden = NonDomainHarborAssemblies
            .Where(n => n != "Harbor.Abstractions")
            .Append("Harbor.Terminal.Abstractions")
            .ToArray();
        var violations = ArchitectureTestHelpers.FindForbiddenReferences(asm, forbidden);
        await Assert.That(violations).IsEmpty();
    }

    /// <summary>
    ///     Harbor.Application (use-case layer) may reference
    ///     Harbor.Abstractions only — NOT Harbor.Registries, NOT Tui.Abstractions,
    ///     NOT any Infrastructure / Presentation project, NOT sibling Application
    ///     projects (Plugins.Runtime, Scripting).
    /// </summary>
    [Test]
    public async Task Application_ReferencesOnlyAbstractions()
    {
        var asm = typeof(AgentLoop).Assembly;
        string[] forbidden =
        [
            "Harbor.Registries",
            // #1625: the configuration family left this assembly; nothing in
            // the residue binds a Harbor.PolicyConfig type, and the edge is
            // forbidden here so it cannot creep back in.
            "Harbor.PolicyConfig",
            "Harbor.Terminal.Abstractions",
            "Harbor.Plugins.Runtime",
            "Harbor.Plugins.Abstractions",
            "Harbor.Plugins.Storage",
            "Harbor.Plugins.Compilation",
            "Harbor.Plugins.Instantiation",
            "Harbor.Plugins.Registration",
            "Harbor.Plugins.Hosting",
                "Harbor.Scripting.Abstractions",
            "Harbor.Scripting.Storage",
            "Harbor.Scripting.Compilation",
            "Harbor.Scripting.Engines",
            "Harbor.Scripting.Bridge",
            "Harbor.Scripting.Hosting",
            "Harbor.Providers.OpenAiCompatible",
            "Harbor.Providers.Anthropic",
            "Harbor.Providers.OpenAI",
            "Harbor.Providers.Ollama",
            "Harbor.Storage.Jsonl",
            "Harbor.Storage.Memory",
            "Harbor.Storage.Sqlite",
            "Harbor.Tools.Builtin",
            "Harbor.App.Cli"
        ];
        var violations = ArchitectureTestHelpers.FindForbiddenReferences(asm, forbidden);
        await Assert.That(violations).IsEmpty();
    }

    /// <summary>
    ///     Harbor.Registries (registry implementations) may
    ///     reference Harbor.Abstractions only — NOT Harbor.Application, NOT
    ///     Tui.Abstractions, NOT any Infrastructure / Presentation project, NOT
    ///     sibling Application projects.
    /// </summary>
    [Test]
    public async Task Registries_ReferencesOnlyAbstractions()
    {
        var asm = typeof(InMemoryMcpRegistry).Assembly;
        string[] forbidden =
        [
            "Harbor.Application",
            "Harbor.Terminal.Abstractions",
            "Harbor.Plugins.Runtime",
            "Harbor.Plugins.Abstractions",
            "Harbor.Plugins.Storage",
            "Harbor.Plugins.Compilation",
            "Harbor.Plugins.Instantiation",
            "Harbor.Plugins.Registration",
            "Harbor.Plugins.Hosting",
                "Harbor.Scripting.Abstractions",
            "Harbor.Scripting.Storage",
            "Harbor.Scripting.Compilation",
            "Harbor.Scripting.Engines",
            "Harbor.Scripting.Bridge",
            "Harbor.Scripting.Hosting",
            "Harbor.Providers.OpenAiCompatible",
            "Harbor.Providers.Anthropic",
            "Harbor.Providers.OpenAI",
            "Harbor.Providers.Ollama",
            "Harbor.Storage.Jsonl",
            "Harbor.Storage.Memory",
            "Harbor.Storage.Sqlite",
            "Harbor.Tools.Builtin",
            "Harbor.App.Cli"
        ];
        var violations = ArchitectureTestHelpers.FindForbiddenReferences(asm, forbidden);
        await Assert.That(violations).IsEmpty();
    }

    // #451: Core_ReferencesOnlyApplicationAndRegistriesAndAbstractions was
    // removed together with the empty Harbor.Core facade it guarded. A facade
    // has no layers of its own to constrain, and the invariant it stood in for
    // is now enforced directly — and more strictly — by FullLayerMatrixTests
    // (per-assembly reference-set check + table-level layer-rule check over
    // every src row) plus the NetArch_Application_* / NetArch_Registries_* rules
    // in NetArchLayerRules.cs, which name both real owners instead of the facade.

    /// <summary>
    ///     Harbor.Plugins.Runtime (Application) may reference Harbor.Abstractions
    ///     and Harbor.Terminal.Abstractions (it needs ITuiPlugin for plugin-contributed
    ///     panels) but NOT Harbor.Application / Harbor.Registries
    ///     (Application must not cross-reference), NOT Harbor.Scripting, NOT
    ///     Infrastructure, NOT Presentation.
    /// </summary>
    [Test]
    public async Task PluginsRuntime_ReferencesOnlyAbstractions()
    {
        var asm = typeof(PluginHost).Assembly;
        string[] forbidden =
        [
            "Harbor.Application",
            "Harbor.Registries",
                "Harbor.Providers.OpenAiCompatible",
            "Harbor.Providers.Anthropic",
            "Harbor.Providers.OpenAI",
            "Harbor.Providers.Ollama",
            "Harbor.Storage.Jsonl",
            "Harbor.Storage.Memory",
            "Harbor.Storage.Sqlite",
            "Harbor.Tools.Builtin",
            "Harbor.App.Cli"
        ];
        var violations = ArchitectureTestHelpers.FindForbiddenReferences(asm, forbidden);
        await Assert.That(violations).IsEmpty();
    }

    /// <summary>
    ///     Every Harbor.Providers.* (Infrastructure) project may reference
    ///     Harbor.Abstractions only — NOT the Application layer, NOT other Providers.
    /// </summary>
    [Test]
    [MethodDataSource(nameof(ProviderAssemblies))]
    public async Task Providers_ReferencesOnlyAbstractions(Assembly asm)
    {
        var violations = ArchitectureTestHelpers.FindForbiddenReferences(
            asm,
            NonDomainNonSelfHarborAssemblies
                .Concat(new[]
                {
                    "Harbor.Terminal.Abstractions",
                    "Harbor.Providers.OpenAiCompatible",
                    "Harbor.Providers.Anthropic",
                    "Harbor.Providers.OpenAI",
                    "Harbor.Providers.Ollama",
                    "Harbor.Storage.Jsonl",
                    "Harbor.Storage.Memory",
                    "Harbor.Storage.Sqlite",
                    "Harbor.Tools.Builtin"
                })
                .Where(n => n != asm.GetName().Name)
                .ToArray());
        await Assert.That(violations).IsEmpty();
    }

    /// <summary>
    ///     Every Harbor.Storage.* (Infrastructure) project may reference
    ///     Harbor.Abstractions only — NOT the Application layer, NOT other Storage.
    /// </summary>
    [Test]
    [MethodDataSource(nameof(StorageAssemblies))]
    public async Task Storage_ReferencesOnlyAbstractions(Assembly asm)
    {
        var violations = ArchitectureTestHelpers.FindForbiddenReferences(
            asm,
            NonDomainNonSelfHarborAssemblies
                .Concat(new[]
                {
                    "Harbor.Terminal.Abstractions",
                    "Harbor.Providers.OpenAiCompatible",
                    "Harbor.Providers.Anthropic",
                    "Harbor.Providers.OpenAI",
                    "Harbor.Providers.Ollama",
                    "Harbor.Storage.Jsonl",
                    "Harbor.Storage.Memory",
                    "Harbor.Storage.Sqlite",
                    "Harbor.Tools.Builtin"
                })
                .Where(n => n != asm.GetName().Name)
                .ToArray());
        await Assert.That(violations).IsEmpty();
    }

    /// <summary>
    ///     Harbor.Tools.Builtin (Infrastructure) may reference Harbor.Abstractions
    ///     only — NOT the Application layer.
    /// </summary>
    [Test]
    public async Task ToolsBuiltin_ReferencesOnlyAbstractions()
    {
        var asm = typeof(ReadTool).Assembly;
        var violations = ArchitectureTestHelpers.FindForbiddenReferences(
            asm,
            NonDomainNonSelfHarborAssemblies
                .Concat(new[]
                {
                    "Harbor.Terminal.Abstractions",
                    "Harbor.Providers.OpenAiCompatible",
                    "Harbor.Providers.Anthropic",
                    "Harbor.Providers.OpenAI",
                    "Harbor.Providers.Ollama",
                    "Harbor.Storage.Jsonl",
                    "Harbor.Storage.Memory",
                    "Harbor.Storage.Sqlite"
                })
                .ToArray());
        await Assert.That(violations).IsEmpty();
    }

    /// <summary>
    ///     Every concrete Harbor.Tui.* renderer (Presentation) may reference
    ///     Harbor.Abstractions + Harbor.Terminal.Abstractions only — NOT
    ///     Harbor.Application / Harbor.Registries, NOT Infrastructure.
    /// </summary>
    [Test]
    [MethodDataSource(nameof(TuiRendererAssemblies))]
    public async Task TuiRenderers_ReferencesOnlyAbstractionsAndTuiAbstractions(Assembly asm)
    {
        string[] forbidden =
        [
            "Harbor.Application",
            "Harbor.Registries",
            "Harbor.Plugins.Runtime",
                "Harbor.Providers.OpenAiCompatible",
            "Harbor.Providers.Anthropic",
            "Harbor.Providers.OpenAI",
            "Harbor.Providers.Ollama",
            "Harbor.Storage.Jsonl",
            "Harbor.Storage.Memory",
            "Harbor.Storage.Sqlite",
            "Harbor.Tools.Builtin",
            "Harbor.App.Cli"
        ];
        var violations = ArchitectureTestHelpers.FindForbiddenReferences(asm, forbidden);
        await Assert.That(violations).IsEmpty();
    }

    /// <summary>
    ///     Sanity check: the test project itself loads every Harbor assembly —
    ///     if any are missing, the per-assembly tests would silently skip. This
    ///     test fails loudly if the count drops below the expected baseline.
    /// </summary>
    [Test]
    public async Task AllExpectedHarborAssembliesAreLoaded()
    {
        // Sanity probe: touch a type from Harbor.Plugins.Runtime so its assembly
        // is force-loaded into the AppDomain. (It is a leaf-level project
        // referenced transitively by the test csproj but not touched by any
        // typeof() probe in the per-assembly tests above; without this nudge
        // it may not yet be loaded when this sanity check runs.)
        _ = typeof(CompiledPlugin).Assembly.GetName().Name;
        // Harbor.Tools.Builtin is an empty facade after the S2 split —
        // it forwards to the 14 Harbor.Tools.<Name> leaf projects. Touch its
        // FacadeMarker so it shows up in the inventory below.
        _ = typeof(Tools.Builtin.FacadeMarker).Assembly.GetName().Name;

        var loaded = ArchitectureTestHelpers.LoadHarborAssemblies();
        // ROP-D Z2: the expected inventory now lives in FullLayerMatrixTests
        // (single source of truth covering every main-solution src assembly).
        // Update THAT list when adding a new Harbor project — this test then
        // fails if a ProjectReference is accidentally removed from this test
        // project (which would silently make the per-assembly tests skip).
        string[] expected = FullLayerMatrixTests.AllSrcAssemblies;
        var missing = expected.Where(n => !loaded.ContainsKey(n)).ToList();
        await Assert.That(missing).IsEmpty();
    }

    /// <summary>
    ///     Positive control for the forbidden-reference matcher itself (#1730).
    ///     The layer rules above all call <c>FindForbiddenReferences</c> with a
    ///     forbidden set they expect to find EMPTY. A matcher that stopped
    ///     matching (an empty reference set, a broken <c>Contains</c>) would
    ///     make every one of them green for the wrong reason, and the liveness
    ///     check in EnforcerIntegrityTests would not see it - that check proves
    ///     the NAMES are real, not that the matcher reports a hit.
    ///     <para>
    ///         This test plants an offender without adding a project reference:
    ///         it takes a name the probed assembly really references and puts
    ///         that name in the forbidden set. The matcher must report exactly
    ///         that name. The name is derived from the assembly's own metadata,
    ///         so the control stays narrow - it cannot fail on legitimate code
    ///         or drift when a layer is refactored. If the matcher cannot report
    ///         a dependency that is provably there, none of the layer rules
    ///         above can be believed.
    ///     </para>
    /// </summary>
    [Test]
    public async Task PositiveControl_FindForbiddenReferences_ReportsARealReference()
    {
        var asm = typeof(AgentLoop).Assembly; // Harbor.Application
        var refs = ArchitectureTestHelpers.GetReferencedAssemblyNames(asm);
        await Assert.That(refs.Count)
            .IsGreaterThan(0)
            .Because("the probe assembly has no AssemblyRef at all - the matcher would be vacuous for every rule above");

        // Plant the offender: a name that is really in this assembly's reference
        // set. Harbor.Application legitimately binds Harbor.Abstractions; taking
        // the first real Harbor reference keeps the control independent of which
        // edge a future refactor drops, as long as any Harbor edge remains.
        string referenced = refs.First(n => n.StartsWith("Harbor.", StringComparison.Ordinal));
        var reported = ArchitectureTestHelpers.FindForbiddenReferences(asm, referenced);

        await Assert.That(reported.Count)
            .IsEqualTo(1)
            .Because("a forbidden set holding a name the assembly really references must yield exactly one hit; a matcher that returns nothing cannot enforce any layer rule");
        await Assert.That(reported[0])
            .IsEqualTo(referenced)
            .Because("the hit must be the planted name - a different hit means the matcher is reporting something other than what it was asked to find");
    }

    /// <summary>Provider assemblies to test, sourced as method data for TUnit.</summary>
    public static IEnumerable<Assembly> ProviderAssemblies()
    {
        yield return typeof(OpenAiCompatibleLlmClient).Assembly;
        yield return typeof(AnthropicLlmClient).Assembly;
        yield return typeof(OpenAILlmClient).Assembly;
        yield return typeof(OllamaLlmClient).Assembly;
    }

    /// <summary>Storage assemblies to test, sourced as method data for TUnit.</summary>
    public static IEnumerable<Assembly> StorageAssemblies()
    {
        yield return typeof(JsonlSessionStore).Assembly;
        yield return typeof(MemorySessionStore).Assembly;
        yield return typeof(SqliteSessionStore).Assembly;
    }

    /// <summary>TUI renderer assemblies to test, sourced as method data for TUnit.
    /// Only main-solution renderers are probed; contrib renderers (Spectre,
    /// Fullscreen, SpectreTui, TerminalGui, Termina, RazorConsole) moved out of
    /// scope in sprint 2.</summary>
    public static IEnumerable<Assembly> TuiRendererAssemblies()
    {
        yield return typeof(AnsiTuiRenderer).Assembly;
        yield return typeof(PlainTuiRenderer).Assembly;
    }
}
