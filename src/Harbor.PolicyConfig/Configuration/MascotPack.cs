using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Harbor.Abstractions.Filesystem;

namespace Harbor.Application.Configuration;

/// <summary>Hard bounds enforced before a mascot pack is baked into frames.</summary>
public static class MascotPackLimits
{
    /// <summary>Maximum size of one pack JSON file in bytes.</summary>
    public const int MaxFileBytes = 128 * 1024;

    /// <summary>Maximum frames per animated state.</summary>
    public const int MaxFramesPerState = 32;

    /// <summary>Maximum frames across every state in one pack.</summary>
    public const int MaxTotalFrames = 192;

    /// <summary>Maximum rows per frame.</summary>
    public const int MaxRowsPerFrame = 16;

    /// <summary>Maximum columns (UTF-16 chars) per frame row.</summary>
    public const int MaxColumnsPerFrame = 40;

    /// <summary>Maximum characters in a pack name.</summary>
    public const int MaxNameLength = 64;

    /// <summary>Maximum characters in one footer glyph.</summary>
    public const int MaxFooterGlyphLength = 16;

    /// <summary>Maximum footer glyph variants.</summary>
    public const int MaxFooterGlyphs = 4;

    /// <summary>Maximum characters in one quip phrase.</summary>
    public const int MaxQuipLength = 140;

    /// <summary>Maximum phrases per locale/event bucket.</summary>
    public const int MaxQuipsPerEvent = 16;

    /// <summary>Maximum locales declared by one pack.</summary>
    public const int MaxLocales = 16;

    /// <summary>Maximum events declared by one locale.</summary>
    public const int MaxEventsPerLocale = 32;

    /// <summary>Maximum color overrides per frame.</summary>
    public const int MaxColorsPerFrame = 16;

    /// <summary>Minimum animation frame rate.</summary>
    public const int MinFps = 1;

    /// <summary>Maximum animation frame rate.</summary>
    public const int MaxFps = 30;
}

/// <summary>Wire shape of one custom mascot pack file under <c>~/.harbor/mascots/*.json</c>.</summary>
public sealed class MascotPackDto
{
    /// <summary>Schema version; only version 1 is accepted.</summary>
    [JsonPropertyName("schemaVersion")] public int? SchemaVersion { get; set; }

    /// <summary>Human-readable display name.</summary>
    [JsonPropertyName("name")] public string? Name { get; set; }

    /// <summary>Compact footer glyphs (8x1 fallback).</summary>
    [JsonPropertyName("footerGlyphs")] public List<string>? FooterGlyphs { get; set; }

    /// <summary>Built-in preset id: <c>seal</c>, <c>portopus</c> or <c>beacon</c>.</summary>
    [JsonPropertyName("preset")] public string? Preset { get; set; }

    /// <summary>Palette overrides (<c>primary</c>, <c>accent</c>, <c>body</c>) as <c>#RRGGBB</c>.</summary>
    [JsonPropertyName("palette")] public Dictionary<string, string>? Palette { get; set; }

    /// <summary>Light direction and intensity override.</summary>
    [JsonPropertyName("light")] public MascotPackLightDto? Light { get; set; }

    /// <summary>Per-state custom frame animations.</summary>
    [JsonPropertyName("states")] public Dictionary<string, MascotPackStateDto>? States { get; set; }

    /// <summary>Locale-keyed quip phrases: locale → event → phrases.</summary>
    [JsonPropertyName("quips")] public Dictionary<string, Dictionary<string, List<string>>>? Quips { get; set; }
}

/// <summary>Wire shape of the optional light override.</summary>
public sealed class MascotPackLightDto
{
    /// <summary>Light direction (<c>top-left</c>, <c>top</c>, <c>top-right</c>, <c>left</c>, <c>right</c>, <c>none</c>).</summary>
    [JsonPropertyName("direction")] public string? Direction { get; set; }

    /// <summary>Light intensity in [0, 1].</summary>
    [JsonPropertyName("intensity")] public double? Intensity { get; set; }
}

/// <summary>Wire shape of one animated state.</summary>
public sealed class MascotPackStateDto
{
    /// <summary>Frames per second for this state.</summary>
    [JsonPropertyName("fps")] public int? Fps { get; set; }

    /// <summary>Ordered animation frames.</summary>
    [JsonPropertyName("frames")] public List<MascotPackFrameDto>? Frames { get; set; }
}

