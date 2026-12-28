using CSharpFunctionalExtensions;
using Harbor.Abstractions.Extensions;
using Harbor.Abstractions.Models;
using Harbor.Ipc;

using Harbor.Tui.CellForge.Host;

namespace Harbor.Tui.CellForge.Host.Commands;

/// <summary><c>/fork &lt;session-id&gt; &lt;message-id&gt;</c>: branch a session at a message.</summary>
internal sealed class ForkCommand : ITuiCommand
{
    public async Task ExecuteAsync(TuiCommandContext ctx, CancellationToken ct)
    {
        Ensure.NotNull(ctx);
        var host = ctx.Host;
        string[] args = Arguments(ctx.RawInput);
        if (args.Length < 2)
        {
            host.Bridge.AppendSystemLine("Usage: /fork <session-id> <message-id>");
            host.WakeUp();
            return;
        }

        IHarborSessionClient sessionClient =
            host.Ports.SessionClient ?? (IHarborSessionClient)host.Ports.ClientHost.Client;
        Result<Session> forked = await sessionClient
            .ForkSessionAsync(args[0], args[1], ct)
            .ConfigureAwait(false);
        if (forked.IsFailure)
        {
            host.Bridge.AppendSystemLine($"Fork failed: {forked.Error}");
            host.WakeUp();
            return;
        }

        Result<IReadOnlyList<AgentMessage>> messages = await sessionClient
            .GetMessagesAsync(forked.Value.Id, ct)
            .ConfigureAwait(false);
        int copied = messages.IsSuccess ? messages.Value.Count : 0;
        host.Bridge.AppendSystemLine($"Forked → {forked.Value.Id}: copied {copied} message(s).");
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
