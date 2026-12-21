using System.Text.Json;

namespace Harbor.Evals.Telemetry;

internal static class TraceJson
{
    public static string[] FindTraceFiles(string attemptRoot)
    {
        string tracesDir = Path.Combine(attemptRoot, "home", ".harbor", "traces");
        if (!Directory.Exists(tracesDir))
        {
            string direct = Path.Combine(attemptRoot, "traces");
            if (!Directory.Exists(direct))
                return [];
            tracesDir = direct;
        }

        return Directory.EnumerateFiles(tracesDir, "*.jsonl", SearchOption.TopDirectoryOnly)
            .OrderBy(f => f, StringComparer.Ordinal)
            .ToArray();
    }

    public static string? GetString(JsonElement root, string name) =>
        root.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    public static long? GetLong(JsonElement root, string name) =>
        root.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number
        && value.TryGetInt64(out long parsed)
            ? parsed
            : null;

    public static int? GetInt(JsonElement root, string name) =>
        root.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number
        && value.TryGetInt32(out int parsed)
            ? parsed
            : null;

    public static double? GetDouble(JsonElement root, string name) =>
        root.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number
        && value.TryGetDouble(out double parsed)
            ? parsed
            : null;

    public static decimal? GetDecimal(JsonElement root, string name) =>
        root.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number
        && value.TryGetDecimal(out decimal parsed)
            ? parsed
            : null;

    public static bool HasNumber(JsonElement root, string name) =>
        root.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number;
}
