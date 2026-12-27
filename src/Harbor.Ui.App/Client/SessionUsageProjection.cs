using Harbor.Abstractions.Models;
using Harbor.Ui.App.State;

namespace Harbor.Ui.App.Client;

/// <summary>
///     Pure usage projections shared by the client host hydration and the
///     renderer's status/sidebar mirror. Costs and token counts come from the
///     core's persisted metadata; nothing here forms a price.
/// </summary>
public static class SessionUsageProjection
{
    /// <summary>
    ///     Pick the session totals to display on hydration: persisted session
    ///     metadata when the store has any, otherwise summed assistant usage from
    ///     replayed history (older stores that did not persist metadata).
    /// </summary>
    public static SessionMetadata SeedMetadata(Session session, IReadOnlyList<AgentMessage>? history = null)
    {
        ArgumentNullException.ThrowIfNull(session);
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

    /// <summary>Project persisted session metadata into the UI cost snapshot.</summary>
    public static CostSnapshot CostFromMetadata(SessionMetadata metadata) =>
        new(
            metadata.TokensInput,
            metadata.TokensOutput,
            metadata.Cost,
            !metadata.IsCostKnown,
            ContextTokens: 0,
            metadata.TokensCacheRead,
            metadata.TokensCacheWrite);

    /// <summary>Project the UI cost snapshot back into session metadata.</summary>
    public static SessionMetadata MetadataFromCost(CostSnapshot cost, int messageCount) =>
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
