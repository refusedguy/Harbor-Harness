using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Extensions;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Application.Configuration;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Registries.Agents;

using Harbor.Ui.App.State;
using Harbor.Ui.App.Palette;
namespace Harbor.App.Cli.Repl.Commands;

/// <summary>Agent switcher: agent list → config update → agent re-init.</summary>
internal sealed class AgentCommand : ITuiCommand
{

    public Task ExecuteAsync(TuiCommandContext ctx, CancellationToken ct)
    {
        Ensure.NotNull(ctx);
        var host = ctx.Host;
        if (host.Agent.IsRunning())
        {
            host.Bridge.AppendSystemLine("⚠ Agent is busy — wait for completion or press Esc / Ctrl+C to abort.");
            host.WakeUp();
            return Task.CompletedTask;
        }

        var registry = host.AgentRegistry;
        var items = registry.GetAllAgents()
            .Select(a => new CommandItem(
                a.Name.Value,
                a.Name.Value,
                a.Description,
                string.Empty,
                "Agents"))
            .ToList();

        host.Palette.PushFrame(new PaletteFrame(
            "Select Agent",
            "agent",
            items),
            onCommitAsync: (item, frameCt) => ApplyAgentAsync(host, registry, item, frameCt));
        host.WakeUp();
        return Task.CompletedTask;
    }

    private static async Task ApplyAgentAsync(ITuiCommandSurface host, IAgentRegistry registry, CommandItem item, CancellationToken ct)
    {
        var configStore = host.ConfigStore;
        var result = await configStore.UpdateAsync(c =>
        {
            c.Agent = item.Id;
            return c;
        }, ct).ConfigureAwait(false);

        if (result.IsSuccess)
        {
            host.Bridge.AppendSystemLine($"✓ Switched to agent: {item.Id}");
            host.Selection.Clear();
            var agentDef = registry.GetAgent(AgentName.Create(item.Id));
            if (agentDef.IsSuccess)
            {
                host.Agent.Initialize(host.SessionModel, agentDef.Value);
                _ = host.Store.Dispatch(new HarborAppMsg.ConfigureRuntime(host.SessionModel.Model, host.SessionModel.ProviderId, item.Id));
                if (host.Screen.Sidebar is { } sidebar)
                {
                    sidebar.State = sidebar.State with { Agent = item.Id };
                }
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
