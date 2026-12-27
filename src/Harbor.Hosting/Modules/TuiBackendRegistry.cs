using System.Collections.Frozen;
using System.Collections.Immutable;
using Harbor.Ui.Framework.State;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Harbor.Hosting;

// Issue #175 (OCP — string switch instead of Strategy): TUI backend
// construction moved out of TuiModule into one strategy per backend.
// Adding a backend = adding one factory class + one list entry below —
// no more N-way edits across #if branches in sync.
//
// Issue #581/#584 — `ITuiRendererFactory` was `internal` (less accessible than
// the `ITuiRenderer` it produces) and the factory array was maintained a
// second time in `TuiModule`, where six of the ten backends were missing, so
// `/renderer` under-reported what was compiled in. The interface and the
// registry are public; `TuiModule` now walks this one array to build the
// runtime-swap target table, so a backend can no longer be half-registered.

/// <summary>
///     Construction strategy for one TUI backend id.
/// </summary>
public interface ITuiRendererFactory
{
    /// <summary>Canonical backend id (lowercase). Used for logging, pipeline ids and runtime swap targets.</summary>
    string BackendId { get; }

    /// <summary>Legacy/alternate spellings resolved to <see cref="BackendId"/> (e.g. <c>consoleex</c> → <c>cellforge</c>).</summary>
    IReadOnlyList<string> Aliases { get; }

    /// <summary>
    ///     Construct the renderer. Runs inside the <c>ITuiRenderer</c>
    ///     singleton factory lambda — resolving here is idiomatic MS DI
    ///     (#63), not service location.
    /// </summary>
    ITuiRenderer Create(IServiceProvider sp);
}

/// <summary>Plain pipes/CI renderer (<c>HARBOR_TUI=plain</c>).</summary>
internal sealed class PlainTuiRendererFactory : ITuiRendererFactory
{
    public string BackendId => "plain";

    public IReadOnlyList<string> Aliases => [];

    public ITuiRenderer Create(IServiceProvider sp) =>
        new PlainTuiRenderer(store: sp.GetRequiredService<UiStore<UiState, AppMsg, TuiEffect>>());
}

/// <summary>
///     ANSI-streaming renderer. The single fallback rule target when
///     Spectre backends are compiled in (see <see cref="TuiBackendRegistry"/>).
/// </summary>
internal sealed class AnsiTuiRendererFactory : ITuiRendererFactory
{
    public string BackendId => "ansi";

    public IReadOnlyList<string> Aliases => [];

    public ITuiRenderer Create(IServiceProvider sp) =>
        // Issue #77: ansi writes must land in the DI-shared UiStore so
        // the pipeline restores them across renderer swaps.
        new Harbor.Tui.AnsiPlain.AnsiTuiRenderer(
            sp.GetRequiredService<ILogger<Harbor.Tui.AnsiPlain.AnsiTuiRenderer>>(),
            store: sp.GetRequiredService<UiStore<UiState, AppMsg, TuiEffect>>());
}

/// <summary>Canonical fullscreen cell-diff renderer (<c>cellforge</c>, legacy alias <c>consoleex</c>).</summary>
internal sealed class CellForgeTuiRendererFactory : ITuiRendererFactory
{
    public string BackendId => "cellforge";

    public IReadOnlyList<string> Aliases => ["consoleex"];

    public ITuiRenderer Create(IServiceProvider sp)
    {
        // #3383: the Application-layer ActivityProjection is the status source
        // for the canonical renderer. This composition root is the only layer
        // allowed to see both that projection and the CellForge renderer
        // (Presentation → Application is forbidden inside the renderer).
        // One projection per renderer instance; the renderer itself feeds every
        // AgentEvent to it from its RenderAsync frame tick.
        var activity = new Harbor.Application.Agents.ActivityProjection();
        // Phase 2 adapter: CellForgeTuiRenderer serves the event-driven
        // path through the AnsiWriter SGR automaton. The interactive
        // raw-mode entry remains ReplRunner (ScreenSession), which
        // bypasses ITuiRenderer entirely.
        // Issue #77: chat writes must land in the DI-shared UiStore so
        // the pipeline restores them across renderer swaps.
        return new Harbor.Tui.CellForge.CellForgeTuiRenderer(
            sp.GetRequiredService<ILogger<Harbor.Tui.CellForge.CellForgeTuiRenderer>>(),
            store: sp.GetRequiredService<UiStore<UiState, AppMsg, TuiEffect>>(),
            // #470: one composition-time projection of the container into the
            // typed bag the panels read. The per-frame PanelContext carries this
            // value, never the IServiceProvider.
            panelServices: Harbor.Ui.Framework.Panels.PanelServices.FromContainer(sp),
            // The projection owns the event → status mapping; the renderer
            // only paints what it returns. DescribeStatus() follows the active
            // run from "running" to "done"/"failed" and returns null before the
            // first AgentStart, leaving legacy status text in place.
            activityStatus: evt =>
            {
                activity.Apply(evt);
                return activity.DescribeStatus();
            });
    }
}

