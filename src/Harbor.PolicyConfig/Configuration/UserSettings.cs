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
    /// <summary>Compact 8x1 mascot at the trailing edge of the status footer.</summary>
    [JsonStringEnumMemberName("footer")]
    Footer,

    /// <summary>Legacy dedicated 3-row cat panel beside the composer.</summary>
    [JsonStringEnumMemberName("panel")]
    Panel,

    /// <summary>Animated 3D/half-block canvas at the bottom of the sidebar.</summary>
    [JsonStringEnumMemberName("3d")]
    ThreeD,

    /// <summary>Compact 8x1 footer spelling.</summary>
    [JsonStringEnumMemberName("compact")]
    Compact,

    /// <summary>Kitty graphics experiment with half-block fallback.</summary>
    [JsonStringEnumMemberName("kitty")]
    Kitty,

    /// <summary>No mascot.</summary>
    [JsonStringEnumMemberName("off")]
    Off,

    /// <summary>Pick Kitty in confirmed Ghostty/Kitty terminals, otherwise 3D; tmux/SSH stays 3D.</summary>
    [JsonStringEnumMemberName("auto")]
    Auto,
}

/// <summary>Local mascot quip mode (no LLM call).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<QuipsDisplay>))]
public enum QuipsDisplay
{
    /// <summary>Russian meme quips.</summary>
    [JsonStringEnumMemberName("ru-memes")]
    RuMemes,

    /// <summary>Neutral English/localized quips.</summary>
    [JsonStringEnumMemberName("en")]
    En,

    /// <summary>No quips.</summary>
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

    /// <summary>Whether keyboard hints show at the bottom of overlays and the shell.</summary>
    [JsonPropertyName("hints")]
    public bool Hints { get; init; } = true;

    /// <summary>Sidebar mode / shell preset: <c>auto</c>, <c>always</c>, <c>hidden</c>, <c>rail</c> or <c>top</c>.</summary>
    [JsonPropertyName("sidebarMode")]
    public string SidebarMode { get; init; } = "always";

    /// <summary>Sidebar dock side: <c>left</c> (W16 default) or <c>right</c> (applies to the shell sidebar).</summary>
    [JsonPropertyName("sidebarSide")]
    public string SidebarSide { get; init; } = "left";

    /// <summary>Sidebar width in columns (W16 shell 22–40; legacy values up to 70 stay readable).</summary>
    [JsonPropertyName("sidebarWidth")]
    public int SidebarWidth { get; init; } = 28;

    /// <summary>Right context sidebar expanded width in columns (22–40).</summary>
    [JsonPropertyName("contextSidebarWidth")]
    public int ContextSidebarWidth { get; init; } = 36;

    /// <summary>Whether the right context sidebar is folded to its compact rail.</summary>
    [JsonPropertyName("contextSidebarCollapsed")]
    public bool ContextSidebarCollapsed { get; init; }

    /// <summary>Session chrome style: <c>list</c>, <c>strip</c> or <c>overlay</c>.</summary>
    [JsonPropertyName("sessionsStyle")]
    public string SessionsStyle { get; init; } = "list";

    /// <summary>Panel placement: explicit <c>dock</c> or <c>page</c> (legacy <c>auto</c>/<c>sidebar</c> normalize to <c>dock</c>).</summary>
    [JsonPropertyName("panelsPlacement")]
    public string PanelsPlacement { get; init; } = "dock";

    /// <summary>Panel dock side: <c>left</c> or <c>right</c>.</summary>
    [JsonPropertyName("panelSide")]
    public string PanelSide { get; init; } = "right";

    /// <summary>Panel dock width in columns (22–80); 0 keeps the responsive default.</summary>
    [JsonPropertyName("panelDockWidth")]
    public int PanelDockWidth { get; init; }

