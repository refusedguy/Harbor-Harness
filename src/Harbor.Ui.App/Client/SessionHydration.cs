using System.Collections.Immutable;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Ui.App.State;

namespace Harbor.Ui.App.Client;

/// <summary>
///     Renderer-neutral session hydration: one atomic session swap followed by
///     the persisted usage seed. The renderer replays its own timeline blocks
///     separately; the store receives the same transcript lines once.
/// </summary>
public static class SessionHydration
{
    /// <summary>Hydrate the store with a concrete session and transcript.</summary>
    public static void Hydrate(
        HarborUiStore store,
        Session session,
        ImmutableArray<ChatLine> lines,
        int scrollOffset,
        IReadOnlyList<AgentMessage>? history = null,
        SessionMetadata? usage = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(session);
        _ = store.Dispatch(new HarborAppMsg.HydrateSession(
            session.Model,
            session.ProviderId,
            session.Agent,
            lines,
            session.Status,
            Math.Max(0, scrollOffset)));
        SessionMetadata seed = usage ?? SessionUsageProjection.SeedMetadata(session, history);
        _ = store.Dispatch(new HarborAppMsg.Agent(new SessionStatsEvent(session.Id, seed)));
    }

    /// <summary>Reset the active transcript and chrome with no history.</summary>
    public static void HydrateEmpty(HarborUiStore store, Session session)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(session);
        _ = store.Dispatch(new HarborAppMsg.HydrateSession(
            session.Model,
            session.ProviderId,
            session.Agent,
            ImmutableArray<ChatLine>.Empty,
            session.Status));
    }
}
