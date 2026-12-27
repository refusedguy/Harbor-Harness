using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Providers;
using Harbor.Abstractions.Sessions;
using Harbor.Abstractions.Tools;
using Harbor.Hosting.Rendering;
using Harbor.Storage.Jsonl;
using Harbor.Storage.Memory;
using Harbor.TestKit;
using Harbor.Tui.AnsiPlain;
using Harbor.Terminal.Abstractions;
using Harbor.Terminal.Abstractions.Renderers;
using Harbor.Ui.Framework.State;
using CSharpFunctionalExtensions;
using Microsoft.Extensions.DependencyInjection;

namespace Harbor.Hosting.Tests;

/// <summary>
///     Composition-root mirrors for the release presets (di-design §6.3 Ф2.7):
///     each preset must resolve its declared subset and must NOT resolve what
///     it excludes. Also pins the composition-order invariant §3.5 — registries
///     are frozen BEFORE they are published into the container (the resolved
///     snapshot already contains every tool registered during composition).
/// </summary>
[NotInParallel("hosting")]
public class RegistrationCompositionTests
{
    // ── helpers ──────────────────────────────────────────────────────────

    private static string TempHarborDir() =>
        Path.Combine(Path.GetTempPath(), "harbor-hosting-tests", Guid.NewGuid().ToString("N"));

    private static IReadOnlyList<string> ToolNames(IServiceProvider sp) =>
        sp.GetRequiredService<IToolRegistry>()
            .GetAllTools()
            .Select(t => t.Name.Value)
            .ToArray();

    // ── Full preset (CLI default) ────────────────────────────────────────

    [Test]
    public async Task AddHarbor_Full14_RegistersExactlyTheTwentyFiveBuiltinTools()
    {
        using var sp = CompositionFixtures.Compose(new HarborComposeOptions { HarborDir = TempHarborDir(), DefaultStorageBackend = "memory" });

        var names = ToolNames(sp);
        // Full preset: 10 standard (read/write/edit/bash/glob/grep/ls/patch/notebook/tree)
        // + skill + lsp + harbor_inspect (the read-only runtime catalog) + 6 full-only
        // (task/webfetch/ripgrep/mcp/read_mcp_resource/mcp_prompt)
        // + session_read/session_steer (registered when a session store is composed)
        // + plugin_manager (registered when the plugin runtime is compiled in — #1738)
        // + goal (#1761, the goal axis — registered whatever the store is, so the
        //   round prompt never names a tool the turn was not offered)
        // + ask_user_question (#1759, the model-facing question channel)
        // + spill_read (#1748 — the way back to a spilled tool output)
        // = 25.
        //
        // #557: this assertion used to be `IsGreaterThanOrEqualTo(expected.Length)`
        // against an 18-name manifest that had already rotted — `session_read` and
        // `session_steer` were missing — and it was GREEN, which is the whole
        // problem. A guard weakened until it stops failing is not a guard. The
        // comparison is now exact-set: a name that stops registering, a name that
        // starts registering without a row here, and a duplicate all fail.
        var expectedFull = new[]
        {
            "read", "write", "edit", "bash", "glob", "grep", "ls", "skill",
            "task", "webfetch", "session_read", "session_steer",
            "patch", "notebook", "ripgrep", "tree", "lsp",
            "mcp", "read_mcp_resource", "mcp_prompt", "spill_read",
            "harbor_inspect",
            "plugin_manager", "goal", "ask_user_question",
        };

        await Assert.That(names.Count).IsEqualTo(expectedFull.Length)
            .Because("the manifest and the registry must agree exactly; a silent "
                     + "drift in either direction is what this test exists to catch");
        await Assert.That(names.OrderBy(n => n, StringComparer.Ordinal).ToArray())
            .IsEquivalentTo(expectedFull.OrderBy(n => n, StringComparer.Ordinal).ToArray());
    }

    // ── Standard preset (desktop subset) ─────────────────────────────────

    [Test]
    public async Task AddHarbor_Standard10_RegistersDesktopSubset_WithoutFullOnlyTools()
    {
        using var sp = CompositionFixtures.Compose(new HarborComposeOptions
        {
            HarborDir = TempHarborDir(),
            DefaultStorageBackend = "memory",
            ToolSet = HarborToolSetKind.Standard10,
            IncludeMcpTools = false,
        });

        var names = ToolNames(sp);
        // 10 classic tools + lsp + skill + harbor_inspect + goal (#1761 — the
        // goal axis is registered whatever the store is, so a round prompt
        // never names a tool the turn was not offered) + spill_read (#1748 —
        // the spill read is not a full-only tool: a pointer without a way to
        // read it back would be a lie).
        await Assert.That(names.Count).IsEqualTo(15);
        foreach (string safe in new[] { "read", "write", "edit", "bash", "glob", "grep", "ls", "patch", "notebook", "tree", "lsp", "skill", "harbor_inspect", "goal", "spill_read" })
        {
            await Assert.That(names).Contains(safe);
        }

        foreach (string fullOnly in new[] { "task", "webfetch", "ripgrep", "mcp", "read_mcp_resource", "mcp_prompt", "plugin_manager", "ask_user_question" })
        {
            await Assert.That(names).DoesNotContain(fullOnly);
        }
    }

