using System;

namespace Harbor.Tui.CellForge.Brand;

/// <summary>Visual state of the terminal mascot.</summary>
public enum MascotVisualState : byte
{
    /// <summary>Calm, no active work.</summary>
    Idle = 0,

    /// <summary>Model is streaming a response.</summary>
    Thinking = 1,

    /// <summary>A tool or turn is running.</summary>
    Working = 2,

    /// <summary>Waiting for user approval.</summary>
    Approval = 3,

    /// <summary>Parallel subagents are active.</summary>
    Subagents = 4,

    /// <summary>Connection is reconnecting.</summary>
    Reconnecting = 5,

    /// <summary>Last run failed.</summary>
    Error = 6,

    /// <summary>Last run succeeded or cache hit is high.</summary>
    Success = 7,

    /// <summary>Session is idle/sleeping.</summary>
    Sleep = 8,

    /// <summary>Boop reaction is playing.</summary>
    Boop = 9,
}

/// <summary>State metadata and helpers.</summary>
public static class MascotVisualStateInfo
{
    /// <summary>Number of declared visual states.</summary>
    public const int Count = 10;

    /// <summary>True for states that represent active streaming/working work.</summary>
    public static bool IsStreaming(MascotVisualState state) =>
        state is MascotVisualState.Thinking or MascotVisualState.Working or MascotVisualState.Subagents;

    /// <summary>True for connection-loss or error states.</summary>
    public static bool IsAlert(MascotVisualState state) =>
        state is MascotVisualState.Reconnecting or MascotVisualState.Error;

    /// <summary>Clamped array index for a state.</summary>
    public static int Index(MascotVisualState state)
    {
        int index = (int)state;
        return (uint)index < Count ? index : 0;
    }
}

/// <summary>Color capability selected for mascot output.</summary>
public enum MascotColorMode : byte
{
    /// <summary>24-bit RGB half-block output.</summary>
    TrueColor = 0,

    /// <summary>256-color indexed half-block output.</summary>
    Ansi256 = 1,

    /// <summary>16-color indexed half-block output.</summary>
    Ansi16 = 2,

    /// <summary>Monochrome ASCII ramp output.</summary>
    Ascii = 3,
}

/// <summary>
/// Packed terminal color: zero is terminal default, bit 31 marks RGB24 in the
/// low 24 bits, otherwise a 1-biased palette index sits in bits 8..0. The
/// layout matches the renderer's packed color vocabulary so the host can pass
/// <see cref="Raw" /> straight through without conversion.
/// </summary>
public readonly struct MascotColor : IEquatable<MascotColor>
{
    private const uint RgbFlag = 1u << 31;

    /// <summary>Packed representation.</summary>
    public readonly uint Raw;

    private MascotColor(uint raw) => Raw = raw;

    /// <summary>Terminal-default color.</summary>
    public static MascotColor Default => default;

    /// <summary>Direct 24-bit color.</summary>
    public static MascotColor Rgb(byte r, byte g, byte b) =>
        new(RgbFlag | ((uint)r << 16) | ((uint)g << 8) | b);

    /// <summary>Indexed palette color (0..255).</summary>
    public static MascotColor Indexed(byte index) => new((uint)index + 1u);

    /// <summary>True for the terminal-default color.</summary>
    public bool IsDefault => Raw == 0;

    /// <summary>True for direct RGB24 color.</summary>
    public bool IsRgb => (Raw & RgbFlag) != 0;

    /// <summary>Palette index for an indexed color.</summary>
    public byte Index => (byte)(((Raw & 0x1FFu) - 1u) & 0xFFu);

    /// <summary>Channel bytes for a direct RGB24 color.</summary>
    public (byte R, byte G, byte B) RgbChannels => (
        (byte)((Raw >> 16) & 0xFFu),
        (byte)((Raw >> 8) & 0xFFu),
        (byte)(Raw & 0xFFu));

    /// <inheritdoc />
    public bool Equals(MascotColor other) => Raw == other.Raw;

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is MascotColor other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() => (int)Raw;

    /// <summary>Value equality.</summary>
    public static bool operator ==(MascotColor left, MascotColor right) => left.Equals(right);

    /// <summary>Value inequality.</summary>
    public static bool operator !=(MascotColor left, MascotColor right) => !left.Equals(right);
}