    /// <summary>Disabled panel ids; unknown well-formed ids are ignored at runtime.</summary>
    [JsonPropertyName("disabledPanels")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? DisabledPanels { get; init; }

    /// <summary>Panel shortcut overrides keyed by panel id.</summary>
    [JsonPropertyName("panelShortcuts")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, string>? PanelShortcuts { get; init; }

    /// <summary>Auto (Kitty in Ghostty/Kitty, 3D fallback), footer/compact, legacy panel, 3D sidebar canvas, kitty or off.</summary>
    [JsonPropertyName("mascot")]
    public MascotDisplay Mascot { get; init; } = MascotDisplay.Auto;

    /// <summary>Local quip mode: RU-memes, EN or off.</summary>
    [JsonPropertyName("quips")]
    public QuipsDisplay Quips { get; init; } = QuipsDisplay.Off;

    /// <summary>Quip locale override (<c>auto</c> or a locale such as <c>en</c>, <c>ru</c>, <c>de</c>).</summary>
    [JsonPropertyName("quipLocale")]
    public string QuipLocale { get; init; } = "auto";

    /// <summary>Selected custom mascot pack id, or <c>builtin</c>.</summary>
    [JsonPropertyName("mascotPack")]
    public string MascotPack { get; init; } = "builtin";

    /// <summary>
    /// Selected mascot candidate: <c>portopus</c>, <c>beacon</c>,
    /// <c>bosun-cat</c>, <c>hermit-shell</c>, <c>seal</c> or <c>custom:&lt;id&gt;</c>.
    /// </summary>
    [JsonPropertyName("mascotCandidate")]
    public string MascotCandidate { get; init; } = "portopus";

    /// <summary>Mascot art direction: <c>cel</c>, <c>balatro</c> or <c>mix</c>.</summary>
    [JsonPropertyName("mascotStyle")]
    public string MascotStyle { get; init; } = "mix";

    /// <summary>Welcome stage backdrop: <c>swirl</c>, <c>waves</c>, <c>fireplace</c>, <c>doom-fire</c>, <c>matrix</c>, <c>confetti</c> or <c>off</c>.</summary>
    [JsonPropertyName("welcomeBackdrop")]
    public string WelcomeBackdrop { get; init; } = "swirl";

    /// <summary>Welcome scene selection: <c>auto</c> or one of the six scene wire ids.</summary>
    [JsonPropertyName("welcomeScene")]
    public string WelcomeScene { get; init; } = "auto";

    /// <summary>Last welcome scene shown, used to avoid an immediate repeat on launch.</summary>
    [JsonPropertyName("lastWelcomeScene")]
    public string LastWelcomeScene { get; init; } = string.Empty;

    /// <summary>Welcome stage effect preset: <c>off</c>, <c>light</c> or <c>full</c>.</summary>
    [JsonPropertyName("welcomeEffects")]
    public string WelcomeEffects { get; init; } = "full";

    /// <summary>Welcome-to-workspace transition: <c>defocus</c>, <c>dissolve</c>, <c>wipe</c>, <c>iris</c> or <c>slide</c>.</summary>
    [JsonPropertyName("welcomeTransition")]
    public string WelcomeTransition { get; init; } = "defocus";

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

    /// <summary>Auto-reload changed plugins in the REPL.</summary>
    [JsonPropertyName("autoReloadPlugins")]
    public bool AutoReloadPlugins { get; init; } = true;

    /// <summary>Enable plugin loading for new sessions.</summary>
    [JsonPropertyName("pluginsEnabled")]
    public bool PluginsEnabled { get; init; } = true;

    /// <summary>Show the skill freshness pill.</summary>
    [JsonPropertyName("skillFreshnessPill")]
    public bool SkillFreshnessPill { get; init; } = true;

    /// <summary>Show diagnostics panel entries.</summary>
    [JsonPropertyName("showDiagnostics")]
    public bool ShowDiagnostics { get; init; } = true;

    /// <summary>Show the trace section.</summary>
    [JsonPropertyName("showTrace")]
    public bool ShowTrace { get; init; } = true;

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
            (errors ??= new List<string>(2)).Add("settings.mascot must be auto, footer, panel, 3d, compact, kitty or off");
        if (!Enum.IsDefined(Quips))
            (errors ??= new List<string>(2)).Add("settings.quips must be ru-memes, en or off");
        if (string.IsNullOrWhiteSpace(QuipLocale))
            (errors ??= new List<string>(2)).Add("settings.quipLocale must not be empty");
        if (string.IsNullOrWhiteSpace(MascotPack))
            (errors ??= new List<string>(2)).Add("settings.mascotPack must not be empty");
        if (!string.IsNullOrWhiteSpace(MascotCandidate) && !IsValidMascotCandidate(MascotCandidate))
            (errors ??= new List<string>(2)).Add(
                "settings.mascotCandidate must be portopus, beacon, bosun-cat, hermit-shell, seal or custom:<id>");
        if (SidebarMode?.Trim().ToLowerInvariant() is not ("auto" or "always" or "hidden" or "rail" or "top"))
            (errors ??= new List<string>(2)).Add("settings.sidebarMode must be auto, always, hidden, rail or top");
        if (SidebarSide?.Trim().ToLowerInvariant() is not ("left" or "right"))
            (errors ??= new List<string>(2)).Add("settings.sidebarSide must be left or right");
        if (SidebarWidth is < 22 or > 70)
            (errors ??= new List<string>(2)).Add("settings.sidebarWidth must be between 22 and 70");
        if (ContextSidebarWidth is < 22 or > 40)
            (errors ??= new List<string>(2)).Add("settings.contextSidebarWidth must be between 22 and 40");
        if (SessionsStyle?.Trim().ToLowerInvariant() is not ("list" or "strip" or "overlay"))
            (errors ??= new List<string>(2)).Add("settings.sessionsStyle must be list, strip or overlay");
        if (PanelsPlacement?.Trim().ToLowerInvariant() is not ("auto" or "sidebar" or "dock" or "page"))
            (errors ??= new List<string>(2)).Add("settings.panelsPlacement must be dock or page (legacy auto/sidebar map to dock)");
        if (PanelSide?.Trim().ToLowerInvariant() is not ("left" or "right"))
            (errors ??= new List<string>(2)).Add("settings.panelSide must be left or right");
        if (PanelDockWidth != 0 && (PanelDockWidth is < 22 or > 80))
            (errors ??= new List<string>(2)).Add("settings.panelDockWidth must be 0 (auto) or between 22 and 80");
        if (DisabledPanels is { } disabled)
        {
            for (int i = 0; i < disabled.Count; i++)
            {
                if (!IsValidPanelId(disabled[i]))
                {
                    (errors ??= new List<string>(2)).Add(
                        "settings.disabledPanels must contain only panel ids (a-z, 0-9, '-', '_', '.')");
                    break;
                }
            }
        }
        if (PanelShortcuts is { } shortcuts)
        {
            var seenChords = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach ((string panelId, string chord) in shortcuts)
            {
                if (!IsValidPanelId(panelId))
                {
                    (errors ??= new List<string>(2)).Add(
                        "settings.panelShortcuts keys must be panel ids (a-z, 0-9, '-', '_', '.')");
                    continue;
                }

                if (!TryNormalizePanelChord(chord, out string normalized))
                {
                    (errors ??= new List<string>(2)).Add(
                        $"settings.panelShortcuts.{panelId} must be a chord such as Alt+3 or Ctrl+Shift+P");
                    continue;
                }

                if (seenChords.TryGetValue(normalized, out string? other) && other != panelId)
                {
                    (errors ??= new List<string>(2)).Add(
                        $"settings.panelShortcuts.{panelId} conflicts with {other} on {normalized}");
                }
                else
                {
                    seenChords[normalized] = panelId;
                }
            }
        }
        if (MascotStyle?.Trim().ToLowerInvariant() is not ("cel" or "balatro" or "mix"))
            (errors ??= new List<string>(2)).Add("settings.mascotStyle must be cel, balatro or mix");
        if (WelcomeBackdrop?.Trim().ToLowerInvariant() is not ("swirl" or "waves" or "fireplace" or "doom-fire" or "matrix" or "confetti" or "off"))
            (errors ??= new List<string>(2)).Add(
                "settings.welcomeBackdrop must be swirl, waves, fireplace, doom-fire, matrix, confetti or off");
        if (WelcomeScene?.Trim().ToLowerInvariant() is not ("auto" or "beacon-heart" or "seal-night-tide" or "transmission-01" or "drowned-keeper" or "bosun-night-watch" or "hermit-signal"))
            (errors ??= new List<string>(2)).Add(
                "settings.welcomeScene must be auto, beacon-heart, seal-night-tide, transmission-01, drowned-keeper, bosun-night-watch or hermit-signal");
        if (!string.IsNullOrWhiteSpace(LastWelcomeScene)
            && LastWelcomeScene.Trim().ToLowerInvariant() is not ("beacon-heart" or "seal-night-tide" or "transmission-01" or "drowned-keeper" or "bosun-night-watch" or "hermit-signal"))
            (errors ??= new List<string>(2)).Add(
                "settings.lastWelcomeScene must be empty or a known welcome scene id");
        if (WelcomeEffects?.Trim().ToLowerInvariant() is not ("off" or "light" or "full"))
            (errors ??= new List<string>(2)).Add("settings.welcomeEffects must be off, light or full");
        if (WelcomeTransition?.Trim().ToLowerInvariant() is not ("defocus" or "dissolve" or "wipe" or "iris" or "slide"))
            (errors ??= new List<string>(2)).Add("settings.welcomeTransition must be defocus, dissolve, wipe, iris or slide");
        if (string.IsNullOrWhiteSpace(LastSettingsCategory))
            (errors ??= new List<string>(2)).Add("settings.lastSettingsCategory must not be empty");
        return errors is null
            ? Result.Success(this)
            : Result.Failure<UserSettings>(string.Join("; ", errors));
    }

    /// <summary>True for a lowercase stable panel id (1..64 chars from a-z, 0-9, '-', '_', '.').</summary>
    public static bool IsValidPanelId(string? raw)
    {
        string value = raw ?? string.Empty;
        if (value.Length is < 1 or > 64)
            return false;
        foreach (char c in value)
        {
            bool ok = c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-' or '_' or '.';
            if (!ok)
                return false;
        }
        return true;
    }

    private static readonly Dictionary<string, string> PanelChordModifiers = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ctrl"] = "Ctrl",
        ["control"] = "Ctrl",
        ["alt"] = "Alt",
        ["option"] = "Alt",
        ["shift"] = "Shift",
    };

