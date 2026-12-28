using Harbor.Abstractions.Models;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.App.Client;
using Harbor.Ui.App.Projection;
using Harbor.Ui.Framework.Rendering.Widgets;
using Harbor.Ui.App.State;

namespace Harbor.Tui.CellForge.Host;

/// <summary>
///     Projects one session usage snapshot onto both the footer status model and
///     the sidebar. The TEA store's <see cref="CostSnapshot" /> is the single
///     live source (fed by <c>SessionStatsEvent</c> on local and attach paths);
///     both surfaces therefore show the same tokens, cache and cost before and
///     after a reattach. The pure metadata conversions live in
///     <see cref="SessionUsageProjection" /> in the app layer.
/// </summary>
internal static class SideBarUsageSync
{
    internal static SessionMetadata SeedMetadata(Session session, IReadOnlyList<AgentMessage>? history = null) =>
        SessionUsageProjection.SeedMetadata(session, history);

    internal static CostSnapshot CostFromMetadata(SessionMetadata metadata) =>
        SessionUsageProjection.CostFromMetadata(metadata);

    internal static SessionMetadata MetadataFromCost(CostSnapshot cost, int messageCount) =>
        SessionUsageProjection.MetadataFromCost(cost, messageCount);

    internal static void ApplyToStatus(StatusViewModel status, CostSnapshot cost)
    {
        // Cumulative input keeps the footer aligned with the sidebar's TokensIn;
        // current context occupancy is rendered separately as ctx N%.
        status.SetUsage(
            cost.TokensIn,
            cost.TokensOut,
            cost.IsCostUnpriced ? null : cost.CostUsd);
        status.SetCache(cost.TokensIn, cost.TokensCacheRead, cost.TokensCacheWrite);
    }

    internal static void ApplyToSidebar(
        SideBarPanel? sidebar,
        CostSnapshot cost,
        int messageCount,
        string? directory = null)
    {
        if (sidebar is null)
        {
            return;
        }

        sidebar.State = sidebar.State with
        {
            TokensIn = cost.TokensIn,
            TokensOut = cost.TokensOut,
            CostUsd = (double)cost.CostUsd,
            TokensCacheRead = cost.TokensCacheRead,
            TokensCacheWrite = cost.TokensCacheWrite,
            MessageCount = messageCount,
            ContextTokens = cost.ContextTokens,
            Directory = directory ?? sidebar.State.Directory,
            DirectoryDisplay = directory is null
                ? sidebar.State.DirectoryDisplay
                : SideBarDirectory.TailTruncate(directory),
        };
    }
}