/// <summary>One baked terminal cell: codepoint plus foreground/background color.</summary>
public readonly struct MascotCell : IEquatable<MascotCell>
{
    /// <summary>U+2580 upper half block.</summary>
    public const int UpperHalfBlock = 0x2580;

    /// <summary>U+2584 lower half block.</summary>
    public const int LowerHalfBlock = 0x2584;

    /// <summary>U+2588 full block.</summary>
    public const int FullBlock = 0x2588;

    /// <summary>U+0020 space.</summary>
    public const int Space = 0x20;

    /// <summary>Unicode scalar value.</summary>
    public readonly int Rune;

    /// <summary>Foreground color.</summary>
    public readonly MascotColor Fg;

    /// <summary>Background color.</summary>
    public readonly MascotColor Bg;

    /// <summary>Creates a cell.</summary>
    public MascotCell(int rune, MascotColor fg = default, MascotColor bg = default)
    {
        Rune = rune;
        Fg = fg;
        Bg = bg;
    }

    /// <summary>Blank default-styled cell.</summary>
    public static MascotCell Blank => new(Space, MascotColor.Default, MascotColor.Default);

    /// <summary>Creates a cell from a rune and colors.</summary>
    public static MascotCell FromRune(int rune, MascotColor fg = default, MascotColor bg = default) =>
        new(rune, fg, bg);

    /// <inheritdoc />
    public bool Equals(MascotCell other) =>
        Rune == other.Rune && Fg == other.Fg && Bg == other.Bg;

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is MascotCell other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Rune, Fg.Raw, Bg.Raw);

    /// <summary>Value equality.</summary>
    public static bool operator ==(MascotCell left, MascotCell right) => left.Equals(right);

    /// <summary>Value inequality.</summary>
    public static bool operator !=(MascotCell left, MascotCell right) => !left.Equals(right);
}

/// <summary>Built-in mascot candidates.</summary>
public enum MascotCandidateId : byte
{
    /// <summary>Harbor Seal: seal in a harness with carabiner and approval stamp.</summary>
    HarborSeal = 0,

    /// <summary>Portopus: cyber octopus in a porthole helmet.</summary>
    Portopus = 1,

    /// <summary>Beacon-Buoy: harbor lighthouse buoy with a rotating beam.</summary>
    BeaconBuoy = 2,
}

/// <summary>Candidate metadata and fixed-width footer glyph fallbacks.</summary>
public static class MascotCandidates
{
    /// <summary>Width of every candidate footer glyph row in cells.</summary>
    public const int FooterWidth = 8;

    /// <summary>Candidate count.</summary>
    public const int Count = 3;

    /// <summary>Human-readable candidate name.</summary>
    public static string Name(MascotCandidateId candidate) => candidate switch
    {
        MascotCandidateId.Portopus => "Portopus",
        MascotCandidateId.BeaconBuoy => "Beacon-Buoy",
        _ => "Harbor Seal",
    };

    /// <summary>Caption shown beside the approval stamp when the state is Approval.</summary>
    public static string ApprovalCaption(MascotCandidateId candidate) => candidate switch
    {
        MascotCandidateId.Portopus => "OCTO APPROVED",
        MascotCandidateId.BeaconBuoy => "BUOY CLEARED",
        _ => "SEAL OF APPROVAL",
    };

