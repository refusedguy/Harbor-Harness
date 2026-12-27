using Harbor.Abstractions.Extensions;
using Harbor.Application.Configuration;
using Harbor.Hosting;
using Harbor.Tui.CellForge.Widgets;

namespace Harbor.App.Cli.Repl.Commands;

/// <summary>TUI switcher: persist the default TUI renderer.</summary>
internal sealed class TuiCommand : IReplCommand
{
    public string Id => "tui";
    public IReadOnlyList<string> Aliases => [];
    public string Title => "TUI";
    public string Description => "set default TUI renderer";
    public string Group => "Runtime";

    public async Task ExecuteAsync(ReplCommandContext ctx, CancellationToken ct)
    {
        Ensure.NotNull(ctx);
        var host = ctx.Host;
        var configStore = host.ConfigStore;
        var configResult = await configStore.LoadAsync(ct).ConfigureAwait(false);
        if (configResult.IsFailure)
        {
            host.Bridge.AppendSystemLine($"! {configResult.Error}");
            host.WakeUp();
            return;
        }

        var registry = TuiBackendRegistry.Build();
        string current = ResolveCanonicalBackendId(registry, configResult.Value.Tui);
        IReadOnlyList<string> availableIds = AvailableBackendIds(registry);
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

        host.Palette.Model.PushFrame(new PaletteFrame(
            "Select TUI", "tui", items,
            OnCommitAsync: (item, frameCt) => ApplyTuiAsync(host, configStore, item, frameCt)));
        host.WakeUp();
    }

    /// <summary>Canonical compiled-in backend ids for the picker, sorted for stable display.</summary>
    internal static IReadOnlyList<string> AvailableBackendIds() => AvailableBackendIds(TuiBackendRegistry.Build());

    /// <summary>Resolve an input id or alias (e.g. <c>consoleex</c>) to its canonical backend id.</summary>
    internal static string ResolveCanonicalBackendId(string rawId) =>
        ResolveCanonicalBackendId(TuiBackendRegistry.Build(), rawId);

    private static IReadOnlyList<string> AvailableBackendIds(
        IReadOnlyDictionary<string, ITuiRendererFactory> registry)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ids = new List<string>();
        foreach (ITuiRendererFactory factory in registry.Values)
        {
            if (seen.Add(factory.BackendId))
            {
                ids.Add(factory.BackendId);
            }
        }
        ids.Sort(StringComparer.Ordinal);
        return ids;
    }

    private static string ResolveCanonicalBackendId(
        IReadOnlyDictionary<string, ITuiRendererFactory> registry,
        string rawId)
    {
        string trimmed = rawId.Trim();
        return registry.ContainsKey(trimmed)
            ? registry[trimmed].BackendId
            : trimmed;
    }

    private static async Task ApplyTuiAsync(IReplHost host, IConfigStore configStore, CommandItem item, CancellationToken ct)
    {
        string canonicalId = ResolveCanonicalBackendId(item.Id);
        var result = await configStore.UpdateAsync(c =>
        {
            c.Tui = canonicalId;
            c.TuiExplicit = true;
            return c;
        }, ct).ConfigureAwait(false);

        host.Bridge.AppendSystemLine(result.IsSuccess
            ? $"✓ TUI set to {canonicalId} (applies on restart or via /renderer)"
            : $"✗ Failed: {result.Error}");
        host.Palette.Model.Hide();
        host.WakeUp();
    }
}
