namespace Harbor.Application.Configuration;

/// <summary>How token counts are shown in the status footer.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<TokenDisplayMode>))]
public enum TokenDisplayMode
{
    /// <summary>Short form such as <c>1.2k</c>.</summary>
    [JsonStringEnumMemberName("compact")]
    Compact,

    /// <summary>Full counts with input and output separated.</summary>
    [JsonStringEnumMemberName("detailed")]
    Detailed,
}

/// <summary>Where the mascot is painted.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<MascotDisplay>))]
public enum MascotDisplay
{
    /// <summary>Trailing edge of the status footer.</summary>
    [JsonStringEnumMemberName("footer")]
    Footer,

    /// <summary>Dedicated panel beside the composer.</summary>
    [JsonStringEnumMemberName("panel")]
    Panel,

    /// <summary>No mascot.</summary>
    [JsonStringEnumMemberName("off")]
    Off,
}

/// <summary>
///     Compact typed UI settings persisted under the top-level
///     <c>settings</c> section of <c>~/.harbor/config.json</c>. Each field is
///     explicit; there is no generic bag.
/// </summary>
public sealed record UserSettings
{
    /// <summary>Theme name or palette; <c>system</c> follows the OS.</summary>
    [JsonPropertyName("theme")]
    public string Theme { get; init; } = "system";

    /// <summary>Compact or detailed token counters in the footer.</summary>
    [JsonPropertyName("tokenDisplayMode")]
    public TokenDisplayMode TokenDisplay { get; init; } = TokenDisplayMode.Compact;

    /// <summary>Whether the session sidebar is painted.</summary>
    [JsonPropertyName("showSidebar")]
    public bool ShowSidebar { get; init; } = true;

    /// <summary>Footer, panel, or off.</summary>
    [JsonPropertyName("mascot")]
    public MascotDisplay Mascot { get; init; } = MascotDisplay.Footer;

    /// <summary>Reopen the latest session for the current working directory.</summary>
    [JsonPropertyName("resumeByCwd")]
    public bool ResumeByCwd { get; init; }

    /// <summary>Start the composer in vim mode.</summary>
    [JsonPropertyName("vimMode")]
    public bool VimMode { get; init; }

    /// <summary>The settings category restored on the next open.</summary>
    [JsonPropertyName("lastSettingsCategory")]
    public string LastSettingsCategory { get; init; } = "general";

    /// <summary>Show message timestamps in the transcript.</summary>
    [JsonPropertyName("showTimestamps")]
    public bool ShowTimestamps { get; init; }

    /// <summary>Collapse long tool output in the transcript.</summary>
    [JsonPropertyName("compactToolOutput")]
    public bool CompactToolOutput { get; init; }

    /// <summary>A fresh default settings snapshot.</summary>
    public static UserSettings Default => new();

    /// <summary>Validate enum values and non-empty string fields.</summary>
    public Result<UserSettings> Validate()
    {
        List<string>? errors = null;
        if (string.IsNullOrWhiteSpace(Theme))
            (errors ??= new List<string>(2)).Add("settings.theme must not be empty");
        if (!Enum.IsDefined(TokenDisplay))
            (errors ??= new List<string>(2)).Add("settings.tokenDisplayMode must be compact or detailed");
        if (!Enum.IsDefined(Mascot))
            (errors ??= new List<string>(2)).Add("settings.mascot must be footer, panel or off");
        if (string.IsNullOrWhiteSpace(LastSettingsCategory))
            (errors ??= new List<string>(2)).Add("settings.lastSettingsCategory must not be empty");
        return errors is null
            ? Result.Success(this)
            : Result.Failure<UserSettings>(string.Join("; ", errors));
    }
}
