using Harbor.Tui.CellForge.Panels;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.App.Panels;
using Harbor.Ui.App.State;
using Harbor.Ui.Framework.Panels;
using Harbor.Ui.App.Settings;
namespace Harbor.App.Cli.Repl.Commands;

/// <summary>One panel row derived from the live registry, settings, and UI state.</summary>
internal sealed record PanelRow(
    string Id,
    string Title,
    TuiPanelState State,
    bool IsOpen,
    bool IsFocused,
    string Shortcut)
{
    public string StatusText => IsOpen ? "● open" : "○ closed";
}

/// <summary>
///     The single row source for the Ctrl+P palette panel rows and
///     <c>/panels</c>. Disabled panels and unknown disabled ids are filtered
///     out; only the single painted winner reports <c>open</c>.
/// </summary>
internal static class PanelRowCatalog
{
    public static IReadOnlyList<PanelRow> Rows(
        IPanelRegistry? registry,
        HarborUiState state,
        UiSettings? settings = null)
    {
        if (registry is null)
        {
            return Array.Empty<PanelRow>();
        }

        IReadOnlyList<IPanelProvider> all = registry.All;
        if (all.Count == 0)
        {
            return Array.Empty<PanelRow>();
        }

        IPanelProvider? winner = PanelArbiter.ResolveActive(all, state);
        var rows = new List<PanelRow>(all.Count);
        for (int i = 0; i < all.Count; i++)
        {
            IPanelProvider provider = all[i];
            if (settings is not null && !settings.IsPanelEnabled(provider.Id))
            {
                continue;
            }

            TuiPanelState panelState = state.Ui.PanelStates.TryGetValue(provider.Id, out TuiPanelState s)
                ? s
                : TuiPanelState.Hidden;
            bool open = winner is not null && string.Equals(winner.Id, provider.Id, StringComparison.Ordinal);
            string shortcut = settings is not null
                ? settings.ShortcutForPanel(provider.Id)
                : PanelShortcuts.DefaultFor(provider.Id);
            rows.Add(new PanelRow(
                provider.Id,
                provider.Title,
                open ? panelState : TuiPanelState.Hidden,
                open,
                open && panelState == TuiPanelState.Focused,
                shortcut));
        }

        return rows;
    }
}