/// <summary>
///     Wraps a plugin-contributed <c>Func&lt;ITuiRenderer&gt;</c> (the shape
///     <c>IPluginLoadHost.RegisterTuiBackend</c> accepts) as an
///     <see cref="ITuiRendererFactory" />, so a plugin backend lands in the same
///     registry as a compiled-in one and therefore in the same runtime-swap table
///     (#581/#584).
/// </summary>
public sealed class PluginTuiRendererFactory : ITuiRendererFactory
{
    private readonly Func<ITuiRenderer> _factory;

    /// <summary>Wrap a plugin renderer factory under <paramref name="backendId" />.</summary>
    /// <param name="backendId">Backend id the plugin registered it under.</param>
    /// <param name="aliases">Legacy/alternate spellings, resolved to <paramref name="backendId" />.</param>
    /// <param name="factory">Constructs the renderer; invoked lazily by the DI factory lambda.</param>
    public PluginTuiRendererFactory(string backendId, IReadOnlyList<string>? aliases, Func<ITuiRenderer> factory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(backendId);
        BackendId = backendId.Trim().ToLowerInvariant();
        Aliases = aliases ?? [];
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
    }

    /// <inheritdoc />
    public string BackendId { get; }

    /// <inheritdoc />
    public IReadOnlyList<string> Aliases { get; }

    /// <inheritdoc />
    public ITuiRenderer Create(IServiceProvider sp) => _factory();
}

/// <summary>
///     A TUI backend a plugin contributed through
///     <c>IPluginLoadHost.RegisterTuiBackend</c>: the id it was registered under, its
///     optional alias spellings, and the lazy constructor.
/// </summary>
/// <param name="Aliases">Legacy/alternate spellings resolved to the canonical id.</param>
/// <param name="Factory">Constructs the renderer; invoked only when it is resolved.</param>
public sealed record PluginTuiBackend(IReadOnlyList<string>? Aliases, Func<ITuiRenderer> Factory);

#if HARBOR_WITH_SPECTRE_TUI
/// <summary>Interactive Spectre shell (<c>HARBOR_TUI=spectre</c>).</summary>
internal sealed class SpectreTuiRendererFactory : ITuiRendererFactory
{
    public string BackendId => "spectre";

    public IReadOnlyList<string> Aliases => [];

    public ITuiRenderer Create(IServiceProvider sp) =>
        new Harbor.Tui.Spectre.SpectreTuiRenderer(sp.GetRequiredService<ILogger<Harbor.Tui.Spectre.SpectreTuiRenderer>>());
}

/// <summary>Fullscreen Spectre shell (<c>HARBOR_TUI=fullscreen</c>).</summary>
internal sealed class FullscreenTuiRendererFactory : ITuiRendererFactory
{
    public string BackendId => "fullscreen";

    public IReadOnlyList<string> Aliases => [];

    public ITuiRenderer Create(IServiceProvider sp) =>
        new Harbor.Tui.Spectre.Fullscreen.FullscreenTuiRenderer(sp.GetRequiredService<ILogger<Harbor.Tui.Spectre.Fullscreen.FullscreenTuiRenderer>>());
}

/// <summary>Default interactive shell (<c>HARBOR_TUI=spectre-tui</c>).</summary>
internal sealed class SpectreTuiShellRendererFactory : ITuiRendererFactory
{
    public string BackendId => "spectre-tui";

    public IReadOnlyList<string> Aliases => [];

    public ITuiRenderer Create(IServiceProvider sp) =>
        new Harbor.Tui.SpectreTui.SpectreTuiRenderer(
            sp.GetRequiredService<ILogger<Harbor.Tui.SpectreTui.SpectreTuiRenderer>>(),
            sp.GetService<PanelRegistry>());
}

/// <summary>Terminal.Gui backend (<c>HARBOR_TUI=terminal-gui</c>).</summary>
internal sealed class TerminalGuiRendererFactory : ITuiRendererFactory
{
    public string BackendId => "terminal-gui";

    public IReadOnlyList<string> Aliases => [];

    public ITuiRenderer Create(IServiceProvider sp) =>
        new Harbor.Tui.TerminalGui.TerminalGuiRenderer(sp.GetRequiredService<ILogger<Harbor.Tui.TerminalGui.TerminalGuiRenderer>>());
}

/// <summary>Termina backend (<c>HARBOR_TUI=termina</c>).</summary>
internal sealed class TerminaRendererFactory : ITuiRendererFactory
{
    public string BackendId => "termina";

    public IReadOnlyList<string> Aliases => [];

    public ITuiRenderer Create(IServiceProvider sp) =>
        new Harbor.Tui.Termina.TerminaRenderer(sp.GetRequiredService<ILogger<Harbor.Tui.Termina.TerminaRenderer>>());
}

/// <summary>RazorConsole backend (<c>HARBOR_TUI=razor</c>).</summary>
internal sealed class RazorConsoleRendererFactory : ITuiRendererFactory
{
    public string BackendId => "razor";

    public IReadOnlyList<string> Aliases => [];

