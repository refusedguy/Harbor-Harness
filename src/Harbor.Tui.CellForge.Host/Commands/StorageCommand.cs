using Harbor.Abstractions.Extensions;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.App.Palette;

using Harbor.Tui.CellForge.Host;

namespace Harbor.Tui.CellForge.Host.Commands;

/// <summary>Storage switcher: persist the session storage backend.</summary>
internal sealed class StorageCommand : ITuiCommand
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

        var current = configResult.Value.Storage;
        var items = new[] { "jsonl", "sqlite", "memory" }
            .Select(id => new CommandItem(
                id,
                id,
                id == current ? "Currently active" : string.Empty,
                string.Empty,
                "Storage"))
            .ToList();

        host.Palette.PushFrame(new PaletteFrame(
            "Select Storage",
            "storage",
            items),
            onCommitAsync: (item, frameCt) => ApplyStorageAsync(host, config, item, frameCt));
        host.WakeUp();
    }

    private static async Task ApplyStorageAsync(ITuiCommandSurface host, IReplConfigPort config, CommandItem item, CancellationToken ct)
    {
        var result = await config.SetStorageAsync(item.Id, ct).ConfigureAwait(false);

        host.Bridge.AppendSystemLine(result.IsSuccess
            ? $"✓ Storage set to {item.Id}"
            : $"✗ Failed: {result.Error}");
        host.Palette.Hide();
        host.WakeUp();
    }
}