    /// <summary>Parses a known candidate wire name.</summary>
    public static bool TryParse(string? raw, out MascotCandidateId candidate)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            candidate = MascotCandidateId.HarborSeal;
            return false;
        }

        ReadOnlySpan<char> value = raw.AsSpan().Trim();
        if (value.Equals("seal".AsSpan(), StringComparison.OrdinalIgnoreCase)
            || value.Equals("harbor-seal".AsSpan(), StringComparison.OrdinalIgnoreCase)
            || value.Equals("harborseal".AsSpan(), StringComparison.OrdinalIgnoreCase))
        {
            candidate = MascotCandidateId.HarborSeal;
            return true;
        }

        if (value.Equals("portopus".AsSpan(), StringComparison.OrdinalIgnoreCase)
            || value.Equals("octopus".AsSpan(), StringComparison.OrdinalIgnoreCase))
        {
            candidate = MascotCandidateId.Portopus;
            return true;
        }

        if (value.Equals("beacon".AsSpan(), StringComparison.OrdinalIgnoreCase)
            || value.Equals("beacon-buoy".AsSpan(), StringComparison.OrdinalIgnoreCase)
            || value.Equals("beaconbuoy".AsSpan(), StringComparison.OrdinalIgnoreCase)
            || value.Equals("buoy".AsSpan(), StringComparison.OrdinalIgnoreCase))
        {
            candidate = MascotCandidateId.BeaconBuoy;
            return true;
        }

        candidate = MascotCandidateId.HarborSeal;
        return false;
    }

    /// <summary>Parses a candidate wire name; unknown or empty defaults to Harbor Seal.</summary>
    public static MascotCandidateId Parse(string? raw) =>
        TryParse(raw, out MascotCandidateId candidate) ? candidate : MascotCandidateId.HarborSeal;

    /// <summary>Fixed 8-cell Unicode footer glyph for a candidate and state.</summary>
    public static string FooterGlyph(MascotCandidateId candidate, MascotVisualState state) => candidate switch
    {
        MascotCandidateId.Portopus => state switch
        {
            MascotVisualState.Approval => "~[◎_◎]~ ",
            MascotVisualState.Sleep => "~[-_-]~ ",
            _ => "~[•_•]~ ",
        },
        MascotCandidateId.BeaconBuoy => state switch
        {
            MascotVisualState.Approval or MascotVisualState.Reconnecting or MascotVisualState.Error => "[!_!]   ",
            _ => "[(•_•)] ",
        },
        _ => state switch
        {
            MascotVisualState.Approval => "( ■ᴥ■ ) ",
            MascotVisualState.Sleep => "( -ᴥ- )z",
            _ => "( •ᴥ• ) ",
        },
    };

    /// <summary>Fixed 8-cell pure-ASCII footer glyph for a candidate and state.</summary>
    public static string FooterAsciiGlyph(MascotCandidateId candidate, MascotVisualState state) => candidate switch
    {
        MascotCandidateId.Portopus => state switch
        {
            MascotVisualState.Approval => "~[O_O]~ ",
            MascotVisualState.Sleep => "~[-_-]~ ",
            _ => "~[o_o]~ ",
        },
        MascotCandidateId.BeaconBuoy => state switch
        {
            MascotVisualState.Approval or MascotVisualState.Reconnecting or MascotVisualState.Error => "[!_!]   ",
            _ => "[(o_o)] ",
        },
        _ => state switch
        {
            MascotVisualState.Approval => "( O.O ) ",
            MascotVisualState.Sleep => "( -.- )z",
            MascotVisualState.Error or MascotVisualState.Reconnecting => "( x.x ) ",
            _ => "( o.o ) ",
        },
    };

    /// <summary>
    /// Copies the fixed 8-cell footer row into <paramref name="destination" />,
    /// padding with spaces if the buffer is wide enough. Allocation-free.
    /// </summary>
    public static int WriteFooter(
        Span<char> destination,
        MascotCandidateId candidate,
        MascotVisualState state,
        bool ascii = false)
    {
        string glyph = ascii
            ? FooterAsciiGlyph(candidate, state)
            : FooterGlyph(candidate, state);
        int width = Math.Min(FooterWidth, destination.Length);
        ReadOnlySpan<char> source = glyph.AsSpan();
        for (int i = 0; i < width; i++)
        {
            destination[i] = (uint)i < (uint)source.Length ? source[i] : ' ';
        }

        return width;
    }
}

/// <summary>Brand palette and state accent derivation.</summary>
public static class MascotPalette
{
    /// <summary>Threshold above which cache hit ratio promotes the rim to emerald.</summary>
    public const float CacheBoostThreshold = 0.85f;

    /// <summary>Obsidian background.</summary>
    public static readonly MascotColor Obsidian = MascotColor.Rgb(0x07, 0x0B, 0x12);

    /// <summary>Cyan streaming accent.</summary>
    public static readonly MascotColor Cyan = MascotColor.Rgb(0x38, 0xBD, 0xF8);

    /// <summary>Amber approval accent.</summary>
    public static readonly MascotColor Amber = MascotColor.Rgb(0xF5, 0x9E, 0x0B);

    /// <summary>Emerald success/cache accent.</summary>
    public static readonly MascotColor Emerald = MascotColor.Rgb(0x10, 0xB9, 0x81);

