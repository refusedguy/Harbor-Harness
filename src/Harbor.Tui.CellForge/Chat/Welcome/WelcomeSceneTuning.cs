using System.Globalization;
using System.Text.Json;
using Harbor.Tui.CellForge.Raster;
using Harbor.Tui.CellForge.Raster.Welcome;

namespace Harbor.Tui.CellForge.Welcome;

/// <summary>Optional data-file tuning applied to a scene render without recompiling.</summary>
public readonly record struct WelcomeSceneTuning(
    float MotionScale = 1f,
    float Brightness = 1f,
    float Contrast = 1f,
    float TintStrength = 0f,
    uint TintRgb = 0xFFFFFFu)
{
    /// <summary>True when grading differs from identity.</summary>
    public bool HasGrade =>
        Math.Abs(Brightness - 1f) > 0.0001f
        || Math.Abs(Contrast - 1f) > 0.0001f
        || (TintStrength > 0.0001f && TintRgb != 0xFFFFFFu);
}

/// <summary>
///     Lightweight runtime overrides for welcome scenes. An optional JSON file
///     at <c>~/.harbor/welcome-scenes.json</c> (or the path in
///     <c>HARBOR_WELCOME_SCENES</c>) can change animation speed and a simple
///     color grade per scene; geometry stays in the procedural scene painters.
///     The file is read once per process, so edit + relaunch tests changes
///     without a rebuild.
/// </summary>
public static class WelcomeSceneTunings
{
    private static readonly IReadOnlyDictionary<WelcomeSceneId, WelcomeSceneTuning> Overrides = Load();

    /// <summary>Returns overrides for <paramref name="id"/> or identity defaults.</summary>
    public static WelcomeSceneTuning For(WelcomeSceneId id) =>
        Overrides.TryGetValue(id, out WelcomeSceneTuning tuning) ? tuning : default;

    private static IReadOnlyDictionary<WelcomeSceneId, WelcomeSceneTuning> Load()
    {
        var result = new Dictionary<WelcomeSceneId, WelcomeSceneTuning>();
        string path = Environment.GetEnvironmentVariable("HARBOR_WELCOME_SCENES") is { Length: > 0 } env
            ? env
            : Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".harbor",
                "welcome-scenes.json");
        try
        {
            if (!File.Exists(path))
            {
                return result;
            }

            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path));
            JsonElement root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("scenes", out JsonElement wrapped)
                && wrapped.ValueKind == JsonValueKind.Object)
            {
                root = wrapped;
            }

            if (root.ValueKind != JsonValueKind.Object)
            {
                return result;
            }

            foreach (JsonProperty prop in root.EnumerateObject())
            {
                if (!WelcomeSceneCatalog.TryParse(prop.Name, out WelcomeSceneId id)
                    || prop.Value.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                JsonElement entry = prop.Value;
                float motion = ReadFloat(entry, "motionScale", 1f, 0.05f, 8f);
                float brightness = ReadFloat(entry, "brightness", 1f, 0.1f, 2f);
                float contrast = ReadFloat(entry, "contrast", 1f, 0.1f, 2f);
                float tintStrength = ReadFloat(entry, "tintStrength", 0f, 0f, 1f);
                uint tint = ReadHex(entry, "tint", 0xFFFFFFu);
                result[id] = new WelcomeSceneTuning(motion, brightness, contrast, tintStrength, tint);
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return result;
        }

        return result;
    }

    private static float ReadFloat(JsonElement entry, string name, float fallback, float min, float max)
    {
        if (!entry.TryGetProperty(name, out JsonElement value))
        {
            return fallback;
        }

        float parsed;
        if (value.ValueKind == JsonValueKind.Number)
        {
            parsed = value.GetSingle();
        }
        else if (value.ValueKind == JsonValueKind.String
            && float.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out float text))
        {
            parsed = text;
        }
        else
        {
            return fallback;
        }

        return float.IsFinite(parsed) ? Math.Clamp(parsed, min, max) : fallback;
    }

    private static uint ReadHex(JsonElement entry, string name, uint fallback)
    {
        if (!entry.TryGetProperty(name, out JsonElement value) || value.ValueKind != JsonValueKind.String)
        {
            return fallback;
        }

        string raw = (value.GetString() ?? string.Empty).Trim();
        if (raw.StartsWith('#'))
        {
            raw = raw[1..];
        }

        return raw.Length == 6 && int.TryParse(raw, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int rgb)
            ? (uint)rgb & 0xFFFFFFu
            : fallback;
    }
}
