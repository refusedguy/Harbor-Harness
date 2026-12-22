using Harbor.Abstractions.Models;
using Harbor.Abstractions.Sessions;

namespace Harbor.Application.Sessions;

/// <summary>
///     Optional capability on a compaction service that can include fixed
///     prompt/tool overhead in its trigger and cut-point math. The base
///     <see cref="ICompactionService" /> contract stays unchanged.
/// </summary>
public interface IContextBudgetCompactionService : ICompactionService
{
    /// <summary>Overhead-aware compaction verdict.</summary>
    bool ShouldCompact(IReadOnlyList<AgentMessage> messages, ModelInfo model, int fixedOverheadTokens);

    /// <summary>Overhead-aware compaction run.</summary>
    Task<Result<CompactionResult>> CompactAsync(
        string sessionId,
        IReadOnlyList<AgentMessage> messages,
        ModelInfo model,
        int fixedOverheadTokens,
        CancellationToken ct = default);
}
