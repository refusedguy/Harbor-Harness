using System.Collections.Immutable;
using Ensure = Harbor.Abstractions.Extensions.Ensure;
using Harbor.Ui.App.Panels;
using Harbor.Abstractions.Models;

using Harbor.Ui.App.State;
using Harbor.Ui.Framework.Panels;
namespace Harbor.Tui.CellForge.Panels;

/// <summary>
///     Thin owner of the shared <see cref="PanelRegistry" /> for the CellForge
///     renderer (CF-E-001 preparation). Mirrors
///     <c>SpectreTuiRenderer.Panels + SeedPanelRegistryIntoState</c>: the
///     registry holds <see cref="IPanelProvider" /> instances only, all
///     visibility / focus / size state lives in <see cref="HarborUiState" /> and is
///     seeded via <see cref="HarborAppMsg.SeedPanels" />.
/// </summary>
/// <remarks>
///     <see cref="CreateDefault" /> registers the cell-native builtins in
///     Spectre Alt+1..9 slot order and folds in any host-registered plugin
///     panels. Callers may also register providers through
///     <see cref="Registry" /> (or <see cref="Register" />) and then call
///     <see cref="EnsureSeeded" /> so the reducer becomes the single source
///     of truth.
/// </remarks>
public sealed class CellForgePanelRegistry
{
    /// <summary>Create an owner with a fresh empty registry.</summary>
    public CellForgePanelRegistry()
        : this(new PanelRegistry())
    {
    }

    /// <summary>
    ///     Create an owner pre-loaded with the cell-native builtin panels
    ///     (Alt+1..8 slot order, then Tools/Terminal chords) plus any panels
    ///     already registered in the host-supplied <paramref name="hostRegistry" />.
    /// </summary>
    public static CellForgePanelRegistry CreateDefault(IPanelRegistry? hostRegistry = null)
    {
        var owner = new CellForgePanelRegistry();
        RegisterBuiltins(owner);
        if (hostRegistry is not null)
        {
            var external = hostRegistry.All;
            for (int i = 0; i < external.Count; i++)
            {
                owner.Register(external[i]);
            }
        }

        return owner;
    }

    /// <summary>
    ///     Registers the cell-native builtin panels in the pinned Spectre
    ///     Alt+1..8 slot order: help, todo-list, diff-preview, file-tree,
    ///     token-breakdown, diagnostics, logs, subagents, then the W16 shell
    ///     panels tools and terminal. Sessions live in the shell sidebar, not a
    ///     separate panel.
    /// </summary>
    public static void RegisterBuiltins(CellForgePanelRegistry panels)
    {
        Ensure.NotNull(panels);
        panels.Register(new CellForgeHelpPanel()); // Alt+1
        panels.Register(new CellForgeTodoListPanel()); // Alt+2
        panels.Register(new CellForgeDiffPreviewPanel()); // Alt+3
        panels.Register(new CellForgeFileTreePanel()); // Alt+4
        panels.Register(new CellForgeTokenBreakdownPanel()); // Alt+5
        panels.Register(new CellForgeDiagnosticsPanel()); // Alt+6
        panels.Register(new CellForgeLogsPanel()); // Alt+7
        panels.Register(new CellForgeSubagentsPanel()); // Alt+8
        panels.Register(new CellForgeToolsPanel()); // Alt+T
        panels.Register(new CellForgeTerminalPanel()); // Ctrl+`
    }

    /// <summary>Create an owner around a host-supplied registry (tests / DI).</summary>
    public CellForgePanelRegistry(PanelRegistry registry)
    {
        Registry = registry ?? throw new ArgumentNullException(nameof(registry));
    }

    /// <summary>
    ///     The underlying registration-only registry. Registration order is
    ///     significant (Alt+1..9 hotkey slots follow it).
    /// </summary>
    public PanelRegistry Registry { get; }

    /// <summary>Register a panel provider (in-place replace on duplicate id).</summary>
    public void Register(IPanelProvider panel) => _ = Registry.Register(panel);

