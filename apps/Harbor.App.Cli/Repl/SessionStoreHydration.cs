using System.Collections.Immutable;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Ui.Framework.State;

namespace Harbor.App.Cli.Repl;

internal static class SessionStoreHydration
{
    internal static void Hydrate(
        UiStore<UiState, AppMsg, TuiEffect> store,
        Session session,
        ImmutableArray<ChatLine> lines,
        int scrollOffset,
        IReadOnlyList<AgentMessage>? history = null,
        SessionMetadata? usage = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(session);
        _ = store.Dispatch(new ChatAppMsg.HydrateSession(
            session.Model,
            session.ProviderId,
            session.Agent,
            lines,
            session.Status,
            Math.Max(0, scrollOffset)));
        SessionMetadata seed = usage ?? SideBarUsageSync.SeedMetadata(session, history);
        _ = store.Dispatch(new ChatAppMsg.Agent(new SessionStatsEvent(session.Id, seed)));
    }
}