    /// <summary>Validates and normalizes a panel shortcut chord (Ctrl/Alt + optional Shift + key).</summary>
    public static bool TryNormalizePanelChord(string? raw, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(raw))
            return false;
        string[] parts = raw.Trim().Split('+');
        if (parts.Length < 2)
            return false;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < parts.Length - 1; i++)
        {
            if (!PanelChordModifiers.TryGetValue(parts[i].Trim(), out string? modifier)
                || !seen.Add(modifier))
            {
                return false;
            }
        }
        if (!seen.Contains("Ctrl") && !seen.Contains("Alt"))
            return false;
        string keyToken = parts[^1].Trim();
        if (!TryCanonicalPanelKeyToken(keyToken, out string canonicalKey))
            return false;
        var mods = new List<string>(4);
        if (seen.Contains("Ctrl")) mods.Add("Ctrl");
        if (seen.Contains("Alt")) mods.Add("Alt");
        if (seen.Contains("Shift")) mods.Add("Shift");
        mods.Add(canonicalKey);
        normalized = string.Join("+", mods);
        return true;
    }

    private static bool TryCanonicalPanelKeyToken(string token, out string canonical)
    {
        canonical = string.Empty;
        if (token.Length == 1)
        {
            char c = token[0];
            if (c == ' ' || char.IsControl(c) || c == '+')
                return false;
            canonical = char.IsLetter(c) ? char.ToUpperInvariant(c).ToString() : c.ToString();
            return true;
        }
        string lower = token.ToLowerInvariant();
        canonical = lower switch
        {
            "up" => "Up",
            "down" => "Down",
            "left" => "Left",
            "right" => "Right",
            "pageup" or "pgup" => "PageUp",
            "pagedown" or "pgdn" => "PageDown",
            "home" => "Home",
            "end" => "End",
            "enter" or "return" => "Enter",
            "esc" or "escape" => "Esc",
            "tab" => "Tab",
            "backspace" or "bs" => "Backspace",
            "space" => "Space",
            "backtick" or "grave" => "`",
            "f1" => "F1",
            "f2" => "F2",
            "f3" => "F3",
            "f4" => "F4",
            "f5" => "F5",
            "f6" => "F6",
            "f7" => "F7",
            "f8" => "F8",
            "f9" => "F9",
            "f10" => "F10",
            "f11" => "F11",
            "f12" => "F12",
            _ => string.Empty,
        };
        return canonical.Length > 0;
    }

    /// <summary>Normalizes an empty candidate to the default and known names to lowercase.</summary>
    public static string NormalizeMascotCandidate(string? raw)
    {
        string value = (raw ?? string.Empty).Trim();
        if (value.Length == 0)
            return "portopus";
        if (value.StartsWith("custom:", StringComparison.OrdinalIgnoreCase))
        {
            string id = value["custom:".Length..].Trim();
            return id.Length == 0 ? "portopus" : "custom:" + id;
        }
        return value.ToLowerInvariant();
    }

    /// <summary>True for a known built-in candidate or a well-formed <c>custom:&lt;id&gt;</c> selector.</summary>
    public static bool IsValidMascotCandidate(string? raw)
    {
        string value = (raw ?? string.Empty).Trim();
        if (value.Length == 0)
            return false;
        if (value.StartsWith("custom:", StringComparison.OrdinalIgnoreCase))
        {
            string id = value["custom:".Length..].Trim();
            if (id.Length is < 1 or > 64)
                return false;
            foreach (char c in id)
            {
                bool ok = c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '-' or '_' or '.';
                if (!ok)
                    return false;
            }
            return true;
        }
        return value.ToLowerInvariant() is "portopus" or "beacon" or "bosun-cat" or "hermit-shell" or "seal";
    }
}

