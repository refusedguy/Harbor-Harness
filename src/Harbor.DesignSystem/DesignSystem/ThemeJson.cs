using System.Text.Json;
using System.Text.Json.Serialization;

namespace Harbor.DesignSystem;

/// <summary>
/// Outcome of parsing theme JSON — never throws. Carries the parsed theme on
/// success, the (joined) fatal error on failure, and non-fatal lint warnings
/// in both cases (unknown properties, WCAG contrast concerns).
/// </summary>
public sealed record ThemeParseResult
{
    /// <summary>True when <see cref="Theme" /> is usable.</summary>
    public required bool IsSuccess { get; init; }

    /// <summary>Parsed theme (default when <see cref="IsSuccess" /> is false).</summary>
    public HarborTheme Theme { get; init; } = HarborTheme.HarborDark;

    /// <summary>Primary fatal reason (empty on success).</summary>
    public string Error { get; init; } = string.Empty;

    /// <summary>All fatal problems (parse errors, invalid hex slots).</summary>
    public IReadOnlyList<string> Errors { get; init; } = [];

    /// <summary>Non-fatal lint findings — the theme still loads.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    /// <summary>
    /// Slots bound to <c>$variables</c> (slot → variable name, as written).
    /// Empty when the document references none — it is what lets a watcher
    /// re-resolve variables without re-reading the file.
    /// </summary>
    public IReadOnlyDictionary<string, string> VariableSlots { get; init; } =
        new Dictionary<string, string>();

    /// <summary>Successful outcome.</summary>
    public static ThemeParseResult Ok(
        HarborTheme theme,
        IReadOnlyList<string> warnings,
        IReadOnlyDictionary<string, string>? variableSlots = null) => new()
    {
        IsSuccess = true,
        Theme = theme,
        Warnings = warnings,
        VariableSlots = variableSlots ?? new Dictionary<string, string>(),
    };

    /// <summary>Failed outcome — <paramref name="errors" /> is joined into <see cref="Error" />.</summary>
    public static ThemeParseResult Fail(IReadOnlyList<string> errors, IReadOnlyList<string> warnings) => new()
    {
        IsSuccess = false,
        Error = string.Join("; ", errors),
        Errors = errors,
        Warnings = warnings,
    };
}

/// <summary>
/// JSON shape of a theme file — camelCase, all slots optional.
/// <c>Variables</c> declares the <c>$name</c> table a slot may reference
/// (Textual <c>$primary</c> shape): values are hex-only, flat, no chaining.
/// </summary>
internal sealed record ThemeDto(
    string? Name,
    string? Accent,
    string? Success,
    string? Warning,
    string? Error,
    string? Tool,
    string? System,
    string? User,
    string? Background,
    string? Panel,
    string? Surface,
    string? Surface2,
    string? Border,
    string? Muted,
    string? Text,
    Dictionary<string, string>? Variables);

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true,
    AllowTrailingCommas = true,
    ReadCommentHandling = JsonCommentHandling.Skip,
    WriteIndented = true)]
[JsonSerializable(typeof(ThemeDto))]
internal sealed partial class ThemeJsonContext : JsonSerializerContext;

/// <summary>
/// Canonical theme-JSON codec of the HDS marketplace format: every color slot
/// is optional — omitted slots merge over a fallback theme, so an override
/// file can tweak two accents without redefining the catalog. Hex colors
/// accept <c>#RGB</c> and <c>#RRGGBB</c> (leading <c>#</c> optional). AOT-safe
/// via <see cref="ThemeJsonContext" /> source generation.
///
/// On top of fatal validation (malformed JSON, invalid hex) the parser LINTS:
/// unknown properties and WCAG contrast concerns surface as non-fatal
/// <see cref="ThemeParseResult.Warnings" /> — the theme still loads.
/// </summary>
public static class ThemeJson
{
    private const string FallbackName = "custom";

