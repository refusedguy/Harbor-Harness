using Harbor.Abstractions.Extensions;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.App.Panels;
using Harbor.Ui.App.State;
using Harbor.Ui.Framework.Panels;
namespace Harbor.App.Cli.Repl.Commands;

/// <summary>
///     Panels picker: every registered panel as a title-first row (live
///     visible/hidden state dimmed in the detail), fuzzy-filtered as you
///     type. Enter opens and focuses the highlighted panel through the TEA
///     store (single-active contract) and closes the picker; Space toggles
///     without closing. The hotkey-free entry point for terminals that swallow
///     panel chords. Non-interactive output stays textual
///     (<c>harbor panels</c> does not exist; the legacy dispatcher path is
///     untouched).
/// </summary>
internal sealed class PanelsCommand : IReplCommand
{
    public string Id => "panels";
    public IReadOnlyList<string> Aliases => ["panel"];
    public string Title => "Panels";
    public string Description => "list panels, toggle visible/hidden";
    public string Group => "Sessions";

    public Task ExecuteAsync(ReplCommandContext ctx, CancellationToken ct)
    {
        Ensure.NotNull(ctx);
        var host = ctx.Host;
        var registry = host.PanelRegistry;
        IReadOnlyList<CommandItem>? items = BuildItems(host);
        if (items is null || items.Count == 0)
        {
            string reason = registry is null
                ? "panel registry unavailable in this host"
                : registry.All.Count == 0 ? "no panels are registered" : "no panels are enabled";
            host.Palette.Model.PushFrame(new PaletteFrame(
                "Panels", "panels",
                [new CommandItem(string.Empty, "No panels available", reason, string.Empty, "Panels")],
                OnCommitAsync: (_, _) =>
                {
                    host.Palette.Model.Hide();
                    host.WakeUp();
                    return Task.CompletedTask;
                }));
            host.WakeUp();
            return Task.CompletedTask;
        }

        host.Palette.Model.PushFrame(new PaletteFrame(
            "Panels", "panels", items,
            OnCommitAsync: (selected, frameCt) => OpenAsync(host, selected, frameCt)));
        host.WakeUp();
        return Task.CompletedTask;
    }

    internal static IReadOnlyList<CommandItem> BuildItems(IReplHost host)
    {
        IPanelRegistry? registry = host.PanelRegistry;
        if (registry is null || registry.All.Count == 0)
        {
            return Array.Empty<CommandItem>();
        }

        UiSettings? settings = host is CellForgeReplRunner runner ? runner.SettingsFlow.Current : null;
        IReadOnlyList<PanelRow> rows = PanelRowCatalog.Rows(registry, host.Store.State, settings);
        var items = new List<CommandItem>(rows.Count);
        for (int i = 0; i < rows.Count; i++)
        {
            PanelRow row = rows[i];
            string focus = row.IsFocused ? " · focused" : string.Empty;
            items.Add(new CommandItem(
                row.Id,
                row.Title,
                $"{row.Id} · {row.StatusText}{focus}",
                row.Shortcut,
                "Panels"));
        }

        return items;
    }

    private static Task OpenAsync(IReplHost host, CommandItem selected, CancellationToken ct)
    {
        bool wasHidden = !host.Store.State.Workspace.PanelStates.TryGetValue(selected.Id, out TuiPanelState state)
            || state == TuiPanelState.Hidden;
        if (wasHidden && host.Store.State.Workspace.PanelStates.ContainsKey(selected.Id))
        {
            host.Store.Dispatch(new HarborAppMsg.TogglePanel(selected.Id));
        }

        if (host.Store.State.Workspace.PanelStates.ContainsKey(selected.Id))
        {
            host.Store.Dispatch(new HarborAppMsg.FocusPanel(selected.Id));
            if (host is CellForgeReplRunner runner)
            {
                _ = runner.Panels.TryFocusShellPanel();
            }
        }

        host.Palette.Model.Hide();
        host.WakeUp();
        return Task.CompletedTask;
    }
}
