using Harbor.Abstractions.Extensions;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.App.Palette;

using Harbor.Tui.CellForge.Host;

namespace Harbor.Tui.CellForge.Host.Commands;

/// <summary>TUI switcher: persist the default TUI renderer.</summary>
internal sealed class TuiCommand : ITuiCommand
{
    public async Task ExecuteAsync(TuiCommandContext ctx, CancellationToken ct)
    {
        Ensure.NotNull(ctx);
        var host = ctx.Host;
        IReplConfigPort config = host.Config;
        var configResult = await config.LoadAsync(ct).ConfigureAwait(false);
        if (configResult.IsFailure)
        {
            host.Bridge.AppendSystemLine($"! {configResult.Error}");
            host.WakeUp();
            return;
        }

        IReplTuiBackendsPort backends = host.Ports.TuiBackends;
        string current = backends.ResolveCanonicalId(configResult.Value.Tui);
        IReadOnlyList<string> availableIds = backends.AvailableIds();
        var items = new List<CommandItem>(availableIds.Count);
        foreach (string id in availableIds)
        {
            items.Add(new CommandItem(
                id,
                id,
                string.Equals(id, current, StringComparison.OrdinalIgnoreCase) ? "Currently active" : string.Empty,
                string.Empty,
                "TUI"));
        }

        host.Palette.PushFrame(new PaletteFrame(
            "Select TUI",
            "tui",
            items),
            onCommitAsync: (item, frameCt) => ApplyTuiAsync(host, config, backends, item, frameCt));
        host.WakeUp();
    }

    private static async Task ApplyTuiAsync(
        ITuiCommandSurface host,
        IReplConfigPort config,
        IReplTuiBackendsPort backends,
        CommandItem item,
        CancellationToken ct)
    {
        string canonicalId = backends.ResolveCanonicalId(item.Id);
        var result = await config.SetTuiAsync(canonicalId, ct).ConfigureAwait(false);

        host.Bridge.AppendSystemLine(result.IsSuccess
            ? $"✓ TUI set to {canonicalId} (applies on restart or via /renderer)"
            : $"✗ Failed: {result.Error}");
        host.Palette.Hide();
        host.WakeUp();
    }
}