    /// <summary>Reader options mirror the DTO context: trailing commas + comments tolerated.</summary>
    private static readonly JsonDocumentOptions DocumentOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
    };

    private static readonly (string Key, Func<HarborTheme, RgbColor> Get)[] Slots =
    [
        ("accent", t => t.Accent),
        ("success", t => t.Success),
        ("warning", t => t.Warning),
        ("error", t => t.Error),
        ("tool", t => t.Tool),
        ("system", t => t.System),
        ("user", t => t.User),
        ("background", t => t.Background),
        ("panel", t => t.Panel),
        ("surface", t => t.Surface),
        ("surface2", t => t.Surface2),
        ("border", t => t.Border),
        ("muted", t => t.Muted),
        ("text", t => t.Text),
    ];

    private static readonly HashSet<string> KnownKeys =
    [
        "name",
        "variables",
        .. Slots.Select(s => s.Key),
    ];

    /// <summary>
    /// Parses theme JSON, merging omitted slots over <paramref name="fallback" />.
    /// Never throws — malformed input returns a failed
    /// <see cref="ThemeParseResult" /> carrying the reason.
    /// </summary>
    /// <remarks>
    /// A slot may hold <c>$name</c> instead of hex, resolved against the
    /// document's <c>variables</c> table (case-insensitive, hex-only, flat).
    /// <paramref name="variableOverrides" /> win over the document table, so a
    /// caller holding the last text re-parses with new values and no disk read.
    /// </remarks>
    public static ThemeParseResult Parse(
        string json,
        HarborTheme fallback,
        IReadOnlyDictionary<string, string>? variableOverrides = null)
    {
        ArgumentNullException.ThrowIfNull(fallback);

        IReadOnlyList<string> warnings = [];
        ThemeDto? dto;
        try
        {
            using var doc = JsonDocument.Parse(json, DocumentOptions);
            warnings = LintUnknownKeys(doc.RootElement);
            dto = doc.Deserialize(ThemeJsonContext.Default.ThemeDto);
        }
        catch (Exception ex)
        {
            return ThemeParseResult.Fail(["theme JSON invalid: " + ex.Message], warnings);
        }

        if (dto is null)
        {
            return ThemeParseResult.Fail(["theme JSON empty"], warnings);
        }

        var errors = new List<string>();
        var vars = new Dictionary<string, RgbColor>(StringComparer.OrdinalIgnoreCase);
        void AddVariables(IEnumerable<KeyValuePair<string, string>> table)
        {
            foreach (var (name, value) in table)
            {
                if (string.IsNullOrWhiteSpace(name))
                {
                    errors.Add("invalid variable name: names must be non-empty");
                }
                else if (string.IsNullOrWhiteSpace(value) || !TryParseHex(value, out var color))
                {
                    errors.Add($"invalid hex for variable '{name}': {value}");
                }
                else
                {
                    vars[name.Trim()] = color;
                }
            }
        }

        if (dto.Variables is not null)
        {
            AddVariables(CaseFold(dto.Variables));
        }

        if (variableOverrides is not null)
        {
            AddVariables(CaseFold(variableOverrides));
        }

        var values = new Dictionary<string, RgbColor>(StringComparer.Ordinal);
        var slotVars = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, get) in Slots)
        {
            string? raw = GetDtoSlot(dto, key);
            if (string.IsNullOrWhiteSpace(raw))
            {
                values[key] = get(fallback);
            }
            else if (raw.Trim().StartsWith('$'))
            {
                string varName = raw.Trim()[1..].Trim();
                if (vars.TryGetValue(varName, out var resolved))
                {
                    values[key] = resolved;
                    slotVars[key] = varName;
                }
                else
                {
                    errors.Add($"unknown variable '${varName}' for '{key}'");
                }
            }
            else if (TryParseHex(raw, out var color))
            {
                values[key] = color;
            }
            else
            {
                errors.Add($"invalid hex for '{key}': {raw}");
            }
        }

        if (errors.Count > 0)
        {
            return ThemeParseResult.Fail(errors, warnings);
        }

        string name = string.IsNullOrWhiteSpace(dto.Name) ? FallbackName : dto.Name.Trim();
        var theme = new HarborTheme(
            name,
            values["accent"], values["success"], values["warning"], values["error"],
            values["tool"], values["system"], values["user"],
            values["background"], values["panel"], values["surface"], values["surface2"],
            values["border"], values["muted"], values["text"]);

        warnings = [.. warnings, .. LintContrast(theme)];
        return ThemeParseResult.Ok(theme, warnings, slotVars);
    }

    /// <summary>
    /// Re-resolves <paramref name="slotVariables" />-bound slots of
    /// <paramref name="theme" /> against <paramref name="variables" /> — the
    /// Textual <c>set_variables</c> shape: pure, no disk, no re-read. Slots
    /// whose variable is absent keep their color; names nobody bound are
    /// ignored. Never throws: bad hex comes back as <paramref name="error" />.
    /// </summary>
    public static bool TryRebind(
        HarborTheme theme,
        IReadOnlyDictionary<string, string> slotVariables,
        IReadOnlyDictionary<string, string> variables,
        out HarborTheme patched,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(theme);
        ArgumentNullException.ThrowIfNull(slotVariables);
        ArgumentNullException.ThrowIfNull(variables);

        patched = theme;
        var table = CaseFold(variables);
        foreach (var (slot, name) in slotVariables)
        {
            if (name is null || !table.TryGetValue(name, out var hex))
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(hex) || !TryParseHex(hex, out var color))
            {
                error = $"invalid hex for variable '{name}': {hex}";
                patched = theme;
                return false;
            }

            patched = SetSlot(patched, slot, color);
        }

        error = string.Empty;
        return true;
    }

    /// <summary>Serializes a theme to marketplace-format JSON (indented).</summary>
    /// <remarks>
    /// Writes resolved slot values only: a <c>$variable</c> binding is a
    /// document concern and does not survive on the resolved
    /// <see cref="HarborTheme" />, so <c>variables</c> is always absent here.
    /// </remarks>
    public static string Write(HarborTheme theme)
    {
        ArgumentNullException.ThrowIfNull(theme);
        var dto = new ThemeDto(
            theme.Name,
            Hex(theme.Accent), Hex(theme.Success), Hex(theme.Warning), Hex(theme.Error),
            Hex(theme.Tool), Hex(theme.System), Hex(theme.User),
            Hex(theme.Background), Hex(theme.Panel), Hex(theme.Surface), Hex(theme.Surface2),
            Hex(theme.Border), Hex(theme.Muted), Hex(theme.Text),
            null);
        return JsonSerializer.Serialize(dto, ThemeJsonContext.Default.ThemeDto);
    }

    /// <summary>
    /// Parses <c>#RGB</c> / <c>#RRGGBB</c> hex (leading <c>#</c> optional,
    /// case-insensitive). Canonical port shared by every theme loader.
    /// </summary>
    public static bool TryParseHex(string hex, out RgbColor color)
    {
        color = default;
        string s = hex.Trim();
        if (s.StartsWith('#'))
        {
            s = s[1..];
        }

        if (s.Length == 3 && s.All(char.IsAsciiHexDigit))
        {
            color = new RgbColor(
                (byte)(HexVal(s[0]) * 17),
                (byte)(HexVal(s[1]) * 17),
                (byte)(HexVal(s[2]) * 17));
            return true;
        }

        if (s.Length == 6 && s.All(char.IsAsciiHexDigit))
        {
            color = new RgbColor(
                (byte)((HexVal(s[0]) << 4) | HexVal(s[1])),
                (byte)((HexVal(s[2]) << 4) | HexVal(s[3])),
                (byte)((HexVal(s[4]) << 4) | HexVal(s[5])));
            return true;
        }

        return false;
    }

    /// <summary>Formats a color as <c>#RRGGBB</c>.</summary>
    public static string Hex(RgbColor c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    private static string? GetDtoSlot(ThemeDto dto, string key) => key switch
    {
        "accent" => dto.Accent,
        "success" => dto.Success,
        "warning" => dto.Warning,
        "error" => dto.Error,
        "tool" => dto.Tool,
        "system" => dto.System,
        "user" => dto.User,
        "background" => dto.Background,
        "panel" => dto.Panel,
        "surface" => dto.Surface,
        "surface2" => dto.Surface2,
        "border" => dto.Border,
        "muted" => dto.Muted,
        "text" => dto.Text,
        _ => throw new InvalidOperationException($"unknown theme slot: {key}"),
    };

    private static HarborTheme SetSlot(HarborTheme theme, string slot, RgbColor color) => slot switch
    {
        "accent" => theme with { Accent = color },
        "success" => theme with { Success = color },
        "warning" => theme with { Warning = color },
        "error" => theme with { Error = color },
        "tool" => theme with { Tool = color },
        "system" => theme with { System = color },
        "user" => theme with { User = color },
        "background" => theme with { Background = color },
        "panel" => theme with { Panel = color },
        "surface" => theme with { Surface = color },
        "surface2" => theme with { Surface2 = color },
        "border" => theme with { Border = color },
        "muted" => theme with { Muted = color },
        "text" => theme with { Text = color },
        _ => theme,
    };

    /// <summary>
    /// Case-insensitive copy of a variable table (last wins, null keys dropped),
    /// so <c>$Primary</c> and <c>primary</c> are one variable however the caller
    /// cased its dictionary.
    /// </summary>
    private static Dictionary<string, string> CaseFold(IReadOnlyDictionary<string, string> source)
    {
        var table = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in source)
        {
            if (key is not null)
            {
                table[key] = value;
            }
        }

        return table;
    }

    private static IReadOnlyList<string> LintUnknownKeys(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            return [];
        }

        var unknown = new List<string>();
        foreach (var prop in root.EnumerateObject())
        {
            if (!KnownKeys.Contains(prop.Name.ToLowerInvariant()))
            {
                unknown.Add($"unknown property '{prop.Name}' ignored");
            }
        }

        return unknown;
    }

    /// <summary>
    /// WCAG lint (§Accessibility): body text below 4.5:1, muted text below
    /// 3:1, and accent/status roles below 3:1 on every rendered surface
    /// (background, panel, surface, surface2) are flagged as warnings, never
    /// fatal — a theme author may deliberately trade contrast for style.
    /// </summary>
    private static IReadOnlyList<string> LintContrast(HarborTheme theme)
    {
        var warnings = new List<string>();

        void Check(string foregroundName, RgbColor foreground, string surfaceName, RgbColor surface, double threshold, string level)
        {
            double ratio = Accessibility.ContrastRatio(foreground, surface);
            if (ratio < threshold)
            {
                warnings.Add($"contrast: {foregroundName}/{surfaceName} {ratio:F2}:1 is below {level}");
            }
        }

        Check("text", theme.Text, "background", theme.Background, Accessibility.TextAaRatio, "WCAG AA 4.5:1");
        Check("muted", theme.Muted, "background", theme.Background, Accessibility.UiComponentRatio, "3:1");

        (string Name, RgbColor Color)[] surfaces =
        [
            ("background", theme.Background),
            ("panel", theme.Panel),
            ("surface", theme.Surface),
            ("surface2", theme.Surface2),
        ];

        foreach (var (surfaceName, surface) in surfaces)
        {
            if (surfaceName != "background")
            {
                Check("text", theme.Text, surfaceName, surface, Accessibility.TextAaRatio, "WCAG AA 4.5:1");
            }

            if (surfaceName is "panel" or "surface")
            {
                Check("muted", theme.Muted, surfaceName, surface, Accessibility.UiComponentRatio, "3:1");
            }

            Check("accent", theme.Accent, surfaceName, surface, Accessibility.LargeTextAaRatio, "3:1");
            Check("success", theme.Success, surfaceName, surface, Accessibility.LargeTextAaRatio, "3:1");
            Check("warning", theme.Warning, surfaceName, surface, Accessibility.LargeTextAaRatio, "3:1");
            Check("error", theme.Error, surfaceName, surface, Accessibility.LargeTextAaRatio, "3:1");
            Check("tool", theme.Tool, surfaceName, surface, Accessibility.LargeTextAaRatio, "3:1");
            Check("system", theme.System, surfaceName, surface, Accessibility.LargeTextAaRatio, "3:1");
        }

        return warnings;
    }

    private static int HexVal(char c) => c switch
    {
        >= '0' and <= '9' => c - '0',
        >= 'a' and <= 'f' => c - 'a' + 10,
        >= 'A' and <= 'F' => c - 'A' + 10,
        _ => 0,
    };
}