    public ITuiRenderer Create(IServiceProvider sp) =>
        new Harbor.Tui.RazorConsole.RazorConsoleRenderer(sp.GetRequiredService<ILogger<Harbor.Tui.RazorConsole.RazorConsoleRenderer>>());
}
#endif

/// <summary>
///     Lookup registry over the <see cref="ITuiRendererFactory"/>
///     strategies: id + alias normalization in one place, one fallback
///     rule, no silent default (unknown ids fall back loudly — TuiModule
///     logs a warning naming the requested id).
/// </summary>
public static class TuiBackendRegistry
{
#if HARBOR_WITH_SPECTRE_TUI
    /// <summary>The single fallback rule when Spectre backends are compiled in: unknown ids render ANSI.</summary>
    public const string FallbackBackendId = "ansi";
#else
    /// <summary>The single fallback rule without Spectre: unknown ids render plain.</summary>
    public const string FallbackBackendId = "plain";
#endif

    /// <summary>Build the id/alias → factory index for the compiled-in backends.</summary>
    public static FrozenDictionary<string, ITuiRendererFactory> Build() =>
        Build(ImmutableDictionary<string, PluginTuiBackend>.Empty);

    /// <summary>
    ///     Build the id/alias → factory index, folding in plugin-contributed backends.
    /// </summary>
    /// <param name="pluginBackends">
    ///     Backends a plugin registered through
    ///     <c>IPluginLoadHost.RegisterTuiBackend</c>. A plugin id (or alias) that collides
    ///     with a compiled-in one wins, so a plugin can replace a built-in backend —
    ///     that is what the door means, and the collision is loud rather than silent.
    ///     The input is read here and never retained, so the dictionary is still built
    ///     fresh, and renderer construction stays lazy: the
    ///     <c>Func&lt;ITuiRenderer&gt;</c> runs only when the renderer is resolved.
    /// </param>
    public static FrozenDictionary<string, ITuiRendererFactory> Build(
        IReadOnlyDictionary<string, PluginTuiBackend> pluginBackends)
    {
        List<ITuiRendererFactory> factories =
        [
            new PlainTuiRendererFactory(),
            new AnsiTuiRendererFactory(),
            new CellForgeTuiRendererFactory(),
#if HARBOR_WITH_SPECTRE_TUI
            new SpectreTuiRendererFactory(),
            new FullscreenTuiRendererFactory(),
            new SpectreTuiShellRendererFactory(),
            new TerminalGuiRendererFactory(),
            new TerminaRendererFactory(),
            new RazorConsoleRendererFactory(),
#endif
        ];
        foreach (KeyValuePair<string, PluginTuiBackend> entry in pluginBackends)
        {
            factories.Add(new PluginTuiRendererFactory(entry.Key, entry.Value.Aliases, entry.Value.Factory));
        }

        var index = new Dictionary<string, ITuiRendererFactory>(StringComparer.OrdinalIgnoreCase);
        foreach (ITuiRendererFactory factory in factories)
        {
            index[factory.BackendId] = factory;
            foreach (string alias in factory.Aliases)
            {
                index[alias] = factory;
            }
        }

        return index.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    ///     Resolve a raw <c>HARBOR_TUI</c>/default value to its factory.
    ///     Normalization (trim + case-insensitive + aliases) is uniform
    ///     across builds; unknown ids hit <see cref="FallbackBackendId"/>.
    /// </summary>
    public static ITuiRendererFactory Resolve(
        FrozenDictionary<string, ITuiRendererFactory> registry,
        string rawId)
    {
        if (registry.TryGetValue(rawId.Trim(), out ITuiRendererFactory? factory))
        {
            return factory;
        }

        return registry[FallbackBackendId];
    }

    /// <summary>
    ///     Facade (#1525, Structural/Facade) over the <c>Build</c> + <c>Resolve</c> +
    ///     fallback dance: one call builds the id/alias index (compiled-in factories
    ///     plus the plugin door), normalizes <paramref name="rawId" />, and applies
    ///     the single <see cref="FallbackBackendId" /> rule for unknown ids.
    ///     Hosts that only need the factory call this; <see cref="Build" /> and
    ///     <see cref="Resolve(FrozenDictionary{string, ITuiRendererFactory}, string)" />
    ///     stay as the implementation details (and the swap table still reads the
    ///     built index directly).
    /// </summary>
    /// <param name="rawId">Raw <c>HARBOR_TUI</c>/default value (trimmed, case-insensitive, aliases resolved).</param>
    /// <param name="pluginBackends">
    ///     Backends a plugin registered through
    ///     <c>IPluginLoadHost.RegisterTuiBackend</c>; <c>null</c> is the
    ///     compiled-in-only set, same as <see cref="Build()" />.
    /// </param>
    public static ITuiRendererFactory ResolveBackend(
        string rawId,
        IReadOnlyDictionary<string, PluginTuiBackend>? pluginBackends = null) =>
        Resolve(
            pluginBackends is null ? Build() : Build(pluginBackends),
            rawId);
}