/// <summary>Wire shape of one frame.</summary>
public sealed class MascotPackFrameDto
{
    /// <summary>Frame rows of text/half-block glyphs.</summary>
    [JsonPropertyName("lines")] public List<string>? Lines { get; set; }

    /// <summary>Optional per-rune foreground color map (rune text → <c>#RRGGBB</c>).</summary>
    [JsonPropertyName("colors")] public Dictionary<string, string>? Colors { get; set; }
}

/// <summary>Validated palette override; empty string means "preset/default".</summary>
public sealed record MascotPaletteConfig(string Primary, string Accent, string Body)
{
    /// <summary>No palette overrides.</summary>
    public static MascotPaletteConfig Empty => new(string.Empty, string.Empty, string.Empty);
}

/// <summary>Validated light override; null members mean "preset/default".</summary>
public sealed record MascotLightConfig(string? Direction, double? Intensity)
{
    /// <summary>No light overrides.</summary>
    public static MascotLightConfig Empty => new(null, null);
}

/// <summary>One validated animation frame.</summary>
public sealed record MascotFrameConfig(
    IReadOnlyList<string> Lines,
    IReadOnlyDictionary<string, string> Colors);

/// <summary>One validated animated state.</summary>
public sealed record MascotAnimationConfig(int Fps, IReadOnlyList<MascotFrameConfig> Frames);

/// <summary>Validated, bounded mascot pack ready to be baked by the presentation layer.</summary>
public sealed record MascotPackConfig(
    string Id,
    string Name,
    IReadOnlyList<string> FooterGlyphs,
    string Preset,
    MascotPaletteConfig Palette,
    MascotLightConfig Light,
    IReadOnlyDictionary<string, MascotAnimationConfig> States,
    IReadOnlyDictionary<string, IReadOnlyDictionary<string, IReadOnlyList<string>>> Quips);

/// <summary>Outcome of loading a directory of packs: valid packs plus per-file errors.</summary>
public sealed record MascotPackCatalog(
    IReadOnlyList<MascotPackConfig> Packs,
    IReadOnlyList<string> Errors)
{
    /// <summary>Empty catalog.</summary>
    public static MascotPackCatalog Empty => new(Array.Empty<MascotPackConfig>(), Array.Empty<string>());
}

/// <summary>AOT-safe source-generated serializer context for mascot packs.</summary>
[JsonSourceGenerationOptions(
    PropertyNameCaseInsensitive = false,
    ReadCommentHandling = JsonCommentHandling.Disallow,
    AllowTrailingCommas = false,
    MaxDepth = 16,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(MascotPackDto))]
[JsonSerializable(typeof(MascotPackLightDto))]
[JsonSerializable(typeof(MascotPackStateDto))]
[JsonSerializable(typeof(MascotPackFrameDto))]
internal sealed partial class MascotPackJsonContext : JsonSerializerContext
{
}

/// <summary>
/// Parses and validates custom mascot packs. All limits are checked before
/// the presentation layer bakes frames, so a hostile file cannot allocate
/// unbounded frame arrays.
/// </summary>
public static class MascotPackParser
{
    private static readonly string[] KnownStates =
    [
        "idle", "thinking", "working", "approval", "subagents",
        "reconnecting", "error", "sleep", "boop",
    ];

    private static readonly string[] KnownQuipEvents =
    [
        "welcome", "idle", "thinking", "working", "approval", "permission",
        "subagents", "reconnecting", "restored", "error", "sleep", "boop",
        "cache", "longwait", "context", "undo", "abort", "night",
    ];

    private static readonly string[] KnownPresets = ["seal", "portopus", "beacon"];
    private static readonly string[] KnownPaletteKeys = ["primary", "accent", "body"];
    private static readonly string[] KnownLightDirections = ["top-left", "top", "top-right", "left", "right", "none"];

