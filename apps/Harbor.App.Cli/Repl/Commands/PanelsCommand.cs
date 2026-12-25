using Harbor.Abstractions.Extensions;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.Panels;
using Harbor.Ui.Framework.Services;
using Harbor.Ui.Framework.State;

namespace Harbor.App.Cli.Repl.Commands;

/// <summary>
///     Panels picker: every registered panel as a title-first row (live
///     visible/hidden state dimmed in the detail), fuzzy-filtered as you
///     type. Enter toggles the highlighted panel through the TEA store
///     (same <c>AppMsg.TogglePanel</c> the hotkeys route through) and closes
///     the picker. The hotkey-free entry point for terminals that swallow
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
        if (registry is null || registry.All.Count == 0)
        {
            string reason = registry is null
                ? "panel registry unavailable in this host"
                : "no panels are registered";
            host.Palette.PushFrame(new PaletteFrame(
                "Panels", "panels",
                [new CommandItem(string.Empty, "No panels available", reason, string.Empty, "Panels")],
                OnCommitAsync: (_, _) =>
                {
                    host.Palette.Hide();
                    host.WakeUp();
                    return Task.CompletedTask;
                }));
            host.WakeUp();
            return Task.CompletedTask;
        }

        var view = new PanelRegistryView(registry.All, host.Store.State);
        var items = new List<CommandItem>(view.Providers.Count);
        for (int i = 0; i < view.Providers.Count; i++)
        {
            var p = view.Providers[i];
            string state = view.GetState(p.Id) switch
            {
                TuiPanelState.Focused => "focused",
                TuiPanelState.Hidden => "hidden",
                _ => "visible",
            };
            string shortcut = i < 9 ? $"Alt+{i + 1}" : string.Empty;
            items.Add(new CommandItem(p.Id, p.Title, $"{p.Id} · {state}", shortcut, "Panels"));
        }

        host.Palette.PushFrame(new PaletteFrame(
            "Panels", "panels", items,
            OnCommitAsync: (selected, frameCt) => ToggleAsync(host, selected, frameCt)));
        host.WakeUp();
        return Task.CompletedTask;
    }

    private static Task ToggleAsync(IReplHost host, CommandItem selected, CancellationToken ct)
    {
        bool wasHidden = !host.Store.State.Ui.PanelStates.TryGetValue(selected.Id, out TuiPanelState state)
            || state == TuiPanelState.Hidden;
        host.Store.Dispatch(new AppMsg.TogglePanel(selected.Id));
        if (wasHidden)
        {
            // Single-active-panel layout: focus the newly opened panel so it
            // is the arbiter winner and actually appears in the dock.
            host.Store.Dispatch(new AppMsg.FocusPanel(selected.Id));
        }

        host.Palette.Hide();
        if (host.Screen is { } screen)
        {
            screen.Toasts.Show(
                $"Panel {selected.Title} {(wasHidden ? "opened" : "closed")}",
                wasHidden ? ToastKind.Success : ToastKind.Info);
        }

        host.WakeUp();
        return Task.CompletedTask;
    }
}