    /// <summary>
    ///     Seed registered panel ids + states + sizes into <see cref="HarborUiState" />
    ///     via <see cref="HarborAppMsg.SeedPanels" />. Preserves already-known state
    ///     for re-registered ids (same rule as SpectreTui seeding); unknown ids
    ///     start <see cref="TuiPanelState.Hidden" /> with the provider's
    ///     <c>DefaultSize</c>. Returns the reducer effect for the host to run.
    /// </summary>
    /// <param name="store">The CellForge TEA store to seed.</param>
    /// <param name="enabledIds">
    ///     Optional enabled-panel filter. Disabled ids are omitted from the
    ///     seeded registry snapshot so hotkeys and reducers treat them as
    ///     absent; <see langword="null" /> seeds every registered provider.
    /// </param>
    public HarborEffect EnsureSeeded(HarborUiStore store, IReadOnlySet<string>? enabledIds = null)
    {
        Ensure.NotNull(store);
        var all = Registry.All;
        var idsBuilder = ImmutableArray.CreateBuilder<string>(all.Count);
        var statesBuilder = ImmutableDictionary.CreateBuilder<string, TuiPanelState>(StringComparer.Ordinal);
        var sizesBuilder = ImmutableDictionary.CreateBuilder<string, int>(StringComparer.Ordinal);
        var current = store.State;
        for (int i = 0; i < all.Count; i++)
        {
            var p = all[i];
            if (enabledIds is not null && !enabledIds.Contains(p.Id))
            {
                continue;
            }

            idsBuilder.Add(p.Id);
            statesBuilder.Add(p.Id, current.Workspace.PanelStates.TryGetValue(p.Id, out var s)
                ? s
                : TuiPanelState.Hidden);
            sizesBuilder.Add(p.Id, current.Ui.PanelSizes.TryGetValue(p.Id, out int sz)
                ? sz
                : p.DefaultSize);
        }

        return store.Dispatch(new HarborAppMsg.SeedPanels(
            idsBuilder.ToImmutable(),
            statesBuilder.ToImmutable(),
            sizesBuilder.ToImmutable()));
    }
}

/// <summary>
/// UX1 (#261, part of epic #260): single-active-panel arbiter for the fixed
/// slot layout (feed / composer / ONE active panel / statusline).
/// Resolves at most one winner across all visible providers: the focused panel
/// first, then the first pinned panel, then the first visible panel — ties
/// break in registration order (same order as Alt+1..9 hotkeys and
/// <c>CycleFocus</c>). Everything secondary stays mounted in
/// <see cref="HarborUiState"/> for the future modal layer; the dock simply does not
/// paint it. Pure: reads only the provider list + snapshot, never mutates.
/// </summary>
public static class PanelArbiter
{
    /// <summary>Resolve the single active panel from a registry + snapshot.</summary>
    public static IPanelProvider? ResolveActive(PanelRegistry registry, HarborUiState state)
    {
        Ensure.NotNull(registry);
        Ensure.NotNull(state);
        return ResolveActive(registry.All, state);
    }

    /// <summary>
    /// Resolve the single active panel from an ordered provider list + snapshot.
    /// Order is significant: pinned/visible fallbacks pick the first match.
    /// </summary>
    public static IPanelProvider? ResolveActive(IReadOnlyList<IPanelProvider> providers, HarborUiState state)
    {
        Ensure.NotNull(providers);
        Ensure.NotNull(state);

        // FocusedPanelId is authoritative when its state agrees.
        string? focusedId = state.Ui.FocusedPanelId;
        if (!string.IsNullOrEmpty(focusedId)
            && state.Workspace.PanelStates.TryGetValue(focusedId, out var focusedState)
            && focusedState == TuiPanelState.Focused)
        {
            for (int i = 0; i < providers.Count; i++)
            {
                if (string.Equals(providers[i].Id, focusedId, StringComparison.Ordinal))
                {
                    return providers[i];
                }
            }
        }

        IPanelProvider? firstPinned = null;
        IPanelProvider? firstVisible = null;
        for (int i = 0; i < providers.Count; i++)
        {
            var provider = providers[i];
            if (!state.Workspace.PanelStates.TryGetValue(provider.Id, out var panelState)
                || panelState == TuiPanelState.Hidden)
            {
                continue;
            }

            if (panelState == TuiPanelState.Focused)
            {
                return provider;
            }

            if (panelState == TuiPanelState.Pinned)
            {
                firstPinned ??= provider;
            }
            else
            {
                firstVisible ??= provider;
            }
        }

        return firstPinned ?? firstVisible;
    }
}