    [Test]
    public async Task AddHarbor_Standard10_McpRegistryStillResolves_AsEmptyRegistry()
    {
        using var sp = CompositionFixtures.Compose(new HarborComposeOptions
        {
            HarborDir = TempHarborDir(),
            DefaultStorageBackend = "memory",
            ToolSet = HarborToolSetKind.Standard10,
            IncludeMcpTools = false,
        });

        // Desktop view-models resolve IMcpRegistry unconditionally — the
        // subset preset provides an EMPTY registry rather than none.
        await Assert.That(sp.GetRequiredService<IMcpRegistry>()).IsNotNull();
    }

    // ── Composition order (§3.5): Freeze BEFORE publication ─────────────

    [Test]
    public async Task AddHarbor_PublishesFrozenRegistries_AsSingletons()
    {
        string harborDir = TempHarborDir();
        var services = new ServiceCollection();
        HarborCompositionContext ctx = services.AddHarbor(
            new HarborComposeOptions { HarborDir = harborDir, DefaultStorageBackend = "memory" });
        using var sp = services.BuildServiceProvider();

        var toolRegistry = sp.GetRequiredService<IToolRegistry>();
        var providerRegistry = sp.GetRequiredService<IProviderRegistry>();

        // sprint3-C C1: DI publishes an INSTRUMENTED VIEW over the same frozen
        // registries captured in the composition context — identical tool and
        // provider surfaces prove both views wrap one post-Freeze snapshot.
        await Assert.That(toolRegistry.GetAllTools().Count)
            .IsEqualTo(ctx.Registries.Tools.GetAllTools().Count);
        await Assert.That(toolRegistry.GetAllTools().Select(t => t.Name.Value).OrderBy(n => n).ToArray())
            .IsEquivalentTo(ctx.Registries.Tools.GetAllTools().Select(t => t.Name.Value).OrderBy(n => n).ToArray());
        await Assert.That(providerRegistry.GetRegisteredProviderIds())
            .IsEquivalentTo(ctx.Registries.Providers.GetRegisteredProviderIds());

        // Singleton lifetime.
        await Assert.That(toolRegistry).IsSameReferenceAs(sp.GetRequiredService<IToolRegistry>());

        // The published snapshot already includes everything registered during
        // composition → Freeze ran after registration and before publication.
        // Self-adjusting: compare against the composition-context snapshot, not a hardcoded 16.
        await Assert.That(toolRegistry.GetAllTools().Count).IsEqualTo(ctx.Registries.Tools.GetAllTools().Count);
    }

    // ── Storage presets ──────────────────────────────────────────────────

    [Test]
    public async Task AddHarbor_MemoryPreset_ResolvesMemorySessionStore()
    {
        await EnvScope.WithAsync("HARBOR_STORAGE", null, async () =>
        {
            using var sp = CompositionFixtures.Compose(new HarborComposeOptions { HarborDir = TempHarborDir(), DefaultStorageBackend = "memory" });
            await Assert.That(sp.GetRequiredService<ISessionStore>()).IsTypeOf<MemorySessionStore>();
        });
    }

    [Test]
    public async Task AddHarbor_JsonlPreset_ResolvesJsonlSessionStore()
    {
        await EnvScope.WithAsync("HARBOR_STORAGE", null, async () =>
        {
            using var sp = CompositionFixtures.Compose(new HarborComposeOptions { HarborDir = TempHarborDir(), DefaultStorageBackend = "jsonl" });
            await Assert.That(sp.GetRequiredService<ISessionStore>()).IsTypeOf<JsonlSessionStore>();
        });
    }

    [Test]
    public async Task AddHarbor_HARBOR_STORAGE_EnvOverridesPreset()
    {
        await EnvScope.WithAsync("HARBOR_STORAGE", "memory", async () =>
        {
            using var sp = CompositionFixtures.Compose(new HarborComposeOptions { HarborDir = TempHarborDir(), DefaultStorageBackend = "jsonl" });
            await Assert.That(sp.GetRequiredService<ISessionStore>()).IsTypeOf<MemorySessionStore>();
        });
    }

