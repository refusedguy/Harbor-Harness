using System.Collections.Frozen;

namespace Harbor.Tui.CellForge.Capabilities;

/// <summary>Inline-image protocols the runtime can speak.</summary>
public enum InlineImageKind : byte
{
    /// <summary>No inline graphics — timeline keeps the text description card.</summary>
    None = 0,

    /// <summary>iTerm2-family OSC 1337 (iTerm2, WezTerm, Konsole, mintty).</summary>
    Osc1337 = 1,

    /// <summary>kitty APC graphics (DCS _G … ESC \) — PNG payloads only.</summary>
    KittyApc = 2,

    /// <summary>DEC Sixel graphics (DCS q … ST) — RGB pixels quantized against
    /// the fixed catalog palette; no cell-box parameter, so the bitmap keeps
    /// its native pixel geometry.</summary>
    Sixel = 3,
}

/// <summary>
/// Inline-image capability detection (osc-sprint §1337). There is no wire
/// probe for either protocol, so detection is environmental — the same
/// discipline as <see cref="CapabilityProber.IsInsideMultiplexer" />:
/// 1. explicit override HARBOR_INLINE_IMAGE (auto|off|osc1337|kitty);
/// 2. multiplexer guard — tmux/screen passthrough is out of scope;
/// 3. kitty family (APC): KITTY_WINDOW_ID / KITTY_PID / TERM xterm-kitty;
/// 4. Sixel family: TERM advertises sixel (xterm-sixel, mlterm, …);
/// 5. OSC 1337 family: iTerm2, WezTerm, Konsole, mintty;
/// 6. otherwise None — the text card is the graceful fallback.
/// A wire probe (<see cref="GraphicsProbe" />) can confirm kitty graphics and
/// Sixel on terminals that do not advertise either through the environment.
/// </summary>
public static class InlineImageProbe
{
    private const string OverrideVar = "HARBOR_INLINE_IMAGE";

    /// <summary>
    /// The <c>HARBOR_INLINE_IMAGE</c> values that name a protocol. The lookup
    /// key is the trimmed, lowercased override value, which is exactly what the case
    /// ladder this table replaced compared against. A value that is not in
    /// the table is not an override: the detection below still runs.
    /// </summary>
    private static readonly FrozenDictionary<string, InlineImageKind> OverrideKinds =
        FrozenDictionary.ToFrozenDictionary(
            new Dictionary<string, InlineImageKind>(StringComparer.Ordinal)
            {
                ["off"] = InlineImageKind.None,
                ["osc1337"] = InlineImageKind.Osc1337,
                ["kitty"] = InlineImageKind.KittyApc,
            },
            StringComparer.Ordinal);

    /// <summary>Detects the inline-image protocol for the current session.</summary>
    public static InlineImageKind Detect(Func<string, string?>? environmentLookup = null)
    {
        var lookup = environmentLookup ?? Environment.GetEnvironmentVariable;
        string? overrideValue = NormalizeOverride(lookup(OverrideVar));
        if (overrideValue is not null && OverrideKinds.TryGetValue(overrideValue, out InlineImageKind overridden))
        {
            return overridden;
        }

        if (IsInsideMultiplexer(lookup))
        {
            return InlineImageKind.None;
        }

        // Sixel is intentionally kept out of the reviewed override table: that
        // table is the byte-exact target of a compiled gate rewrite, and #2222
        // should not force a gate-binary rebuild. The override still works.
        if (overrideValue == "sixel")
        {
            return InlineImageKind.Sixel;
        }

        if (IsKittyFamily(lookup))
        {
            return InlineImageKind.KittyApc;
        }

        if (IsSixelFamily(lookup))
        {
            return InlineImageKind.Sixel;
        }

        return IsOsc1337Family(lookup) ? InlineImageKind.Osc1337 : InlineImageKind.None;
    }

    private static string? NormalizeOverride(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim().ToLowerInvariant();

    /// <summary>True inside tmux/screen — passthrough wrappers are out of scope
    /// (mirrors the kitty-keyboard guardrail in <see cref="CapabilityProber" />).</summary>
    public static bool IsInsideMultiplexer(Func<string, string?> lookup) =>
        !string.IsNullOrEmpty(lookup("TMUX")) || !string.IsNullOrEmpty(lookup("STY"));

    private static bool IsKittyFamily(Func<string, string?> lookup) =>
        !string.IsNullOrEmpty(lookup("KITTY_WINDOW_ID"))
        || !string.IsNullOrEmpty(lookup("KITTY_PID"))
        || lookup("TERM")?.Contains("kitty", StringComparison.OrdinalIgnoreCase) == true
        || !string.IsNullOrEmpty(lookup("GHOSTTY_RESOURCES_DIR"))
        || string.Equals(lookup("TERM_PROGRAM"), "ghostty", StringComparison.OrdinalIgnoreCase)
        || lookup("TERM")?.Contains("ghostty", StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>TERM values that advertise Sixel without also owning an OSC
    /// 1337 stack. WezTerm speaks Sixel but is deliberately left on OSC 1337
    /// here: the environment says nothing about which family the user wants,
    /// and a wire probe is the honest way to upgrade that choice.</summary>
    private static bool IsSixelFamily(Func<string, string?> lookup)
    {
        string? term = lookup("TERM");
        return term is not null
               && (term.Contains("sixel", StringComparison.OrdinalIgnoreCase)
                   || term.Contains("mlterm", StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsOsc1337Family(Func<string, string?> lookup)
    {
        string? termProgram = lookup("TERM_PROGRAM");
        return !string.IsNullOrEmpty(lookup("ITERM_SESSION_ID"))
               || !string.IsNullOrEmpty(lookup("WEZTERM_EXECUTABLE"))
               || !string.IsNullOrEmpty(lookup("KONSOLE_VERSION"))
               || IsTermProgram(termProgram, "iTerm.app")
               || IsTermProgram(termProgram, "WezTerm")
               || IsTermProgram(termProgram, "mintty");
    }

    private static bool IsTermProgram(string? termProgram, string expected) =>
        string.Equals(termProgram, expected, StringComparison.OrdinalIgnoreCase);
}
