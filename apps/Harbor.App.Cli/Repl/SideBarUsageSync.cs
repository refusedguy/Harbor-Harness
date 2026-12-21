using Harbor.Abstractions.Models;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.Projection;
using Harbor.Ui.Framework.Rendering.Widgets;
using Harbor.Ui.Framework.State;

namespace Harbor.App.Cli.Repl;

/// <summary>
///     Projects one session usage snapshot onto both the footer status model and
///     the sidebar. The TEA store's <see cref="CostSnapshot" /> is the single
///     live source (fed by <c>SessionStatsEvent</c> on local and attach paths);
///     both surfaces therefore show the same tokens, cache and cost before and
///     after a reattach.
/// </summary>
internal static class SideBarUsageSync
{
    /// <summary>
    ///     Pick the session totals to display on hydration: persisted session
    ///     metadata when the store has any, otherwise summed assistant usage from
    ///     replayed history (older stores that did not persist metadata).
    /// </summary>
    internal static SessionMetadata SeedMetadata(Session session, IReadOnlyList<AgentMessage>? history = null)
    {
        SessionMetadata metadata = session.Metadata;
        if (HasUsage(metadata) || history is null || history.Count == 0)
        {
            return metadata;
        }

        long input = 0;
        long output = 0;
        long cacheRead = 0;
        long cacheWrite = 0;
        int count = 0;
        for (int i = 0; i < history.Count; i++)
        {
            count++;
            if (history[i] is AssistantMessage assistant)
            {
                input += assistant.Usage.InputTokens;
                output += assistant.Usage.OutputTokens;
                cacheRead += assistant.Usage.CacheReadTokens ?? 0;
                cacheWrite += assistant.Usage.CacheWriteTokens ?? 0;
            }
        }

        return new SessionMetadata(
            Cost: 0m,
            TokensInput: ClampToInt(input),
            TokensOutput: ClampToInt(output),
            TokensReasoning: 0,
            TokensCacheRead: ClampToInt(cacheRead),
            TokensCacheWrite: ClampToInt(cacheWrite),
            MessageCount: count,
            TimeCompacting: null,
            IsCostKnown: true);
    }

    internal static CostSnapshot CostFromMetadata(SessionMetadata metadata) =>
        new(
            metadata.TokensInput,
            metadata.TokensOutput,
            metadata.Cost,
            !metadata.IsCostKnown,
            ContextTokens: 0,
            metadata.TokensCacheRead,
            metadata.TokensCacheWrite);

    internal static SessionMetadata MetadataFromCost(CostSnapshot cost, int messageCount) =>
        new(
            cost.CostUsd,
            ClampToInt(cost.TokensIn),
            ClampToInt(cost.TokensOut),
            0,
            ClampToInt(cost.TokensCacheRead),
            ClampToInt(cost.TokensCacheWrite),
            messageCount,
            null,
            IsCostKnown: !cost.IsCostUnpriced);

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

    private static bool HasUsage(SessionMetadata metadata) =>
        metadata.TokensInput > 0
        || metadata.TokensOutput > 0
        || metadata.TokensCacheRead > 0
        || metadata.TokensCacheWrite > 0
        || metadata.Cost != 0m
        || metadata.MessageCount > 0;

    private static int ClampToInt(long value) =>
        value <= 0 ? 0 : value >= int.MaxValue ? int.MaxValue : (int)value;
}