    /// <summary>Parses one pack JSON text with an explicit pack id.</summary>
    public static Result<MascotPackConfig> Parse(string json, string id = "custom")
    {
        if (json is null)
        {
            return Result.Failure<MascotPackConfig>("mascot pack is empty");
        }

        if (Encoding.UTF8.GetByteCount(json) > MascotPackLimits.MaxFileBytes)
        {
            return Result.Failure<MascotPackConfig>(
                $"mascot pack exceeds {MascotPackLimits.MaxFileBytes} bytes");
        }

        if (string.IsNullOrWhiteSpace(json))
        {
            return Result.Failure<MascotPackConfig>("mascot pack is empty");
        }

        MascotPackDto? dto;
        try
        {
            dto = JsonSerializer.Deserialize(json, MascotPackJsonContext.Default.MascotPackDto);
        }
        catch (JsonException ex)
        {
            return Result.Failure<MascotPackConfig>("invalid mascot pack JSON: " + ex.Message);
        }

        if (dto is null)
        {
            return Result.Failure<MascotPackConfig>("mascot pack JSON is null");
        }

        return Validate(dto, id);
    }

    private static Result<MascotPackConfig> Validate(MascotPackDto dto, string id)
    {
        var errors = new List<string>();
        if (dto.SchemaVersion is { } version && version != 1)
        {
            errors.Add("schemaVersion must be 1");
        }

        string name = (dto.Name ?? string.Empty).Trim();
        if (name.Length == 0) errors.Add("name must not be empty");
        if (name.Length > MascotPackLimits.MaxNameLength)
            errors.Add($"name exceeds {MascotPackLimits.MaxNameLength} characters");
        if (ContainsControlCharacter(name)) errors.Add("name contains control characters");

        var footerGlyphs = new List<string>();
        if (dto.FooterGlyphs is { } glyphs)
        {
            if (glyphs.Count > MascotPackLimits.MaxFooterGlyphs)
                errors.Add($"footerGlyphs exceeds {MascotPackLimits.MaxFooterGlyphs} entries");
            foreach (string raw in glyphs)
            {
                string glyph = (raw ?? string.Empty).Trim();
                if (glyph.Length == 0)
                {
                    errors.Add("footerGlyphs must not contain empty entries");
                    continue;
                }
                if (glyph.Length > MascotPackLimits.MaxFooterGlyphLength)
                    errors.Add($"footerGlyph exceeds {MascotPackLimits.MaxFooterGlyphLength} characters");
                if (ContainsControlCharacter(glyph)) errors.Add("footerGlyph contains control characters");
                footerGlyphs.Add(glyph);
            }
        }

        string preset = (dto.Preset ?? string.Empty).Trim().ToLowerInvariant();
        if (preset.Length > 0 && !Contains(KnownPresets, preset))
            errors.Add($"unknown preset '{dto.Preset}'");

        MascotPaletteConfig palette = ReadPalette(dto.Palette, errors);
        MascotLightConfig light = ReadLight(dto.Light, errors);

        var states = new Dictionary<string, MascotAnimationConfig>(StringComparer.Ordinal);
        int totalFrames = 0;
        if (dto.States is { } stateMap)
        {
            if (stateMap.Count > KnownStates.Length)
                errors.Add("states contains too many entries");
            foreach (var (stateNameRaw, stateDto) in stateMap)
            {
                string stateName = stateNameRaw.Trim().ToLowerInvariant();
                if (!Contains(KnownStates, stateName))
                {
                    errors.Add($"unknown state '{stateNameRaw}'");
                    continue;
                }

                if (stateDto is null)
                {
                    errors.Add($"state '{stateName}' must not be null");
                    continue;
                }

                int fps = stateDto.Fps ?? 6;
                if (fps < MascotPackLimits.MinFps || fps > MascotPackLimits.MaxFps)
                    errors.Add($"state '{stateName}' fps must be between {MascotPackLimits.MinFps} and {MascotPackLimits.MaxFps}");

                if (stateDto.Frames is not { Count: > 0 } frames)
                {
                    errors.Add($"state '{stateName}' must contain at least one frame");
                    continue;
                }

                if (frames.Count > MascotPackLimits.MaxFramesPerState)
                    errors.Add($"state '{stateName}' exceeds {MascotPackLimits.MaxFramesPerState} frames");
                totalFrames += frames.Count;

                var bakedFrames = new List<MascotFrameConfig>(Math.Min(frames.Count, MascotPackLimits.MaxFramesPerState));
                for (int i = 0; i < frames.Count && i < MascotPackLimits.MaxFramesPerState; i++)
                {
                    MascotPackFrameDto? frame = frames[i];
                    if (frame is null)
                    {
                        errors.Add($"state '{stateName}' frame {i} must not be null");
                        continue;
                    }

                    if (frame.Lines is not { Count: > 0 } lines)
                    {
                        errors.Add($"state '{stateName}' frame {i} must contain at least one line");
                        continue;
                    }

                    if (lines.Count > MascotPackLimits.MaxRowsPerFrame)
                        errors.Add($"state '{stateName}' frame {i} exceeds {MascotPackLimits.MaxRowsPerFrame} rows");

                    var bakedLines = new List<string>(Math.Min(lines.Count, MascotPackLimits.MaxRowsPerFrame));
                    for (int row = 0; row < lines.Count && row < MascotPackLimits.MaxRowsPerFrame; row++)
                    {
                        string line = lines[row] ?? string.Empty;
                        if (line.Length > MascotPackLimits.MaxColumnsPerFrame)
                            errors.Add($"state '{stateName}' frame {i} row {row} exceeds {MascotPackLimits.MaxColumnsPerFrame} columns");
                        if (ContainsControlCharacter(line))
                            errors.Add($"state '{stateName}' frame {i} row {row} contains control characters");
                        bakedLines.Add(line);
                    }

                    var colors = new Dictionary<string, string>(StringComparer.Ordinal);
                    if (frame.Colors is { } colorMap)
                    {
                        if (colorMap.Count > MascotPackLimits.MaxColorsPerFrame)
                            errors.Add($"state '{stateName}' frame {i} exceeds {MascotPackLimits.MaxColorsPerFrame} colors");
                        foreach (var (token, color) in colorMap)
                        {
                            string key = token ?? string.Empty;
                            if (key.Length is < 1 or > 2)
                            {
                                errors.Add($"state '{stateName}' frame {i} color token must be 1-2 characters");
                                continue;
                            }
                            if (!TryNormalizeHex(color, out string normalized))
                            {
                                errors.Add($"state '{stateName}' frame {i} color '{color}' must be #RRGGBB");
                                continue;
                            }
                            colors[key] = normalized;
                        }
                    }

                    bakedFrames.Add(new MascotFrameConfig(bakedLines, colors));
                }

                if (bakedFrames.Count > 0)
                    states[stateName] = new MascotAnimationConfig(fps, bakedFrames);
            }
        }

        if (totalFrames > MascotPackLimits.MaxTotalFrames)
            errors.Add($"pack exceeds {MascotPackLimits.MaxTotalFrames} total frames");

        if (preset.Length == 0 && states.Count == 0)
            errors.Add("pack must declare a preset or at least one custom state");

        var quips = ReadQuips(dto.Quips, errors);

        if (errors.Count > 0)
        {
            return Result.Failure<MascotPackConfig>(string.Join("; ", errors));
        }

        return Result.Success(new MascotPackConfig(
            string.IsNullOrWhiteSpace(id) ? "custom" : id.Trim(),
            name,
            footerGlyphs,
            preset,
            palette,
            light,
            states,
            quips));
    }

