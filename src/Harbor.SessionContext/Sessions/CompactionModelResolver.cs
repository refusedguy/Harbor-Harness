using Harbor.Abstractions.Models;
using Harbor.Abstractions.Providers;
using Harbor.Abstractions.Sessions;
using Microsoft.Extensions.Logging;

namespace Harbor.Application.Sessions;

/// <summary>
///     Resolves the summarization target for <see cref="CompactionService" />:
///     prefers the configured cheap secondary model (<c>"provider/model"</c>)
///     and falls back to the primary client/model when no secondary is
///     configured or resolution fails.
/// </summary>
/// <remarks>
///     Resolution is lazy and cached per successful pair; ANY resolution failure
///     (provider missing, model not found, catalog fetch failed) falls back to the
///     primary model so a bad secondary config can never break compaction itself.
///     Failures are NOT cached (a transient provider outage must not pin the
///     fallback forever), and first resolution is single-flight so a burst of first
///     compactions issues one catalog call (#2581). Shares the compaction logger so
///     log categories stay identical to pre-extraction.
/// </remarks>
internal sealed class CompactionModelResolver(
    IProviderRegistry providers,
    ILogger logger,
    string? secondaryModel)
{
    /// <summary>
    ///     A successfully resolved secondary (cheap) summarization client+model pair.
    /// </summary>
    private sealed record ResolvedSecondary(ILlmClient Client, ModelInfo Model);

    // Ф8/A3: lazily resolved secondary client; successes are cached for the
    // service lifetime, failures are NOT cached (a transient provider outage
    // must not pin the fallback forever). #2581: the resolution itself is now
    // single-flight, so a burst of first compactions issues one catalog call
    // instead of one per caller, while later calls take a volatile fast path.
    private readonly ModelRef? _secondaryRef = ParseSecondary(secondaryModel, logger);

    // #2581: a successful resolution is the lifetime cache. A volatile field
    // publishes it to every reader without a lock, so the hot path stays a plain
    // read. The companion task below makes the FIRST resolution single-flight.
    private volatile ResolvedSecondary? _resolvedSecondary;

    // #2581: CompactionService is an AddSingleton, so N simultaneous first
    // compactions used to each call GetModelsAsync for the same secondary model.
    // Interlocked elects one owner of the catalog lookup and every other caller
    // awaits its task. An unresolved attempt clears the field so a transient
    // outage never pins the primary fallback for the service lifetime.
    private Task<ResolvedSecondary?>? _secondaryResolution;

    /// <summary>
    ///     Prefer the configured cheap secondary model for the summarization
    ///     call; fall back to the primary client/model when no secondary is
    ///     configured or it cannot be resolved.
    /// </summary>
    internal async Task<(ILlmClient Client, ModelInfo Model)> ResolveSummaryTargetAsync(
        ILlmClient primaryClient,
        ModelInfo primaryModel,
        CancellationToken ct)
    {
        ResolvedSecondary? secondary = await TryResolveSecondaryAsync(primaryModel, ct).ConfigureAwait(false);
        if (secondary is not null)
            return (secondary.Client, secondary.Model);

        return (primaryClient, primaryModel);
    }

    /// <summary>
    ///     Parse the configured reference; an invalid value logs the reason at
    ///     Warning and disables the feature. #1582 (ROP corridor, §ROP-001/§ROP-002
    ///     precedent): the old
    ///     <c>parsed.IsSuccess ? parsed.Value : null</c> threw the
    ///     <see cref="ModelRef.TryParse" /> error away — a typo in the
    ///     secondary-model config silently switched fallback summarization off
    ///     with zero signal in logs or diagnostics. The raw invalid value and the
    ///     parse reason now surface via
    ///     <see cref="CompactionModelResolverLog.SecondaryModelInvalid" />,
    ///     the same observability the resolution path gets from
    ///     <see cref="LogSecondaryFallback" />. Silence stays legitimate only for
    ///     a value that was never configured (null/blank) — feature off, not broken.
    /// </summary>
    private static ModelRef? ParseSecondary(string? value, ILogger logger)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        Result<ModelRef> parsed = ModelRef.TryParse(value);
        if (parsed.IsFailure)
        {
            CompactionModelResolverLog.SecondaryModelInvalid(logger, value, parsed.Error);
            return null;
        }

        return parsed.Value;
    }

    /// <summary>
    ///     Resolve the secondary summarization client+model asynchronously, or
    ///     null when no secondary is configured / it cannot be resolved right now.
    /// </summary>
    /// <remarks>
    ///     ROP-B П.22: cache hit short-circuits up front; the miss path is one
    ///     railway (client → catalog → matching model) with memoization as a
    ///     <c>Tap</c> and every failure funneling into a single logged fallback.
    /// </remarks>
    private async Task<ResolvedSecondary?> TryResolveSecondaryAsync(ModelInfo primaryModel, CancellationToken ct)
    {
        if (_secondaryRef is null)
        {
            return null;
        }

        ResolvedSecondary? cached = _resolvedSecondary;
        if (cached is not null)
        {
            return cached;
        }

        // #2581: single-flight the miss path. The winner of the CompareExchange
        // owns the catalog lookup; the others await the very same task instead
        // of starting their own. Before this, a first-use burst produced one
        // GetModelsAsync per caller and a slow catalog delayed all of them.
        Task<ResolvedSecondary?>? pending = Volatile.Read(ref _secondaryResolution);
        if (pending is not null)
        {
            return await pending.ConfigureAwait(false);
        }

        var completion = new TaskCompletionSource<ResolvedSecondary?>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        Task<ResolvedSecondary?>? winner = Interlocked.CompareExchange(
            ref _secondaryResolution, completion.Task, null);
        if (winner is not null)
        {
            return await winner.ConfigureAwait(false);
        }

        ModelRef secondaryRef = _secondaryRef;
        ResolvedSecondary? resolved;
        try
        {
            Result<ResolvedSecondary> outcome = await providers.GetClient(secondaryRef.ProviderId)
                .Bind(client => client.GetModelsAsync(ct).Bind(models =>
                    MatchById(models, secondaryRef.ModelId)
                        .ToResult($"model '{secondaryRef.ModelId}' is not in provider '{secondaryRef.ProviderId}' catalog")
                        .Map(model => new ResolvedSecondary(client, model))))
                .ConfigureAwait(false);

            resolved = outcome
                .Match(static r => (ResolvedSecondary?)r, _ => LogSecondaryFallback(primaryModel));
        }
        catch (Exception ex)
        {
            // Never leave the waiters hanging on a task whose owner threw.
            // Release them with the same exception and let the next attempt
            // retry, the same way the failure branch below does.
            _ = Interlocked.CompareExchange(ref _secondaryResolution, null, completion.Task);
            completion.TrySetException(ex);
            throw;
        }

        if (resolved is not null)
        {
            // Publish the success before releasing the waiters. A caller that
            // already grabbed the shared task sees the same resolved pair.
            _resolvedSecondary = resolved;
            completion.TrySetResult(resolved);
            return resolved;
        }

        // Unresolved is deliberately NOT cached: a provider that was down at
        // first use must be retried on the next compaction. Clear the task so
        // the next caller can start a fresh resolution, then release this batch.
        _ = Interlocked.CompareExchange(ref _secondaryResolution, null, completion.Task);
        completion.TrySetResult(null);
        return null;
    }

    private static Maybe<ModelInfo> MatchById(IReadOnlyList<ModelInfo> models, string modelId)
    {
        for (int i = 0; i < models.Count; i++)
        {
            if (string.Equals(models[i].Id, modelId, StringComparison.Ordinal))
                return models[i];
        }

        return Maybe<ModelInfo>.None;
    }

    /// <summary>Log the fallback once per unresolved attempt and return null.</summary>
    private ResolvedSecondary? LogSecondaryFallback(ModelInfo primaryModel)
    {
        CompactionModelResolverLog.SecondaryModelUnresolved(logger, _secondaryRef, primaryModel.Id);
        return null;
    }
}

/// <summary>
///     SG2: BCL <c>[LoggerMessage]</c> delegates for
///     <see cref="CompactionModelResolver" />. Templates, levels, event ids and
///     operands are 1-to-1 with the former <see cref="CompactionService" /> calls;
///     the resolver shares the compaction logger so the category is unchanged.
/// </summary>
internal static partial class CompactionModelResolverLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Secondary compaction model '{Secondary}' could not be resolved; falling back to primary model '{Primary}'")]
    public static partial void SecondaryModelUnresolved(ILogger logger, ModelRef? secondary, string primary);

    [LoggerMessage(EventId = 7, Level = LogLevel.Warning, Message = "Configured secondary compaction model '{Secondary}' is invalid ({Error}); fallback summarization stays on the primary model")]
    public static partial void SecondaryModelInvalid(ILogger logger, string secondary, string error);

}