/// <summary>
///     Wire shape of the <c>settings</c> section. Every field is nullable so
///     a partial object merges onto <see cref="UserSettings.Default" /> rather
///     than replacing an absent field with CLR zero/null.
/// </summary>
public sealed class UserSettingsRaw
{
    /// <summary>Theme name or palette.</summary>
    [JsonPropertyName("theme")] public string? Theme { get; set; }

    /// <summary>Compact or detailed token counters.</summary>
    [JsonPropertyName("tokenDisplayMode")] public TokenDisplayMode? TokenDisplayMode { get; set; }

    /// <summary>Whether the session sidebar is painted.</summary>
    [JsonPropertyName("showSidebar")] public bool? ShowSidebar { get; set; }

    /// <summary>Whether keyboard hints show at the bottom of overlays and the shell.</summary>
    [JsonPropertyName("hints")] public bool? Hints { get; set; }

    /// <summary>Sidebar visibility mode.</summary>
    [JsonPropertyName("sidebarMode")] public string? SidebarMode { get; set; }

    /// <summary>Sidebar dock side.</summary>
    [JsonPropertyName("sidebarSide")] public string? SidebarSide { get; set; }

    /// <summary>Sidebar width in columns.</summary>
    [JsonPropertyName("sidebarWidth")] public int? SidebarWidth { get; set; }