    private static MascotPaletteConfig ReadPalette(Dictionary<string, string>? raw, List<string> errors)
    {
        if (raw is null || raw.Count == 0)
            return MascotPaletteConfig.Empty;

        string primary = string.Empty;
        string accent = string.Empty;
        string body = string.Empty;
        foreach (var (keyRaw, value) in raw)
        {
            string key = keyRaw.Trim().ToLowerInvariant();
            if (!Contains(KnownPaletteKeys, key))
            {
                errors.Add($"unknown palette key '{keyRaw}'");
                continue;
            }
            if (!TryNormalizeHex(value, out string normalized))
            {
                errors.Add($"palette '{key}' must be #RRGGBB");
                continue;
            }

            if (key == "primary") primary = normalized;
            else if (key == "accent") accent = normalized;
            else body = normalized;
        }

        return new MascotPaletteConfig(primary, accent, body);
    }

    private static MascotLightConfig ReadLight(MascotPackLightDto? raw, List<string> errors)
    {
        if (raw is null)
            return MascotLightConfig.Empty;

        string? direction = raw.Direction?.Trim().ToLowerInvariant();
        if (!string.IsNullOrEmpty(direction) && !Contains(KnownLightDirections, direction))
            errors.Add($"unknown light direction '{raw.Direction}'");

        double? intensity = raw.Intensity;
        if (intensity is { } value && (double.IsNaN(value) || value < 0 || value > 1))
            errors.Add("light intensity must be between 0 and 1");

        return new MascotLightConfig(string.IsNullOrEmpty(direction) ? null : direction, intensity);
    }

