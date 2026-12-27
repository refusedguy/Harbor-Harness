using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Application.Configuration;
using Harbor.Registries.Agents;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.App.State;
using Harbor.Ui.App.Palette;

namespace Harbor.App.Cli.Repl.Commands;

/// <summary>
///     TUI adapter fallback for hosts without the unified model picker: lists
///     the provider catalogue in the command palette and applies the chosen
///     model to config, sidebar, session and agent. Renderer-neutral dispatch
///     lives in <c>Harbor.Ui.App.Commands.Handlers.ModelCommand</c>.
/// </summary>
internal static class TuiModelPalette
{
    internal static async Task ShowAsync(ITuiCommandSurface host, CancellationToken ct)
    {
        if (host.Agent.IsRunning())
        {
            host.Bridge.AppendSystemLine("⚠ Agent is busy — wait for completion or press Esc / Ctrl+C to abort.");
            host.WakeUp();
            return;
        }

        var providers = host.ProviderRegistry;
        var allModels = await providers.GetAllModelsAsync(ct).ConfigureAwait(false);
        if (allModels.IsFailure)
        {
            host.Bridge.AppendSystemLine($"! {allModels.Error}");
            host.WakeUp();
            return;
        }

        var items = new List<CommandItem>();
        foreach (var group in allModels.Value.GroupBy(m => m.ProviderId))
        {
            foreach (var m in group)
            {
                items.Add(new CommandItem(
                    m.Id,
                    m.Id,
                    m.DisplayName,
                    string.Empty,
                    group.Key));
            }
        }

        host.Palette.PushFrame(new PaletteFrame(
            "Select Model",
            "model",
            items),
            onCommitAsync: (item, frameCt) => ApplyModelAsync(host, item, frameCt));
        host.WakeUp();
    }

    private static async Task ApplyModelAsync(ITuiCommandSurface host, CommandItem item, CancellationToken ct)
    {
        string providerId = !string.IsNullOrEmpty(item.Group) ? item.Group : host.SessionModel.ProviderId;
        string modelId = item.Id;
        string canonicalModel = $"{providerId}/{modelId}";

        var configStore = host.ConfigStore;
        var result = await configStore.UpdateAsync(c =>
        {
            c.Provider = providerId;
            c.Model = canonicalModel;
            return c;
        }, ct).ConfigureAwait(false);

        if (result.IsSuccess)
        {
            host.Bridge.AppendSystemLine($"✓ Model switched to {canonicalModel}");
            host.Status.Model = modelId;
            if (host.Screen.Sidebar is { } sb)
            {
                sb.State = sb.State with
                {
                    Model = canonicalModel,
                    ContextWindow = await host.ResolveContextWindowAsync(providerId, modelId, ct).ConfigureAwait(false),
                };
            }

            host.Selection.Clear();

            var agentDef = host.AgentRegistry
                .GetAgent(AgentName.Create(host.SessionModel.Agent));
            if (agentDef.IsSuccess)
            {
                host.SessionModel = host.SessionModel with { ProviderId = providerId, Model = modelId };
                host.Agent.Initialize(host.SessionModel, agentDef.Value.WithModel(modelId, providerId));
                _ = host.Store.Dispatch(new HarborAppMsg.ConfigureRuntime(modelId, providerId, host.SessionModel.Agent));
            }
        }
        else
        {
            host.Bridge.AppendSystemLine($"✗ Failed: {result.Error}");
        }
        host.Palette.Hide();
        host.WakeUp();
    }
}