    /// <summary>Right context sidebar expanded width in columns.</summary>
    [JsonPropertyName("contextSidebarWidth")] public int? ContextSidebarWidth { get; set; }

    /// <summary>Whether the right context sidebar is folded to its compact rail.</summary>
    [JsonPropertyName("contextSidebarCollapsed")] public bool? ContextSidebarCollapsed { get; set; }

    /// <summary>Session chrome style.</summary>
    [JsonPropertyName("sessionsStyle")] public string? SessionsStyle { get; set; }

    /// <summary>Panel placement.</summary>
    [JsonPropertyName("panelsPlacement")] public string? PanelsPlacement { get; set; }

    /// <summary>Panel dock side.</summary>
    [JsonPropertyName("panelSide")] public string? PanelSide { get; set; }

    /// <summary>Panel dock width in columns; 0 means auto.</summary>
    [JsonPropertyName("panelDockWidth")] public int? PanelDockWidth { get; set; }

    /// <summary>Disabled panel ids.</summary>
    [JsonPropertyName("disabledPanels")] public List<string>? DisabledPanels { get; set; }

    /// <summary>Panel shortcut overrides keyed by panel id.</summary>
    [JsonPropertyName("panelShortcuts")] public Dictionary<string, string>? PanelShortcuts { get; set; }