    private static Dictionary<string, IReadOnlyDictionary<string, IReadOnlyList<string>>> ReadQuips(
        Dictionary<string, Dictionary<string, List<string>>>? raw,
        List<string> errors)
    {
        var result = new Dictionary<string, IReadOnlyDictionary<string, IReadOnlyList<string>>>(StringComparer.OrdinalIgnoreCase);
        if (raw is null || raw.Count == 0)
            return result;

        if (raw.Count > MascotPackLimits.MaxLocales)
            errors.Add($"quips exceeds {MascotPackLimits.MaxLocales} locales");

        int totalChars = 0;
        foreach (var (localeRaw, eventsRaw) in raw)
        {
            string locale = localeRaw.Trim().ToLowerInvariant();
            if (!IsValidLocale(locale))
            {
                errors.Add($"invalid quip locale '{localeRaw}'");
                continue;
            }

            if (eventsRaw is null)
            {
                errors.Add($"quips locale '{locale}' must not be null");
                continue;
            }

            if (eventsRaw.Count > MascotPackLimits.MaxEventsPerLocale)
                errors.Add($"quips locale '{locale}' exceeds {MascotPackLimits.MaxEventsPerLocale} events");

            var events = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
            foreach (var (eventRaw, phrasesRaw) in eventsRaw)
            {
                string eventKey = eventRaw.Trim().ToLowerInvariant();
                if (!Contains(KnownQuipEvents, eventKey))
                {
                    errors.Add($"unknown quip event '{eventRaw}' in locale '{locale}'");
                    continue;
                }

                if (phrasesRaw is null)
                {
                    errors.Add($"quips '{locale}.{eventKey}' must not be null");
                    continue;
                }

                if (phrasesRaw.Count > MascotPackLimits.MaxQuipsPerEvent)
                    errors.Add($"quips '{locale}.{eventKey}' exceeds {MascotPackLimits.MaxQuipsPerEvent} phrases");

                var phrases = new List<string>(Math.Min(phrasesRaw.Count, MascotPackLimits.MaxQuipsPerEvent));
                foreach (string phraseRaw in phrasesRaw)
                {
                    string phrase = (phraseRaw ?? string.Empty).Trim();
                    if (phrase.Length == 0)
                    {
                        errors.Add($"quips '{locale}.{eventKey}' contains an empty phrase");
                        continue;
                    }
                    if (phrase.Length > MascotPackLimits.MaxQuipLength)
                        errors.Add($"quips '{locale}.{eventKey}' phrase exceeds {MascotPackLimits.MaxQuipLength} characters");
                    if (CountNewlines(phrase) > 1)
                        errors.Add($"quips '{locale}.{eventKey}' phrase must fit 1-2 lines");
                    if (ContainsControlCharacter(phrase.Replace("\r", string.Empty, StringComparison.Ordinal).Replace("\n", string.Empty, StringComparison.Ordinal)))
                        errors.Add($"quips '{locale}.{eventKey}' phrase contains control characters");
                    totalChars += phrase.Length;
                    phrases.Add(phrase);
                }

                if (phrases.Count > 0)
                    events[eventKey] = phrases;
            }

            result[locale] = events;
        }

        if (totalChars > 32_768)
            errors.Add("quips exceed 32768 total characters");

        return result;
    }

    private static bool IsValidLocale(string locale)
    {
        if (locale.Length is < 2 or > 12)
            return false;
        int dash = locale.IndexOf('-', StringComparison.Ordinal);
        if (dash < 0)
            return IsAsciiAlphanumeric(locale.AsSpan(), minLetters: 2, maxLength: 3);

        ReadOnlySpan<char> language = locale.AsSpan(0, dash);
        ReadOnlySpan<char> region = locale.AsSpan(dash + 1);
        return IsAsciiAlphanumeric(language, minLetters: 2, maxLength: 3)
            && IsAsciiAlphanumeric(region, minLetters: 2, maxLength: 8);
    }

    private static bool IsAsciiAlphanumeric(ReadOnlySpan<char> span, int minLetters, int maxLength)
    {
        if (span.Length < minLetters || span.Length > maxLength)
            return false;
        foreach (char c in span)
        {
            bool letter = c is >= 'a' and <= 'z';
            bool digit = c is >= '0' and <= '9';
            if (!letter && !digit)
                return false;
        }
        return true;
    }

