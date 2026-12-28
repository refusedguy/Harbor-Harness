using CSharpFunctionalExtensions;
using Harbor.Abstractions.Extensions;

using Harbor.Tui.CellForge.Host;

namespace Harbor.Tui.CellForge.Host.Commands;

/// <summary><c>/permissions</c>: list, edit or clear persisted permission rules.</summary>
internal sealed class PermissionsCommand : ITuiCommand
{
    public async Task ExecuteAsync(TuiCommandContext ctx, CancellationToken ct)
    {
        Ensure.NotNull(ctx);
        var host = ctx.Host;
        if (host.Ports.Permissions is not { } permissions)
        {
            host.Bridge.AppendSystemLine("Permissions: not available in this host.");
            host.WakeUp();
            return;
        }

        var state = host.Ports.ClientHost.Run.State;
        string? activeAgent = state.HasValue ? state.Value.Agent.Name.Value : null;
        string[] args = Arguments(ctx.RawInput);
        var writer = new Action<string>(line => host.Bridge.AppendSystemLine(line));
        _ = await permissions
            .ExecuteAsync(activeAgent, host.SessionModel, args, writer, ct)
            .ConfigureAwait(false);
        host.WakeUp();
    }

    private static string[] Arguments(string? rawInput)
    {
        if (string.IsNullOrWhiteSpace(rawInput))
        {
            return [];
        }

        string[] parts = rawInput[1..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length > 1 ? parts[1..] : [];
    }
}
