using Harbor.Abstractions.Events;
using Harbor.Terminal.Abstractions;
using Harbor.Ui.App.State;

namespace Harbor.Tui.CellForge.Streaming;

/// <summary>
///     Live-stream half of the #1494 dispatcher. Only the arms that paint
///     something do work; the rest are declared empty so a new LlmEvent
///     cannot be silently adopted by this walker.
/// </summary>
internal sealed class BridgeLlmEventVisitor(ChatScreenBridge bridge) : LlmEventVisitor
{
    public override void Visit(TextStartEvent e) { }

    public override void Visit(TextDeltaEvent e) => bridge.Streams.Incoming(e.Delta);

    public override void Visit(TextEndEvent e) { }

    public override void Visit(ThinkingStartEvent e) => bridge.Streams.StartThinkingStream();

    public override void Visit(ThinkingDeltaEvent e) => bridge.Streams.IncomingThinking(e.Delta);

    public override void Visit(ThinkingEndEvent e) => bridge.Streams.FinishThinkingStream();

    public override void Visit(ToolCallStartEvent e) =>
        bridge.Cards.EnsureCard(e.Id, e.ToolName, argsSummary: null);

    public override void Visit(ToolCallDeltaEvent e) { }

    public override void Visit(ToolCallEndEvent e) { }

    public override void Visit(StepStartEvent e) { }

    public override void Visit(StepFinishEvent e)
    {
        var usage = e.Usage;
        if (usage is null)
        {
            return;
        }

        bridge.Streams.AddStepUsage(usage.InputTokens, usage.OutputTokens);
        // #623: prompt tokens of the request just sent = the context
        // window's real occupancy. Cache reads/writes are part of the prompt
        // the provider accepted, matching the reducer's ContextTokens sum.
        long requestTokens = (long)usage.InputTokens
            + (usage.CacheReadTokens ?? 0)
            + (usage.CacheWriteTokens ?? 0);
        bridge.Context.NoteRequestSize(requestTokens);
        if (bridge.Status.ContextWindow > 0
            && bridge.Status.TryGetContextTokens(out int usedTokens))
        {
            double percent = usedTokens * 100.0 / bridge.Status.ContextWindow;
            _ = bridge.Quips.OnContextUsage(percent);
        }
    }

    public override void Visit(FinishEvent e) { }

    public override void Visit(ErrorEvent e) { }
}