    private static int CountNewlines(string text)
    {
        int count = 0;
        foreach (char c in text)
        {
            if (c == '\n') count++;
        }
        return count;
    }

    private static bool ContainsControlCharacter(string text)
    {
        foreach (char c in text)
        {
            if (c < ' ' || c == '\u007f')
                return true;
        }
        return false;
    }

    private static bool Contains(string[] values, string candidate)
    {
        for (int i = 0; i < values.Length; i++)
        {
            if (string.Equals(values[i], candidate, StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private static bool TryNormalizeHex(string? raw, out string normalized)
    {
        normalized = string.Empty;
        string value = (raw ?? string.Empty).Trim();
        if (value.Length != 7 || value[0] != '#')
            return false;
        for (int i = 1; i < value.Length; i++)
        {
            if (!Uri.IsHexDigit(value[i]))
                return false;
        }
        normalized = value.ToUpperInvariant();
        return true;
    }
}

/// <summary>Loads custom mascot packs from <c>~/.harbor/mascots/*.json</c>.</summary>
public static class MascotPackLoader
{
    /// <summary>Default pack directory under the Harbor home.</summary>
    public static string DefaultDirectory => Path.Combine(HarborPaths.GetHarborHome(), "mascots");

    /// <summary>Reads and validates one pack file, refusing oversized files before reading.</summary>
    public static Result<MascotPackConfig> LoadFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return Result.Failure<MascotPackConfig>("mascot pack path is empty");

        try
        {
            var info = new FileInfo(path);
            if (!info.Exists)
                return Result.Failure<MascotPackConfig>($"mascot pack not found: {path}");
            if (info.Length > MascotPackLimits.MaxFileBytes)
                return Result.Failure<MascotPackConfig>(
                    $"mascot pack '{Path.GetFileName(path)}' exceeds {MascotPackLimits.MaxFileBytes} bytes");
            string json = File.ReadAllText(path, Encoding.UTF8);
            string id = Path.GetFileNameWithoutExtension(path);
            return MascotPackParser.Parse(json, id);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return Result.Failure<MascotPackConfig>($"mascot pack read failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Loads every valid pack in <paramref name="directory"/> (default
    /// <see cref="DefaultDirectory"/>). Invalid files are reported in
    /// <see cref="MascotPackCatalog.Errors"/> without hiding valid siblings.
    /// </summary>
    public static Result<MascotPackCatalog> LoadDirectory(string? directory = null)
    {
        string dir = string.IsNullOrWhiteSpace(directory) ? DefaultDirectory : directory;
        try
        {
            if (!Directory.Exists(dir))
                return Result.Success(MascotPackCatalog.Empty);

            string[] files = Directory.GetFiles(dir, "*.json", SearchOption.TopDirectoryOnly);
            Array.Sort(files, StringComparer.Ordinal);
            var packs = new List<MascotPackConfig>();
            var errors = new List<string>();
            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string file in files)
            {
                if (new FileInfo(file).Length > MascotPackLimits.MaxFileBytes)
                {
                    errors.Add($"{Path.GetFileName(file)}: exceeds {MascotPackLimits.MaxFileBytes} bytes");
                    continue;
                }

                Result<MascotPackConfig> parsed = LoadFile(file);
                if (parsed.IsFailure)
                {
                    errors.Add($"{Path.GetFileName(file)}: {parsed.Error}");
                    continue;
                }

                MascotPackConfig pack = parsed.IsSuccess
                    ? parsed.Value
                    : new MascotPackConfig(
                        string.Empty, string.Empty, Array.Empty<string>(), string.Empty,
                        MascotPaletteConfig.Empty, MascotLightConfig.Empty,
                        new Dictionary<string, MascotAnimationConfig>(),
                        new Dictionary<string, IReadOnlyDictionary<string, IReadOnlyList<string>>>());
                if (pack.Id.Length == 0)
                {
                    continue;
                }

                if (!seenIds.Add(pack.Id))
                {
                    errors.Add($"{Path.GetFileName(file)}: duplicate pack id '{pack.Id}'");
                    continue;
                }
                packs.Add(pack);
            }

            return Result.Success(new MascotPackCatalog(packs, errors));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return Result.Failure<MascotPackCatalog>($"mascot pack directory read failed: {ex.Message}");
        }
    }
}
