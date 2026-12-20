using System.Collections.Immutable;
using Harbor.Abstractions.Models;
using Harbor.Ui.Framework.State;

namespace Harbor.App.Cli.Repl;

internal static class SessionStoreHydration
{
    internal static void Hydrate(
        UiStore store,
        Session session,
        ImmutableArray<ChatLine> lines,
        int scrollOffset)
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
    }
}
