using CSharpFunctionalExtensions;
using System.Text;
using Harbor.Abstractions.Extensions;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.Commands;
using Harbor.Ui.App.Commands;
using Harbor.Ui.App.Palette;

using Harbor.Tui.CellForge.Host;

namespace Harbor.Tui.CellForge.Host.Commands;

/// <summary>Config menu: view / set (validated input frame) / path.</summary>
internal sealed class ConfigCommand : ITuiCommand
{

    public Task ExecuteAsync(TuiCommandContext ctx, CancellationToken ct)
    {
        Ensure.NotNull(ctx);
        var host = ctx.Host;

        host.Palette.PushFrame(new PaletteFrame(
            "Config",
            "config",
            new List<CommandItem>
            {
                new("settings", "Settings", "Open the interactive settings window", string.Empty, "Actions"),
                new("view", "View Configuration", "Show current runtime configuration", string.Empty, "Actions"),
                new("set", "Set Option", "Change a configuration parameter", string.Empty, "Actions"),
                new("path", "Config Path", "Show filesystem location of config.json", string.Empty, "Actions")
            }),
            onCommitAsync: (item, frameCt) => HandleMenuAsync(host, item, frameCt));
        host.WakeUp();
        return Task.CompletedTask;
    }

    private static async Task HandleMenuAsync(ITuiCommandSurface host, CommandItem item, CancellationToken ct)
    {
        if (item.Id == "settings")
        {
            if (host.HasSettingsOverlay)
            {
                host.OpenSettings();
            }
            else
            {
                host.Bridge.AppendSystemLine("! settings unavailable in this host");
                host.Palette.Hide();
                host.WakeUp();
            }

            return;
        }

        if (item.Id == "view")
        {
            await ViewConfigAsync(host, ct).ConfigureAwait(false);
            return;
        }

        if (item.Id == "path")
        {
            host.Bridge.AppendSystemLine($"Config path: {host.Config.DefaultPath}");
            host.Palette.Hide();
            host.WakeUp();
            return;
        }

        if (item.Id == "set")
        {
            ShowSetList(host);
        }
    }

    private static async Task ViewConfigAsync(ITuiCommandSurface host, CancellationToken ct)
    {
        var configStore = host.Config;
        var configResult = await configStore.LoadAsync(ct).ConfigureAwait(false);
        if (configResult.IsSuccess)
        {
            var c = configResult.Value;
            var sb = new StringBuilder();
            sb.AppendLine("Current configuration:");
            sb.AppendLine($"  model: {c.Model}");
            sb.AppendLine($"  provider: {c.Provider}");
            sb.AppendLine($"  agent: {c.Agent}");
            sb.AppendLine($"  tui: {c.Tui}");
            sb.AppendLine($"  storage: {c.Storage}");
            sb.AppendLine($"  maxSteps: {c.MaxSteps}");
            sb.AppendLine($"  costLimit: {c.CostLimit}");
            host.Bridge.AppendSystemLine(sb.ToString());
        }
        else
        {
            host.Bridge.AppendSystemLine($"! {configResult.Error}");
        }
        host.Palette.Hide();
        host.WakeUp();
    }

    private static void ShowSetList(ITuiCommandSurface host)
    {
        var keyItems = new List<CommandItem>
        {
            new("model", CommandNameHumanizer.Humanize("Model"), "LLM model id", string.Empty, "Keys"),
            new("provider", CommandNameHumanizer.Humanize("Provider"), "LLM provider id", string.Empty, "Keys"),
            new("agent", CommandNameHumanizer.Humanize("Agent"), "Agent name", string.Empty, "Keys"),
            new("tui", CommandNameHumanizer.Humanize("Tui"), "TUI renderer", string.Empty, "Keys"),
            new("storage", CommandNameHumanizer.Humanize("Storage"), "Storage backend", string.Empty, "Keys"),
            // #1118: the key is the step BUDGET of a run — the number of LLM
            // turns the run may take — so the description says that, not
            // "per turn", which read as a per-message limit.
            new("maxsteps", CommandNameHumanizer.Humanize("MaxSteps"), "Step budget per agent run", string.Empty, "Keys"),
            new("costlimit", CommandNameHumanizer.Humanize("CostLimit"), "Cost limit per session", string.Empty, "Keys")
        };

        host.Palette.PushFrame(new PaletteFrame(
            "Set Option",
            "config / set",
            keyItems),
            onCommitAsync: (keyItem, frameCt) => ShowValueInput(host, keyItem));
        host.WakeUp();
    }

    private static Task ShowValueInput(ITuiCommandSurface host, CommandItem keyItem)
    {
        host.Palette.PushFrame(new PaletteFrame(
            $"config / set / {keyItem.Id}",
            $"config / set / {keyItem.Id}",
            [],
            IsInput: true,
            InputPlaceholder: "new value..."),
            onInputSubmitAsync: (value, frameCt) => ApplyValueAsync(host, keyItem.Id, value, frameCt));
        host.WakeUp();
        return Task.CompletedTask;
    }

    private static async Task ApplyValueAsync(ITuiCommandSurface host, string keyId, string value, CancellationToken ct)
    {
        Result result = await host.Config.SetAsync(keyId, value, ct).ConfigureAwait(false);
        host.Bridge.AppendSystemLine(result.IsSuccess
            ? $"✓ Set {keyId} = {value}"
            : $"✗ Failed: {result.Error}");
        host.Palette.Hide();
        host.WakeUp();
    }
}
