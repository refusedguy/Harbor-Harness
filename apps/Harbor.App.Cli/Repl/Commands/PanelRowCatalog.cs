using Harbor.Ui.Framework.Panels;
using Harbor.Ui.Framework.State;

namespace Harbor.App.Cli.Repl.Commands;

/// <summary>One panel row derived from the live registry and UI state.</summary>
internal sealed record PanelRow(
    string Id,
    string Title,
    TuiPanelPlacement Placement,
    TuiPanelState State)
{
    public bool IsOpen => State != TuiPanelState.Hidden;

    public bool IsFocused => State == TuiPanelState.Focused;

    public string StatusText => IsOpen ? "● open" : "○ closed";
}

/// <summary>
///     The single row source for the shell sidebar, the Ctrl+P palette panel
///     rows, and <c>/panels</c>. Titles and placements come from each provider;
///     open/focus state comes from the TEA store.
/// </summary>
internal static class PanelRowCatalog
{
    public static IReadOnlyList<PanelRow> Rows(IPanelRegistry? registry, UiState state)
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

        var rows = new List<PanelRow>(all.Count);
        for (int i = 0; i < all.Count; i++)
        {
            IPanelProvider provider = all[i];
            TuiPanelState panelState = state.Ui.PanelStates.TryGetValue(provider.Id, out TuiPanelState s)
                ? s
                : TuiPanelState.Hidden;
            rows.Add(new PanelRow(provider.Id, provider.Title, provider.DefaultPlacement, panelState));
        }

        return rows;
    }
}