    // ── TUI preset ───────────────────────────────────────────────────────

    [Test]
    public async Task AddHarbor_TuiRenderer_ResolvesPlainUnderMinimalFeatureSet()
    {
        using var sp = CompositionFixtures.Compose(new HarborComposeOptions
        {
            HarborDir = TempHarborDir(),
            DefaultStorageBackend = "memory",
            DefaultTuiRenderer = "plain",
        });

        // Without the Spectre feature flag the renderer switch is forced plain;
        // with the flag, this test explicitly pins the plain choice.
        await Assert.That(sp.GetRequiredService<ITuiRenderer>()).IsTypeOf<PlainTuiRenderer>();
    }

    // ── Issue #77 follow-up: AnsiPlain prod write path → DI-shared UiStore ──

    [Test]
    public async Task AddHarbor_PlainWrites_IntoSharedUiStore_RestoreReplaysOneLine()
    {
        await EnvScope.WithAsync("HARBOR_TUI", null, async () =>
        {
            using var sp = CompositionFixtures.Compose(new HarborComposeOptions
            {
                HarborDir = TempHarborDir(),
                DefaultStorageBackend = "memory",
                DefaultTuiRenderer = "plain",
            });

            // Singleton identity: the store the pipeline restores from is the
            // same instance the container hands out.
            UiStore<UiState, AppMsg, TuiEffect> shared = sp.GetRequiredService<UiStore<UiState, AppMsg, TuiEffect>>();
            await Assert.That(shared).IsNotNull();
            await Assert.That(shared).IsSameReferenceAs(sp.GetRequiredService<UiStore<UiState, AppMsg, TuiEffect>>());

            IRendererPipeline pipeline = sp.GetRequiredService<IRendererPipeline>();
            await Assert.That(pipeline.CurrentBackendId).IsEqualTo("plain");

            // Prod write path: one assistant message through the composed
            // plain renderer (RenderAsync → UiStore.Dispatch).
            var partial = AssistantMessage.Empty("s1", "stub-model");
            await pipeline.Current.RenderAsync(TestEvents.MessageStart(partial));
            await pipeline.Current.RenderAsync(TestEvents.TextDeltaUpdate("0", "Hello", partial));
            await pipeline.Current.RenderAsync(TestEvents.MessageEnd(partial));

            // The write landed in the DI-shared instance — functional proof
            // the renderer no longer owns a private store.
            await Assert.That(shared.State.Chat.Lines.Length).IsEqualTo(1);
            await Assert.That(shared.State.Chat.Lines[0].Text).IsEqualTo("Hello");

            // Restore: swap to a capturing backend — the pipeline replays the
            // shared snapshot into it, so no streamed line is lost.
            var capture = new AnsiPlainCaptureRenderer();
            pipeline.Register("capture", () => capture);
            bool swapped = await pipeline.SwapRendererAsync("capture");

            await Assert.That(swapped).IsTrue();
            await Assert.That(capture.WrittenLines.Count).IsEqualTo(1);
            await Assert.That(capture.WrittenLines[0]).IsEqualTo("Hello");
        });
    }

    // ── Issue #77 follow-up: CellForge prod write path → DI-shared UiStore ──

    [Test]
    public async Task AddHarbor_CellForgeWrites_IntoSharedUiStore_RestoreReplaysOneLine()
    {
        await EnvScope.WithAsync("HARBOR_TUI", null, async () =>
        {
            using var sp = CompositionFixtures.Compose(new HarborComposeOptions
            {
                HarborDir = TempHarborDir(),
                DefaultStorageBackend = "memory",
                DefaultTuiRenderer = "cellforge",
            });

            // Singleton identity: the store the pipeline restores from is the
            // same instance the container hands out.
            UiStore<UiState, AppMsg, TuiEffect> shared = sp.GetRequiredService<UiStore<UiState, AppMsg, TuiEffect>>();
            await Assert.That(shared).IsNotNull();
            await Assert.That(shared).IsSameReferenceAs(sp.GetRequiredService<UiStore<UiState, AppMsg, TuiEffect>>());

            IRendererPipeline pipeline = sp.GetRequiredService<IRendererPipeline>();
            await Assert.That(pipeline.CurrentBackendId).IsEqualTo("cellforge");

            // Prod write path: one assistant message through the composed
            // CellForge renderer (RenderAsync → UiStore.Dispatch).
            var partial = AssistantMessage.Empty("s1", "stub-model");
            await pipeline.Current.RenderAsync(TestEvents.MessageStart(partial));
            await pipeline.Current.RenderAsync(TestEvents.TextDeltaUpdate("0", "Hello", partial));
            await pipeline.Current.RenderAsync(TestEvents.MessageEnd(partial));

            // The write landed in the DI-shared instance — functional proof
            // the renderer no longer owns a private store.
            await Assert.That(shared.State.Chat.Lines.Length).IsEqualTo(1);
            await Assert.That(shared.State.Chat.Lines[0].Text).IsEqualTo("Hello");

            // Restore: swap to a capturing backend — the pipeline replays the
            // shared snapshot into it, so no streamed line is lost.
            var capture = new CaptureRenderer();
            pipeline.Register("capture", () => capture);
            bool swapped = await pipeline.SwapRendererAsync("capture");

            await Assert.That(swapped).IsTrue();
            await Assert.That(capture.WrittenLines.Count).IsEqualTo(1);
            await Assert.That(capture.WrittenLines[0]).IsEqualTo("Hello");
        });
    }

