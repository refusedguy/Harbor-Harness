using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Extensions;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Sessions;
using Harbor.App.Cli.Commands;
using Harbor.Tui.CellForge.Mascot;

namespace Harbor.App.Cli.Repl.Commands;

/// <summary>
/// <c>/undo</c> — rewinds the session surface to the message before the last
/// user prompt through the store's append-only rewind (which sets the rewind
/// trail and the <c>HasRewinds</c> cache invalidation path).
/// </summary>
internal sealed class UndoCommand : IReplCommand
{
    public string Id => "undo";
    public IReadOnlyList<string> Aliases => ["rewind"];
    public string Title => "Undo";
    public string Description => "undo the last turn (rewind the session surface)";
    public string Group => "Sessions";

    public async Task ExecuteAsync(ReplCommandContext ctx, CancellationToken ct)
    {
        Ensure.NotNull(ctx);
        var host = ctx.Host;
        if (host.Agent.IsRunning())
        {
            host.Bridge.AppendSystemLine("⚠ Agent is busy — wait for completion or press Esc / Ctrl+C to abort.");
            host.WakeUp();
            return;
        }

        if (host.SessionStore is not { } store)
        {
            host.Bridge.AppendSystemLine("! undo unavailable: host without a session store");
            host.WakeUp();
            return;
        }

        string sessionId = host.SessionModel.Id;
        var messagesResult = await store.GetMessagesAsync(sessionId, ct).ConfigureAwait(false);
        if (messagesResult.IsFailure)
        {
            host.Bridge.AppendSystemLine($"! undo failed: {messagesResult.Error}");
            host.WakeUp();
            return;
        }

        IReadOnlyList<AgentMessage> messages = messagesResult.IsSuccess
            ? messagesResult.Value
            : Array.Empty<AgentMessage>();
        int lastUserIndex = -1;
        for (int i = messages.Count - 1; i >= 0; i--)
        {
            if (messages[i] is UserMessage)
            {
                lastUserIndex = i;
                break;
            }
        }

        if (lastUserIndex <= 0)
        {
            host.Bridge.AppendSystemLine("nothing to undo");
            host.WakeUp();
            return;
        }

        string anchorId = messages[lastUserIndex - 1].Id;
        var rewound = await store.RewindMessagesAfterAsync(sessionId, anchorId, ct).ConfigureAwait(false);
        if (rewound.IsFailure)
        {
            host.Bridge.AppendSystemLine($"! undo failed: {rewound.Error}");
            host.WakeUp();
            return;
        }

        int removed = rewound.IsSuccess ? rewound.Value : 0;

        var remainingResult = await store.GetMessagesAsync(sessionId, ct).ConfigureAwait(false);
        IReadOnlyList<AgentMessage> remaining = remainingResult.IsSuccess
            ? remainingResult.Value
            : Array.Empty<AgentMessage>();
        host.Bridge.ResetMessageTracking();
        host.Timeline.Clear();
        host.Selection.Clear();
        host.ScrollTimelineToEnd();
        if (remaining.Count > 0)
        {
            host.Bridge.ReplayHistory(remaining);
        }

        SessionMetadata usage = SideBarUsageSync.MetadataFromCost(
            host.Store.State.Chat.Cost,
            remaining.Count);
        SessionStoreHydration.Hydrate(
            host.Store,
            host.SessionModel,
            SessionSwitchManager.ToChatLines(remaining),
            0,
            remaining,
            usage);
        if (host is CellForgeReplRunner runner)
        {
            await runner.Sessions.RefreshSidebarAsync(host.SessionModel, remaining, ct).ConfigureAwait(false);
        }

        host.Bridge.AppendSystemLine(
            $"↶ undone {removed} message{(removed == 1 ? string.Empty : "s")}");
        if (host is CellForgeReplRunner undoRunner)
        {
            undoRunner.NotifyMascotQuip(MascotQuipEvent.Undo);
        }

        // A session that edited files through the write decorator keeps its
        // pre-image journal under <workspace>/.rewind/<session-id>; restore it
        // with the same runner the CLI `sessions rewind --files` verb uses.
        string directory = host.SessionModel.Directory;
        if (!string.IsNullOrWhiteSpace(directory))
        {
            string journal = Path.Combine(directory, ".rewind", sessionId, "journal.jsonl");
            if (File.Exists(journal))
            {
                var output = new StringWriter();
                var error = new StringWriter();
                int exit = await SessionFileRewindRunner
                    .RunAsync(output, error, directory, sessionId, null, ct)
                    .ConfigureAwait(false);
                string restored = output.ToString().Trim();
                string problem = error.ToString().Trim();
                if (exit == 0 && restored.Length > 0
                    && !restored.StartsWith("No recorded files", StringComparison.Ordinal))
                {
                    host.Bridge.AppendSystemLine(restored);
                }
                else if (problem.Length > 0)
                {
                    host.Bridge.AppendSystemLine("! file restore: " + problem);
                }
            }
        }

        host.WakeUp();
    }
}