    /// <summary>Footer/compact, legacy panel, 3D sidebar canvas, kitty or off.</summary>
    [JsonPropertyName("mascot")] public MascotDisplay? Mascot { get; set; }

    /// <summary>Local quip mode: RU-memes, EN or off.</summary>
    [JsonPropertyName("quips")] public QuipsDisplay? Quips { get; set; }

    /// <summary>Quip locale override.</summary>
    [JsonPropertyName("quipLocale")] public string? QuipLocale { get; set; }

    /// <summary>Selected custom mascot pack id.</summary>
    [JsonPropertyName("mascotPack")] public string? MascotPack { get; set; }

    /// <summary>Selected mascot candidate (built-in name or <c>custom:&lt;id&gt;</c>).</summary>
    [JsonPropertyName("mascotCandidate")] public string? MascotCandidate { get; set; }

    /// <summary>Mascot art direction.</summary>
    [JsonPropertyName("mascotStyle")] public string? MascotStyle { get; set; }

    /// <summary>Welcome stage backdrop mode.</summary>
    [JsonPropertyName("welcomeBackdrop")] public string? WelcomeBackdrop { get; set; }

    /// <summary>Welcome scene selection.</summary>
    [JsonPropertyName("welcomeScene")] public string? WelcomeScene { get; set; }

    /// <summary>Last welcome scene shown.</summary>
    [JsonPropertyName("lastWelcomeScene")] public string? LastWelcomeScene { get; set; }

    /// <summary>Welcome stage effect preset.</summary>
    [JsonPropertyName("welcomeEffects")] public string? WelcomeEffects { get; set; }

    /// <summary>Welcome-to-workspace transition style.</summary>
    [JsonPropertyName("welcomeTransition")] public string? WelcomeTransition { get; set; }

    /// <summary>Reopen the latest session for the current working directory.</summary>
    [JsonPropertyName("resumeByCwd")] public bool? ResumeByCwd { get; set; }

    /// <summary>Start the composer in vim mode.</summary>
    [JsonPropertyName("vimMode")] public bool? VimMode { get; set; }

    /// <summary>The settings category restored on the next open.</summary>
    [JsonPropertyName("lastSettingsCategory")] public string? LastSettingsCategory { get; set; }

    /// <summary>Show message timestamps in the transcript.</summary>
    [JsonPropertyName("showTimestamps")] public bool? ShowTimestamps { get; set; }

    /// <summary>Collapse long tool output in the transcript.</summary>
    [JsonPropertyName("compactToolOutput")] public bool? CompactToolOutput { get; set; }

    /// <summary>Auto-reload changed plugins in the REPL.</summary>
    [JsonPropertyName("autoReloadPlugins")] public bool? AutoReloadPlugins { get; set; }

    /// <summary>Enable plugin loading for new sessions.</summary>
    [JsonPropertyName("pluginsEnabled")] public bool? PluginsEnabled { get; set; }

    /// <summary>Show the skill freshness pill.</summary>
    [JsonPropertyName("skillFreshnessPill")] public bool? SkillFreshnessPill { get; set; }

