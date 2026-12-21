namespace Harbor.Evals.Telemetry;

internal sealed record CostResult(
    decimal? Total,
    decimal? InputUncached,
    decimal? InputCacheRead,
    decimal? InputCacheWrite,
    decimal? Output,
    string Source);

/// <summary>
///     Cost calculation with decimal arithmetic. Unknown rates or missing usage
///     stay unknown (null); they are never replaced by a zero.
/// </summary>
internal static class CostCalculator
{
    public const string CatalogEstimate = "catalog_estimate";
    public const string ProviderReported = "provider_reported";
    public const string Unknown = "unknown";

    public static CostResult FromProvider(decimal? reportedTotal) => reportedTotal is null
        ? new CostResult(null, null, null, null, null, Unknown)
        : new CostResult(reportedTotal, null, null, null, null, ProviderReported);

    public static CostResult Estimate(UsageTokens tokens, PricingSnapshot snapshot, bool usageComplete)
    {
        if (!usageComplete)
            return new CostResult(null, null, null, null, null, Unknown);
        if (snapshot.RatesPerToken is null || snapshot.RatesPerToken.Count == 0)
            return new CostResult(null, null, null, null, null, Unknown);

        decimal? uncached = PricedCategory(tokens.InputUncached, "input_uncached", snapshot);
        decimal? cacheRead = PricedCategory(tokens.InputCacheRead, "input_cache_read", snapshot);
        decimal? cacheWrite = PricedCategory(tokens.InputCacheWrite, "input_cache_write", snapshot);
        decimal? output = PricedCategory(tokens.Output, "output", snapshot);
        if (uncached is null || cacheRead is null || cacheWrite is null || output is null)
            return new CostResult(null, null, null, null, null, Unknown);

        decimal total = uncached.Value + cacheRead.Value + cacheWrite.Value + output.Value;
        return new CostResult(total, uncached, cacheRead, cacheWrite, output, CatalogEstimate);
    }

    private static decimal? PricedCategory(long? tokenCount, string rateKey, PricingSnapshot snapshot)
    {
        if (tokenCount is null)
            return null;
        if (tokenCount.Value == 0)
            return 0m;
        if (!PricingSnapshotStore.TryGetRate(snapshot, rateKey, out decimal rate))
            return null;
        return tokenCount.Value * rate;
    }
}
