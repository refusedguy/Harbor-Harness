using System.Text.Json;
using CSharpFunctionalExtensions;

namespace Harbor.Evals.Telemetry;

internal static class PricingSnapshotStore
{
    public const string SnapshotFileName = "pricing-snapshot.json";
    public const string CatalogRelativePath = "evals/pricing/catalog.json";

    public static Result<PricingCatalog> LoadCatalog(string repoRoot)
    {
        try
        {
            string path = Path.Combine(repoRoot, "evals", "pricing", "catalog.json");
            if (!File.Exists(path))
                return Result.Failure<PricingCatalog>($"Pricing catalog not found: {CatalogRelativePath}.");
            PricingCatalog? catalog = JsonSerializer.Deserialize(
                File.ReadAllText(path), ArtifactJsonContext.Default.PricingCatalog);
            if (catalog is null || catalog.SchemaVersion != 1)
                return Result.Failure<PricingCatalog>("Pricing catalog is invalid or has an unsupported schema.");
            catalog.Models ??= new Dictionary<string, SortedDictionary<string, decimal>>(StringComparer.Ordinal);
            return Result.Success(catalog);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return Result.Failure<PricingCatalog>($"Cannot read pricing catalog: {ex.Message}");
        }
    }

    public static PricingSnapshot FromCatalog(string repoRoot, string model)
    {
        Result<PricingCatalog> catalog = LoadCatalog(repoRoot);
        if (catalog.IsFailure)
            return Unknown(model);
        return FromCatalog(catalog.Value, model);
    }

    public static PricingSnapshot FromCatalog(PricingCatalog catalog, string model)
    {
        if (catalog.Models.TryGetValue(model, out SortedDictionary<string, decimal>? rates) && rates is not null)
        {
            var sorted = new SortedDictionary<string, decimal>(rates, StringComparer.Ordinal);
            return new PricingSnapshot
            {
                SchemaVersion = 1,
                Currency = string.IsNullOrWhiteSpace(catalog.Currency) ? "USD" : catalog.Currency,
                Model = model,
                Source = string.IsNullOrWhiteSpace(catalog.Source) ? "evals_pricing_catalog" : catalog.Source,
                RatesPerToken = sorted,
            };
        }

        return Unknown(model);
    }

    public static PricingSnapshot Unknown(string model) => new()
    {
        SchemaVersion = 1,
        Currency = "USD",
        Model = model,
        Source = "unknown",
        RatesPerToken = null,
    };

    public static Result<PricingSnapshot> LoadBatch(string batchDir)
    {
        string path = Path.Combine(batchDir, SnapshotFileName);
        if (!File.Exists(path))
            return Result.Failure<PricingSnapshot>($"Missing {SnapshotFileName} in {batchDir}.");
        try
        {
            PricingSnapshot? snapshot = JsonSerializer.Deserialize(
                File.ReadAllText(path), ArtifactJsonContext.Default.PricingSnapshot);
            if (snapshot is null || snapshot.SchemaVersion != 1)
                return Result.Failure<PricingSnapshot>($"Invalid {SnapshotFileName} in {batchDir}.");
            return Result.Success(snapshot);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return Result.Failure<PricingSnapshot>($"Cannot read {SnapshotFileName}: {ex.Message}");
        }
    }

    public static void WriteBatch(string batchDir, PricingSnapshot snapshot)
    {
        Directory.CreateDirectory(batchDir);
        File.WriteAllText(
            Path.Combine(batchDir, SnapshotFileName),
            JsonSerializer.Serialize(snapshot, ArtifactJsonContext.Default.PricingSnapshot));
    }

    public static PricingSnapshot EnsureBatchSnapshot(string batchDir, string repoRoot, string model)
    {
        Result<PricingSnapshot> existing = LoadBatch(batchDir);
        if (existing.IsSuccess)
            return existing.Value;
        PricingSnapshot snapshot = FromCatalog(repoRoot, model);
        WriteBatch(batchDir, snapshot);
        return snapshot;
    }

    public static bool TryGetRate(PricingSnapshot snapshot, string rateKey, out decimal rate)
    {
        rate = 0m;
        return snapshot.RatesPerToken is not null
            && snapshot.RatesPerToken.TryGetValue(rateKey, out rate)
            && rate >= 0m;
    }
}
