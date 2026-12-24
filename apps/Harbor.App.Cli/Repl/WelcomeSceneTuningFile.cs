using System.Text.Json;
using Harbor.Tui.CellForge.Raster.Welcome;
using Harbor.Tui.CellForge.Welcome;

namespace Harbor.App.Cli.Repl;

/// <summary>
///     Loads optional <c>~/.harbor/welcome-scenes.json</c> (or the path in
///     <c>HARBOR_WELCOME_SCENES</c>) in the composition root and feeds the
///     presentation registry. Missing/invalid files keep compiled defaults.
/// </summary>
internal static class WelcomeSceneTuningFile
{
    public static IReadOnlyDictionary<WelcomeSceneId, WelcomeSceneTuning> Load()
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
                float motion = float.TryParse(ReadString(entry, "motionScale"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float m)
                    ? Math.Clamp(m, 0.05f, 8f)
                    : 1f;
                float brightness = WelcomeSceneTunings.ParseFloat(ReadString(entry, "brightness"), 1f, 0.1f, 2f);
                float contrast = WelcomeSceneTunings.ParseFloat(ReadString(entry, "contrast"), 1f, 0.1f, 2f);
                float tintStrength = WelcomeSceneTunings.ParseFloat(ReadString(entry, "tintStrength"), 0f, 0f, 1f);
                uint tint = WelcomeSceneTunings.ParseHex(ReadString(entry, "tint"), 0xFFFFFFu);
                result[id] = new WelcomeSceneTuning(motion, brightness, contrast, tintStrength, tint);
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return result;
        }

        return result;
    }

    private static string? ReadString(JsonElement entry, string name)
    {
        if (!entry.TryGetProperty(name, out JsonElement value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            _ => null,
        };
    }
}