    /// <summary>Red reconnect/error accent.</summary>
    public static readonly MascotColor Red = MascotColor.Rgb(0xEF, 0x44, 0x44);

    /// <summary>Soft white text accent.</summary>
    public static readonly MascotColor White = MascotColor.Rgb(0xE2, 0xE8, 0xF0);

    /// <summary>Muted sleep accent.</summary>
    public static readonly MascotColor Muted = MascotColor.Rgb(0x64, 0x74, 0x8B);

    /// <summary>Rim light color for a state, with emerald override for high cache hit ratio.</summary>
    public static MascotColor RimColor(MascotVisualState state, float cacheHitRatio = 0f)
    {
        if (state is MascotVisualState.Reconnecting or MascotVisualState.Error)
        {
            return Red;
        }

        if (state == MascotVisualState.Approval)
        {
            return Amber;
        }

        if (state == MascotVisualState.Success || cacheHitRatio > CacheBoostThreshold)
        {
            return Emerald;
        }

        if (MascotVisualStateInfo.IsStreaming(state) || state == MascotVisualState.Boop)
        {
            return Cyan;
        }

        return state == MascotVisualState.Sleep ? Muted : White;
    }
}

/// <summary>Environment-driven mascot settings with injectable lookup for tests.</summary>
public static class MascotEnvironment
{
    /// <summary>Reduced-motion environment variable.</summary>
    public const string ReducedMotionVariable = "HARBOR_REDUCED_MOTION";

    /// <summary>Force ASCII output environment variable.</summary>
    public const string AsciiVariable = "HARBOR_MASCOT_ASCII";

    /// <summary>Built-in mascot candidate selection environment variable.</summary>
    public const string CandidateVariable = "HARBOR_MASCOT_CANDIDATE";

    /// <summary>Resolves the selected built-in candidate from an injectable environment lookup.</summary>
    public static MascotCandidateId ResolveCandidate(Func<string, string?>? lookup = null)
    {
        Func<string, string?> get = lookup ?? Environment.GetEnvironmentVariable;
        return MascotCandidates.Parse(get(CandidateVariable));
    }

    /// <summary>Resolving reduced motion from an injectable environment lookup.</summary>
    public static bool ResolveReducedMotion(Func<string, string?>? lookup = null)
    {
        Func<string, string?> get = lookup ?? Environment.GetEnvironmentVariable;
        string? raw = get(ReducedMotionVariable);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        ReadOnlySpan<char> value = raw.AsSpan().Trim();
        return !(value.Equals("0".AsSpan(), StringComparison.OrdinalIgnoreCase)
            || value.Equals("false".AsSpan(), StringComparison.OrdinalIgnoreCase)
            || value.Equals("off".AsSpan(), StringComparison.OrdinalIgnoreCase)
            || value.Equals("no".AsSpan(), StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Detects the color mode from TERM/COLORTERM/NO_COLOR-style values.</summary>
    public static MascotColorMode DetectColorMode(Func<string, string?>? lookup = null)
    {
        Func<string, string?> get = lookup ?? Environment.GetEnvironmentVariable;
        string? ascii = get(AsciiVariable);
        if (!string.IsNullOrEmpty(ascii) && !IsFalsy(ascii))
        {
            return MascotColorMode.Ascii;
        }

        if (!string.IsNullOrEmpty(get("NO_COLOR")))
        {
            return MascotColorMode.Ascii;
        }

        string? term = get("TERM");
        if (string.Equals(term, "dumb", StringComparison.OrdinalIgnoreCase))
        {
            return MascotColorMode.Ascii;
        }

        string? colorTerm = get("COLORTERM");
        if (colorTerm is not null
            && (colorTerm.Contains("truecolor", StringComparison.OrdinalIgnoreCase)
                || colorTerm.Contains("24bit", StringComparison.OrdinalIgnoreCase)))
        {
            return MascotColorMode.TrueColor;
        }

        return term?.Contains("256color", StringComparison.OrdinalIgnoreCase) == true
            ? MascotColorMode.Ansi256
            : MascotColorMode.Ansi16;
    }

    private static bool IsFalsy(string value)
    {
        ReadOnlySpan<char> trimmed = value.AsSpan().Trim();
        return trimmed.Equals("0".AsSpan(), StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("false".AsSpan(), StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("off".AsSpan(), StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("no".AsSpan(), StringComparison.OrdinalIgnoreCase);
    }
}
