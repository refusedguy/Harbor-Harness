using Harbor.Abstractions.Events;
using Harbor.Abstractions.Extensions;
using Harbor.Ui.App.Streaming;
using Harbor.Tui.CellForge.Streaming;

namespace Harbor.Tui.CellForge.Widgets;

/// <summary>
///     Thin CellForge bus adapter over the renderer-neutral
///     <see cref="SubAgentEventFeed" /> (ADR-088 S14): it owns the event
///     subscription and forwards each <see cref="AgentEvent" /> to the shared
///     tracker; child-session gating and tracking maps live in
///     <see cref="Harbor.Ui.App.Streaming" />.
/// </summary>
public sealed class SubAgentCardFeed : IDisposable
{
    private readonly SubAgentEventFeed _feed;
    private readonly EventSubscription _subscription;

    public SubAgentCardFeed(SubAgentCardBlock block, IEventBus bus, bool autoSubscribe = true)
        : this(RequireBlock(block).Tracker, bus, autoSubscribe)
    {
    }

    internal SubAgentCardFeed(SubAgentCardTracker tracker, IEventBus bus, bool autoSubscribe = true)
        : this(new SubAgentEventFeed(tracker), bus, autoSubscribe)
    {
    }

    internal SubAgentCardFeed(SubAgentEventFeed feed, IEventBus bus, bool autoSubscribe = true)
    {
        _feed = feed ?? throw new ArgumentNullException(nameof(feed));
        Ensure.NotNull(bus);
        _subscription = new EventSubscription(bus, (AgentEvent evt, CancellationToken ct) =>
        {
            Apply(evt);
            return ValueTask.CompletedTask;
        }, autoSubscribe);
    }

    /// <summary>True when the last event passed to <see cref="Apply" /> belonged
    /// to a child sub-agent session (including a child tool call).</summary>
    public bool LastEventWasChild => _feed.LastEventWasChild;

    /// <summary>Render-path event entry point (also used by tests).</summary>
    public void Apply(AgentEvent evt) => _feed.Apply(evt);

    public void Dispose() => _subscription.Dispose();

    private static SubAgentCardBlock RequireBlock(SubAgentCardBlock block) =>
        block ?? throw new ArgumentNullException(nameof(block));
}