    /// <summary>Minimal renderer double recording WriteLineAsync traffic (restore target).</summary>
    private sealed class AnsiPlainCaptureRenderer : ITuiRenderer
    {
        public List<string> WrittenLines { get; } = [];

        public ITuiRenderContext Context { get; } = new NullRenderContext();
        public ViewRegistry Views { get; } = new();
        public ViewModelRegistry ViewModels { get; } = new();

        public Task<Result> InitializeAsync(CancellationToken ct = default) => Task.FromResult(Result.Success());

        public Task RenderAsync(AgentEvent @event, CancellationToken ct = default) => Task.CompletedTask;

        public Task<Maybe<string>> ReadLineAsync(string prompt, CancellationToken ct = default) =>
            Task.FromResult(Maybe.From(string.Empty));

        public Task<Result> WriteAsync(string text, CancellationToken ct = default)
        {
            WrittenLines.Add(text);
            return Task.FromResult(Result.Success());
        }

        public Task<Result> WriteLineAsync(string? text = null, CancellationToken ct = default)
        {
            WrittenLines.Add(text ?? string.Empty);
            return Task.FromResult(Result.Success());
        }

        public Task<Result> ClearAsync(CancellationToken ct = default) => Task.FromResult(Result.Success());

        public void Dispose() { }
    }

    /// <summary>Minimal renderer double recording WriteLineAsync traffic (restore target).</summary>
    private sealed class CaptureRenderer : ITuiRenderer
    {
        public List<string> WrittenLines { get; } = [];

        public ITuiRenderContext Context { get; } = new NullRenderContext();
        public ViewRegistry Views { get; } = new();
        public ViewModelRegistry ViewModels { get; } = new();

        public Task<Result> InitializeAsync(CancellationToken ct = default) => Task.FromResult(Result.Success());

        public Task RenderAsync(AgentEvent @event, CancellationToken ct = default) => Task.CompletedTask;

        public Task<Maybe<string>> ReadLineAsync(string prompt, CancellationToken ct = default) =>
            Task.FromResult(Maybe.From(string.Empty));

        public Task<Result> WriteAsync(string text, CancellationToken ct = default)
        {
            WrittenLines.Add(text);
            return Task.FromResult(Result.Success());
        }

        public Task<Result> WriteLineAsync(string? text = null, CancellationToken ct = default)
        {
            WrittenLines.Add(text ?? string.Empty);
            return Task.FromResult(Result.Success());
        }

        public Task<Result> ClearAsync(CancellationToken ct = default) => Task.FromResult(Result.Success());

        public void Dispose() { }
    }
    // ── Issue #77: shared UiStore for pipeline snapshot-restore ──────────

    [Test]
    public async Task AddHarbor_RegistersSharedUiStore_ForRendererPipelineSnapshotRestore()
    {
        using var sp = CompositionFixtures.Compose(new HarborComposeOptions
        {
            HarborDir = TempHarborDir(),
            DefaultStorageBackend = "memory",
            DefaultTuiRenderer = "plain",
        });

        // The CLI host never registered UiStore (only Avalonia did), so the
        // RendererPipeline always received null and snapshot-restore across
        // renderer swaps was silently dead. Both must resolve from the same
        // composed container.
        await Assert.That(sp.GetRequiredService<UiStore<UiState, AppMsg, TuiEffect>>()).IsNotNull();
        await Assert.That(sp.GetRequiredService<UiStore<UiState, AppMsg, TuiEffect>>()).IsSameReferenceAs(sp.GetRequiredService<UiStore<UiState, AppMsg, TuiEffect>>());
        await Assert.That(sp.GetRequiredService<IRendererPipeline>()).IsNotNull();
    }
}
