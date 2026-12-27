using System.Text;
using Harbor.Abstractions.Extensions;
using Harbor.App.Cli.Configuration;
using Harbor.Application.Configuration;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.Commands;
using Harbor.Ui.App.Commands;

namespace Harbor.App.Cli.Repl.Commands;

/// <summary>Config menu: view / set (validated input frame) / path.</summary>
internal sealed class ConfigCommand : IReplCommand
{
    public string Id => "config";
    public IReadOnlyList<string> Aliases => ["cfg"];
    public string Title => "Config";
    public string Description => "view or change runtime configuration";
    public string Group => "Config";

    public Task ExecuteAsync(ReplCommandContext ctx, CancellationToken ct)
    {
        Ensure.NotNull(ctx);
        var host = ctx.Host;

        host.Palette.Model.PushFrame(new PaletteFrame(
            "Config", "config",
            new List<CommandItem>
            {
                new("settings", "Settings", "Open the interactive settings window", string.Empty, "Actions"),
                new("view", "View Configuration", "Show current runtime configuration", string.Empty, "Actions"),
                new("set", "Set Option", "Change a configuration parameter", string.Empty, "Actions"),
                new("path", "Config Path", "Show filesystem location of config.json", string.Empty, "Actions")
            },
            OnCommitAsync: (item, frameCt) => HandleMenuAsync(host, item, frameCt)));
        host.WakeUp();
        return Task.CompletedTask;
    }

    private static async Task HandleMenuAsync(IReplHost host, CommandItem item, CancellationToken ct)
    {
        if (item.Id == "settings")
        {
            if (host is ISettingsOverlayHost settingsHost)
            {
                settingsHost.OpenSettings();
            }
            else
            {
                host.Bridge.AppendSystemLine("! settings unavailable in this host");
                host.Palette.Model.Hide();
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
            host.Bridge.AppendSystemLine($"Config path: {JsonConfigStore.GetDefaultPath()}");
            host.Palette.Model.Hide();
            host.WakeUp();
            return;
        }

        if (item.Id == "set")
        {
            ShowSetList(host);
        }
    }

    private static async Task ViewConfigAsync(IReplHost host, CancellationToken ct)
    {
        var configStore = host.ConfigStore;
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
        host.Palette.Model.Hide();
        host.WakeUp();
    }

    private static void ShowSetList(IReplHost host)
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

        host.Palette.Model.PushFrame(new PaletteFrame(
            "Set Option", "config / set", keyItems,
            OnCommitAsync: (keyItem, frameCt) => ShowValueInput(host, keyItem)));
        host.WakeUp();
    }

    private static Task ShowValueInput(IReplHost host, CommandItem keyItem)
    {
        host.Palette.Model.PushFrame(new PaletteFrame(
            $"config / set / {keyItem.Id}", $"config / set / {keyItem.Id}",
            [],
            IsInput: true,
            InputPlaceholder: "new value...",
            OnInputSubmitAsync: (value, frameCt) => ApplyValueAsync(host, keyItem.Id, value, frameCt)));
        host.WakeUp();
        return Task.CompletedTask;
    }

    private static async Task ApplyValueAsync(IReplHost host, string keyId, string value, CancellationToken ct)
    {
        // #709: this command had its own key table and disagreed with the slash
        // command (and therefore with `harbor config`) about half of it. It
        // already refused `maxsteps`/`costlimit` in words; `model`/`provider`/
        // `agent` went through `HarborConfig`'s `_ = TrySet…(value)` setters, so
        // a discarded value still got a `✓ Set model = …`. One table now decides,
        // and the messages below are the ones this file already used.
        //
        // The decision happens BEFORE the store is touched (ROP: `UpdateAsync`'s
        // updater cannot report a failure, and `HarborConfig.TrySet*` mutate
        // before they report, so validating through them inside the updater would
        // apply a refused value as a deletion).
        var decision = ConfigValueSetter.Decide(keyId, value);
        if (decision.IsFailure)
        {
            host.Bridge.AppendSystemLine($"✗ {decision.Error}");
            host.Palette.Model.Hide();
            host.WakeUp();
            return;
        }

        // Read the mutation in the block the guard above already left, not inside
        // the `UpdateAsync` lambda: there the check and the read sit in different
        // scopes and CFE0001 cannot see across the boundary.
        Action<HarborConfig> apply = decision.Value;

        var configStore = host.ConfigStore;
        var updateResult = await configStore.UpdateAsync(c =>
        {
            apply(c);
            return c;
        }, ct).ConfigureAwait(false);

        host.Bridge.AppendSystemLine(updateResult.IsSuccess
            ? $"✓ Set {keyId} = {value}"
            : $"✗ Failed: {updateResult.Error}");
        host.Palette.Model.Hide();
        host.WakeUp();
    }
}
