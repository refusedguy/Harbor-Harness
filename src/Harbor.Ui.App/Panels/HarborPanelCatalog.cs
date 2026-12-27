using System.Collections.Immutable;
using Ensure = Harbor.Abstractions.Extensions.Ensure;
using Harbor.Abstractions.Models;
using Harbor.Ui.App.Settings;
using Harbor.Ui.App.State;
using Harbor.Ui.Framework.Panels;
using Harbor.Ui.Framework.State;

namespace Harbor.Ui.App.Panels;

/// <summary>
///     Owner of the shared <see cref="PanelRegistry" /> and the builtin panel
///     set. Visibility, focus and size state lives in
///     <see cref="FrameworkUiState.PanelStates" /> and is seeded through
///     <see cref="HarborAppMsg.SeedPanels" />; this type owns registration and
///     seeding only.
/// </summary>
public sealed class HarborPanelCatalog
{
    /// <summary>Create an owner with a fresh empty registry.</summary>
    public HarborPanelCatalog()
        : this(new PanelRegistry())
    {
    }

    /// <summary>
    ///     Create an owner pre-loaded with the Harbor builtin panels in
    ///     Alt+1..8 slot order (then Tools/Terminal chords) plus any panels
    ///     already registered in the host-supplied <paramref name="hostRegistry" />.
    /// </summary>
    public static HarborPanelCatalog CreateDefault(IPanelRegistry? hostRegistry = null)
    {
        var owner = new HarborPanelCatalog();
        RegisterBuiltins(owner);
        if (hostRegistry is not null)
        {
            IReadOnlyList<IPanelProvider> external = hostRegistry.All;
            for (int i = 0; i < external.Count; i++)
            {
                owner.Register(external[i]);
            }
        }

        return owner;
    }

    /// <summary>
    ///     Registers the Harbor builtin panels in the pinned slot order:
    ///     help, todo-list, diff-preview, file-tree, token-breakdown,
    ///     diagnostics, logs, subagents, then the W16 shell panels tools and
    ///     terminal. Sessions live in the shell sidebar, not a separate panel.
    /// </summary>
    public static void RegisterBuiltins(HarborPanelCatalog panels)
    {
        Ensure.NotNull(panels);
        panels.Register(new HarborHelpPanel()); // Alt+1
        panels.Register(new HarborTodoListPanel()); // Alt+2
        panels.Register(new HarborDiffPreviewPanel()); // Alt+3
        panels.Register(new HarborFileTreePanel()); // Alt+4
        panels.Register(new HarborTokenBreakdownPanel()); // Alt+5
        panels.Register(new HarborDiagnosticsPanel()); // Alt+6
        panels.Register(new HarborLogsPanel()); // Alt+7
        panels.Register(new HarborSubagentsPanel()); // Alt+8
        panels.Register(new HarborToolsPanel()); // Alt+T
        panels.Register(new HarborTerminalPanel()); // Ctrl+`
    }

    /// <summary>Create an owner around a host-supplied registry (tests / DI).</summary>
    public HarborPanelCatalog(PanelRegistry registry)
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
    ///     for re-registered ids; unknown ids start
    ///     <see cref="TuiPanelState.Hidden" /> with the provider's
    ///     <c>DefaultSize</c>. Returns the reducer effect for the host to run.
    /// </summary>
    /// <param name="store">The TEA store to seed.</param>
    /// <param name="enabledIds">
    ///     Optional enabled-panel filter. Disabled ids are omitted from the
    ///     seeded registry snapshot so hotkeys and reducers treat them as
    ///     absent; <see langword="null" /> seeds every registered provider.
    /// </param>
    public HarborEffect EnsureSeeded(HarborUiStore store, IReadOnlySet<string>? enabledIds = null)
    {
        Ensure.NotNull(store);
        IReadOnlyList<IPanelProvider> all = Registry.All;
        var idsBuilder = ImmutableArray.CreateBuilder<string>(all.Count);
        var statesBuilder = ImmutableDictionary.CreateBuilder<string, TuiPanelState>(StringComparer.Ordinal);
        var sizesBuilder = ImmutableDictionary.CreateBuilder<string, int>(StringComparer.Ordinal);
        HarborUiState current = store.State;
        for (int i = 0; i < all.Count; i++)
        {
            IPanelProvider p = all[i];
            if (enabledIds is not null && !enabledIds.Contains(p.Id))
            {
                continue;
            }

            idsBuilder.Add(p.Id);
            statesBuilder.Add(p.Id, current.Ui.PanelStates.TryGetValue(p.Id, out TuiPanelState s)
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
///     Single-active-panel arbiter for the fixed slot layout (feed / composer /
///     ONE active panel / statusline). Resolves at most one winner across all
///     visible providers: the focused panel first, then the first pinned panel,
///     then the first visible panel; ties break in registration order. Pure:
///     reads only the provider list + snapshot, never mutates.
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
    ///     Resolve the single active panel from an ordered provider list +
    ///     snapshot. Order is significant: pinned/visible fallbacks pick the
    ///     first match.
    /// </summary>
    public static IPanelProvider? ResolveActive(IReadOnlyList<IPanelProvider> providers, HarborUiState state)
    {
        Ensure.NotNull(providers);
        Ensure.NotNull(state);

        string? focusedId = state.Ui.FocusedPanelId;
        if (!string.IsNullOrEmpty(focusedId)
            && state.Ui.PanelStates.TryGetValue(focusedId, out TuiPanelState focusedState)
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
            IPanelProvider provider = providers[i];
            if (!state.Ui.PanelStates.TryGetValue(provider.Id, out TuiPanelState panelState)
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