    /// <summary>Show diagnostics panel entries.</summary>
    [JsonPropertyName("showDiagnostics")] public bool? ShowDiagnostics { get; set; }

    /// <summary>Show the trace section.</summary>
    [JsonPropertyName("showTrace")] public bool? ShowTrace { get; set; }

    /// <summary>Build the canonical settings snapshot, filling absent fields from defaults.</summary>
    public UserSettings ToSettings()
    {
        UserSettings defaults = UserSettings.Default;
        return new UserSettings
        {
            Theme = Theme ?? defaults.Theme,
            TokenDisplay = TokenDisplayMode ?? defaults.TokenDisplay,
            ShowSidebar = ShowSidebar ?? defaults.ShowSidebar,
            Hints = Hints ?? defaults.Hints,
            SidebarMode = string.IsNullOrWhiteSpace(SidebarMode) ? defaults.SidebarMode : SidebarMode.Trim().ToLowerInvariant(),
            SidebarSide = string.IsNullOrWhiteSpace(SidebarSide) ? defaults.SidebarSide : SidebarSide.Trim().ToLowerInvariant(),
            SidebarWidth = SidebarWidth ?? defaults.SidebarWidth,
            ContextSidebarWidth = ContextSidebarWidth ?? defaults.ContextSidebarWidth,
            ContextSidebarCollapsed = ContextSidebarCollapsed ?? defaults.ContextSidebarCollapsed,
            SessionsStyle = string.IsNullOrWhiteSpace(SessionsStyle) ? defaults.SessionsStyle : SessionsStyle.Trim().ToLowerInvariant(),
            PanelsPlacement = string.IsNullOrWhiteSpace(PanelsPlacement)
                ? defaults.PanelsPlacement
                : NormalizePanelsPlacement(PanelsPlacement),
            PanelSide = string.IsNullOrWhiteSpace(PanelSide) ? defaults.PanelSide : PanelSide.Trim().ToLowerInvariant(),
            PanelDockWidth = PanelDockWidth ?? defaults.PanelDockWidth,
            DisabledPanels = NormalizeDisabledPanels(DisabledPanels),
            PanelShortcuts = NormalizePanelShortcuts(PanelShortcuts),
            Mascot = Mascot ?? defaults.Mascot,
            Quips = Quips ?? defaults.Quips,
            QuipLocale = string.IsNullOrWhiteSpace(QuipLocale) ? defaults.QuipLocale : QuipLocale.Trim(),
            MascotPack = string.IsNullOrWhiteSpace(MascotPack) ? defaults.MascotPack : MascotPack.Trim(),
            MascotCandidate = UserSettings.NormalizeMascotCandidate(MascotCandidate),
            MascotStyle = string.IsNullOrWhiteSpace(MascotStyle) ? defaults.MascotStyle : MascotStyle.Trim().ToLowerInvariant(),
            WelcomeBackdrop = string.IsNullOrWhiteSpace(WelcomeBackdrop) ? defaults.WelcomeBackdrop : WelcomeBackdrop.Trim().ToLowerInvariant(),
            WelcomeScene = string.IsNullOrWhiteSpace(WelcomeScene) ? defaults.WelcomeScene : WelcomeScene.Trim().ToLowerInvariant(),
            LastWelcomeScene = string.IsNullOrWhiteSpace(LastWelcomeScene) ? defaults.LastWelcomeScene : LastWelcomeScene.Trim().ToLowerInvariant(),
            WelcomeEffects = string.IsNullOrWhiteSpace(WelcomeEffects) ? defaults.WelcomeEffects : WelcomeEffects.Trim().ToLowerInvariant(),
            WelcomeTransition = string.IsNullOrWhiteSpace(WelcomeTransition) ? defaults.WelcomeTransition : WelcomeTransition.Trim().ToLowerInvariant(),
            ResumeByCwd = ResumeByCwd ?? defaults.ResumeByCwd,
            VimMode = VimMode ?? defaults.VimMode,
            LastSettingsCategory = LastSettingsCategory ?? defaults.LastSettingsCategory,
            ShowTimestamps = ShowTimestamps ?? defaults.ShowTimestamps,
            CompactToolOutput = CompactToolOutput ?? defaults.CompactToolOutput,
            AutoReloadPlugins = AutoReloadPlugins ?? defaults.AutoReloadPlugins,
            PluginsEnabled = PluginsEnabled ?? defaults.PluginsEnabled,
            SkillFreshnessPill = SkillFreshnessPill ?? defaults.SkillFreshnessPill,
            ShowDiagnostics = ShowDiagnostics ?? defaults.ShowDiagnostics,
            ShowTrace = ShowTrace ?? defaults.ShowTrace,
        };
    }

