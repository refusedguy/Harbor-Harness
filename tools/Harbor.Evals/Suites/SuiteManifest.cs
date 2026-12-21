namespace Harbor.Evals.Suites;

/// <summary>Versioned suite manifest: logical task membership without moving directories.</summary>
internal sealed class SuiteManifest
{
    public int SchemaVersion { get; set; }
    public string Id { get; set; } = string.Empty;
    public int Version { get; set; }
    public string[] Labels { get; set; } = [];
    public string? Description { get; set; }
    public string[] Tasks { get; set; } = [];
}