    private static string NormalizePanelsPlacement(string value)
    {
        string normalized = value.Trim().ToLowerInvariant();
        return normalized is "auto" or "sidebar" ? "dock" : normalized;
    }

    private static List<string>? NormalizeDisabledPanels(List<string>? raw)
    {
        if (raw is null)
            return null;
        var set = new SortedSet<string>(StringComparer.Ordinal);
        foreach (string? entry in raw)
        {
            _ = set.Add((entry ?? string.Empty).Trim().ToLowerInvariant());
        }
        return set.Count == 0 ? null : [.. set];
    }

    private static Dictionary<string, string>? NormalizePanelShortcuts(Dictionary<string, string>? raw)
    {
        if (raw is null || raw.Count == 0)
            return null;
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach ((string panelId, string chord) in raw)
        {
            result[(panelId ?? string.Empty).Trim().ToLowerInvariant()] = (chord ?? string.Empty).Trim();
        }
        return result.Count == 0 ? null : result;
    }

    /// <summary>Project a settings snapshot onto the wire shape.</summary>
    public static UserSettingsRaw FromSettings(UserSettings settings) => new()
    {
        Theme = settings.Theme,
        TokenDisplayMode = settings.TokenDisplay,
        ShowSidebar = settings.ShowSidebar,
        Hints = settings.Hints,
        SidebarMode = settings.SidebarMode,
        SidebarSide = settings.SidebarSide,
        SidebarWidth = settings.SidebarWidth,
        ContextSidebarWidth = settings.ContextSidebarWidth,
        ContextSidebarCollapsed = settings.ContextSidebarCollapsed,
        SessionsStyle = settings.SessionsStyle,
        PanelsPlacement = settings.PanelsPlacement,
        PanelSide = settings.PanelSide,
        PanelDockWidth = settings.PanelDockWidth,
        DisabledPanels = settings.DisabledPanels is { Count: > 0 } disabled ? [.. disabled] : null,
        PanelShortcuts = settings.PanelShortcuts is { Count: > 0 } shortcuts
            ? new Dictionary<string, string>(shortcuts, StringComparer.Ordinal)
            : null,
        Mascot = settings.Mascot,
        Quips = settings.Quips,
        QuipLocale = settings.QuipLocale,
        MascotPack = settings.MascotPack,
        MascotCandidate = settings.MascotCandidate,
        MascotStyle = settings.MascotStyle,
        WelcomeBackdrop = settings.WelcomeBackdrop,
        WelcomeScene = settings.WelcomeScene,
        LastWelcomeScene = settings.LastWelcomeScene,
        WelcomeEffects = settings.WelcomeEffects,
        WelcomeTransition = settings.WelcomeTransition,
        ResumeByCwd = settings.ResumeByCwd,
        VimMode = settings.VimMode,
        LastSettingsCategory = settings.LastSettingsCategory,
        ShowTimestamps = settings.ShowTimestamps,
        CompactToolOutput = settings.CompactToolOutput,
        AutoReloadPlugins = settings.AutoReloadPlugins,
        PluginsEnabled = settings.PluginsEnabled,
        SkillFreshnessPill = settings.SkillFreshnessPill,
        ShowDiagnostics = settings.ShowDiagnostics,
        ShowTrace = settings.ShowTrace,
    };
}
