using System.Text;
using CSharpFunctionalExtensions;
using Harbor.Tui.CellForge.Brand;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.Rendering;

namespace Harbor.Tui.CellForge.Mascot;

/// <summary>Mascot animation states supported by custom packs.</summary>
public enum MascotPackState : byte
{
    Idle = 0,
    Thinking = 1,
    Working = 2,
    Approval = 3,
    Subagents = 4,
    Reconnecting = 5,
    Error = 6,
    Sleep = 7,
    Boop = 8,
}

/// <summary>Hard limits mirrored from the config parser before frames are baked.</summary>
public static class MascotBakeLimits
{
    public const int StateCount = 9;
    public const int MaxFramesPerState = 32;
    public const int MaxTotalFrames = 192;
    public const int MaxRowsPerFrame = 16;
    public const int MaxColumnsPerFrame = 40;
    public const int MinFps = 1;
    public const int MaxFps = 30;
    public const int MaxNameLength = 64;
    public const int MaxFooterGlyphs = 4;
    public const int MaxFooterGlyphLength = 16;
    public const int MaxQuipLength = 140;
}

/// <summary>Palette override colors parsed for a pack.</summary>
public readonly record struct MascotPalette(PackedColor Primary, PackedColor Accent, PackedColor Body)
{
    public static MascotPalette Default => new(
        PackedColor.Rgb(0x38, 0xBD, 0xF8),
        PackedColor.Rgb(0xF5, 0x9E, 0x0B),
        PackedColor.Rgb(0xE2, 0xE8, 0xF0));
}

/// <summary>Light override direction and intensity.</summary>
public readonly record struct MascotLight(string Direction, double Intensity)
{
    public static MascotLight Default => new("top-left", 0.6);
}

/// <summary>Input frame from a pack adapter before baking.</summary>
public sealed class MascotFrameSpec
{
    public IReadOnlyList<string> Lines { get; init; } = Array.Empty<string>();
    public IReadOnlyDictionary<string, string> Colors { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);
}

/// <summary>Input state animation from a pack adapter before baking.</summary>
public sealed class MascotStateSpec
{
    public MascotPackState State { get; init; } = MascotPackState.Idle;
    public int Fps { get; init; } = 6;
    public IReadOnlyList<MascotFrameSpec> Frames { get; init; } = Array.Empty<MascotFrameSpec>();
}

/// <summary>Unbaked custom mascot pack input supplied by the composition root.</summary>
public sealed class MascotPackSpec
{
    public string Id { get; init; } = MascotPack.BuiltInId;
    public string Name { get; init; } = "Harbor";
    public IReadOnlyList<string> FooterGlyphs { get; init; } = Array.Empty<string>();
    public string Preset { get; init; } = string.Empty;
    public string PalettePrimaryHex { get; init; } = string.Empty;
    public string PaletteAccentHex { get; init; } = string.Empty;
    public string PaletteBodyHex { get; init; } = string.Empty;
    public string LightDirection { get; init; } = string.Empty;
    public double LightIntensity { get; init; } = -1;
    public IReadOnlyList<MascotStateSpec> States { get; init; } = Array.Empty<MascotStateSpec>();
    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, IReadOnlyList<string>>> Quips { get; init; } =
        new Dictionary<string, IReadOnlyDictionary<string, IReadOnlyList<string>>>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Optional bounded custom SDF model; when present the pack renders through the 3D engine.</summary>
    public MascotSdfModel? SdfModel { get; init; }
}

/// <summary>Baked, immutable mascot pack ready for zero-allocation frame lookup.</summary>
public sealed class MascotPack
{
    /// <summary>Selection id for the built-in mascot.</summary>
    public const string BuiltInId = "builtin";

    private static readonly MascotCanvasTrack[] BuiltInTracks = Array.Empty<MascotCanvasTrack>();
    private static readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, IReadOnlyList<string>>> NoQuips =
        new Dictionary<string, IReadOnlyDictionary<string, IReadOnlyList<string>>>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Built-in mascot selection; legacy cat rendering stays untouched.</summary>
    public static MascotPack BuiltIn { get; } = new(
        BuiltInId,
        "Harbor",
        ["( ^..^ )", "( -..- )"],
        isBuiltIn: true,
        BuiltInTracks,
        NoQuips);

    private static readonly Lazy<MascotPack> SealPack = new(() => new MascotPack(
        "seal",
        "Harbor Seal",
        ["( •ᴥ• )", "( -ᴥ- )"],
        isBuiltIn: false,
        BuiltInMascotPresets.Build("seal", MascotPalette.Default, MascotLight.Default),
        NoQuips,
        MascotCandidateId.HarborSeal));

    private static readonly Lazy<MascotPack> PortopusPack = new(() => new MascotPack(
        "portopus",
        "Portopus",
        ["~[•_•]~", "~[-_-]~"],
        isBuiltIn: false,
        BuiltInMascotPresets.Build("portopus", MascotPalette.Default, MascotLight.Default),
        NoQuips,
        MascotCandidateId.Portopus));

    private static readonly Lazy<MascotPack> BeaconPack = new(() => new MascotPack(
        "beacon",
        "Beacon-Buoy",
        ["[(•_•)]", "[!_!]"],
        isBuiltIn: false,
        BuiltInMascotPresets.Build("beacon", MascotPalette.Default, MascotLight.Default),
        NoQuips,
        MascotCandidateId.BeaconBuoy));

    private static readonly Lazy<MascotPack> BosunCatPack = new(() => new MascotPack(
        "bosun-cat",
        "Bosun Cat",
        ["(=•ω•=)", "(=-ω-=)"],
        isBuiltIn: false,
        BuiltInMascotPresets.Build("bosun-cat", MascotPalette.Default, MascotLight.Default),
        NoQuips,
        MascotCandidateId.BosunCat));

    private static readonly Lazy<MascotPack> HermitShellPack = new(() => new MascotPack(
        "hermit-shell",
        "Hermit Shell",
        ["(◕(oo)◕)", "(◡(oo)◡)"],
        isBuiltIn: false,
        BuiltInMascotPresets.Build("hermit-shell", MascotPalette.Default, MascotLight.Default),
        NoQuips,
        MascotCandidateId.HermitShell));

    /// <summary>Legacy half-block seal preset; kept selectable but no longer the default.</summary>
    public static MascotPack Seal => SealPack.Value;

    /// <summary>Portopus preset used when the Portopus candidate is selected.</summary>
    public static MascotPack Portopus => PortopusPack.Value;

    /// <summary>Beacon-Buoy preset used when the Beacon-Buoy candidate is selected.</summary>
    public static MascotPack BeaconBuoy => BeaconPack.Value;

    /// <summary>Bosun Cat pixel/canvas preset.</summary>
    public static MascotPack BosunCat => BosunCatPack.Value;

    /// <summary>Hermit Shell pixel/canvas preset.</summary>
    public static MascotPack HermitShell => HermitShellPack.Value;

    /// <summary>English names of built-in candidates offered by settings.</summary>
    public static readonly IReadOnlyList<string> CandidateChoices =
        ["portopus", "beacon", "bosun-cat", "hermit-shell", "seal"];

    /// <summary>Built-in 3D candidate preset for a candidate id.</summary>
    public static MascotPack ForCandidate(MascotCandidateId candidate) => candidate switch
    {
        MascotCandidateId.Portopus => Portopus,
        MascotCandidateId.BeaconBuoy => BeaconBuoy,
        MascotCandidateId.BosunCat => BosunCat,
        MascotCandidateId.HermitShell => HermitShell,
        MascotCandidateId.HarborSeal => Seal,
        _ => Portopus,
    };

    /// <summary>Resolves a named built-in candidate; unknown names fall back to the Portopus default.</summary>
    public static MascotPack ForCandidateName(string? name) => name?.Trim().ToLowerInvariant() switch
    {
        "portopus" or "octopus" or "portopus-3d" => Portopus,
        "beacon" or "beacon-buoy" or "beaconbuoy" or "buoy" => BeaconBuoy,
        "bosun-cat" or "bosuncat" or "bosun" => BosunCat,
        "hermit-shell" or "hermitshell" or "hermit" => HermitShell,
        "seal" or "harbor-seal" or "harborseal" => Seal,
        _ => Portopus,
    };

    /// <summary>True when this pack selects the procedural 3D SDF engine (built-in candidate or custom SDF model).</summary>
    public bool IsThreeD { get; }

    /// <summary>Optional bounded custom SDF model; non-null implies <see cref="IsThreeD" />.</summary>
    public MascotSdfModel? SdfModel { get; }

    /// <summary>Built-in candidate rendered by the 3D engine when <see cref="IsThreeD"/>.</summary>
    public MascotCandidateId ThreeDCandidate { get; }

    /// <summary>Stable pack id (file name without extension or <c>builtin</c>).</summary>
    public string Id { get; }

    /// <summary>Display name.</summary>
    public string Name { get; }

    /// <summary>Compact footer glyphs.</summary>
    public IReadOnlyList<string> FooterGlyphs { get; }

    /// <summary>True for the built-in cat/3D path.</summary>
    public bool IsBuiltIn { get; }

    /// <summary>Tracks indexed by <see cref="MascotPackState"/>.</summary>
    public MascotCanvasTrack[] Tracks { get; }

    /// <summary>Locale-keyed custom quip phrases.</summary>
    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, IReadOnlyList<string>>> Quips { get; }

    private MascotPack(
        string id,
        string name,
        IReadOnlyList<string> footerGlyphs,
        bool isBuiltIn,
        MascotCanvasTrack[] tracks,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, IReadOnlyList<string>>> quips,
        MascotCandidateId? threeDCandidate = null,
        MascotSdfModel? sdfModel = null)
    {
        Id = id;
        Name = name;
        FooterGlyphs = footerGlyphs;
        IsBuiltIn = isBuiltIn;
        Tracks = tracks;
        Quips = quips;
        SdfModel = sdfModel;
        ThreeDCandidate = threeDCandidate ?? MascotCandidateId.Portopus;
        IsThreeD = threeDCandidate.HasValue || sdfModel is not null;
    }

    internal static MascotPack Create(
        string id,
        string name,
        IReadOnlyList<string> footerGlyphs,
        MascotCanvasTrack[] tracks,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, IReadOnlyList<string>>> quips,
        MascotSdfModel? sdfModel = null) =>
        new(id, name, footerGlyphs, isBuiltIn: false, tracks, quips, sdfModel: sdfModel);

    /// <summary>Returns the baked track for <paramref name="state"/>, or null when absent.</summary>
    public MascotCanvasTrack? TrackFor(MascotPackState state)
    {
        int index = (int)state;
        return (uint)index < (uint)Tracks.Length ? Tracks[index] : null;
    }

    /// <summary>Deterministic footer glyph for the given millisecond timestamp.</summary>
    public string FooterGlyphAt(long nowMs)
    {
        if (FooterGlyphs.Count == 0)
        {
            return string.Empty;
        }

        if (FooterGlyphs.Count == 1 || nowMs < 0)
        {
            return FooterGlyphs[0];
        }

        int index = (int)((nowMs / 500) % FooterGlyphs.Count);
        return FooterGlyphs[index];
    }
}

/// <summary>Converts a validated pack input into baked frames exactly once.</summary>
public static class MascotPackBaker
{
    /// <summary>Bakes <paramref name="spec"/>, enforcing every size and frame limit.</summary>
    public static Result<MascotPack> Bake(MascotPackSpec spec)
    {
        if (spec is null)
            return Result.Failure<MascotPack>("mascot pack spec is null");

        string id = (spec.Id ?? string.Empty).Trim();
        string name = (spec.Name ?? string.Empty).Trim();
        if (id.Length == 0) return Result.Failure<MascotPack>("mascot pack id is empty");
        if (name.Length == 0) return Result.Failure<MascotPack>("mascot pack name is empty");
        if (name.Length > MascotBakeLimits.MaxNameLength)
            return Result.Failure<MascotPack>($"mascot pack name exceeds {MascotBakeLimits.MaxNameLength} characters");

        var footerGlyphs = new List<string>();
        if (spec.FooterGlyphs.Count > MascotBakeLimits.MaxFooterGlyphs)
            return Result.Failure<MascotPack>($"mascot pack exceeds {MascotBakeLimits.MaxFooterGlyphs} footer glyphs");
        foreach (string glyphRaw in spec.FooterGlyphs)
        {
            string glyph = (glyphRaw ?? string.Empty).Trim();
            if (glyph.Length == 0 || glyph.Length > MascotBakeLimits.MaxFooterGlyphLength)
                return Result.Failure<MascotPack>("mascot footer glyph length is outside limits");
            footerGlyphs.Add(glyph);
        }

        MascotPalette palette = ReadPalette(spec, out string? paletteError);
        if (paletteError is not null)
            return Result.Failure<MascotPack>(paletteError);
        MascotLight light = ReadLight(spec, out string? lightError);
        if (lightError is not null)
            return Result.Failure<MascotPack>(lightError);

        string preset = (spec.Preset ?? string.Empty).Trim().ToLowerInvariant();
        if (preset.Length > 0 && preset is not ("seal" or "portopus" or "beacon" or "bosun-cat" or "hermit-shell" or "builtin"))
            return Result.Failure<MascotPack>($"unknown mascot preset '{spec.Preset}'");

        MascotCanvasTrack[] tracks;
        if (preset.Length > 0)
        {
            tracks = BuiltInMascotPresets.Build(preset, palette, light);
        }
        else
        {
            tracks = new MascotCanvasTrack[MascotBakeLimits.StateCount];
        }

        int totalFrames = 0;
        for (int i = 0; i < tracks.Length; i++)
        {
            MascotCanvasTrack? track = tracks[i];
            if (track is not null)
                totalFrames += track.Frames.Length;
        }

        var custom = new bool[MascotBakeLimits.StateCount];
        foreach (MascotStateSpec state in spec.States)
        {
            int stateIndex = (int)state.State;
            if ((uint)stateIndex >= (uint)MascotBakeLimits.StateCount)
                return Result.Failure<MascotPack>("mascot state index is out of range");
            if (state.Frames.Count == 0 || state.Frames.Count > MascotBakeLimits.MaxFramesPerState)
                return Result.Failure<MascotPack>(
                    $"mascot state '{state.State}' must have 1-{MascotBakeLimits.MaxFramesPerState} frames");
            if (state.Fps < MascotBakeLimits.MinFps || state.Fps > MascotBakeLimits.MaxFps)
                return Result.Failure<MascotPack>(
                    $"mascot state '{state.State}' fps must be {MascotBakeLimits.MinFps}-{MascotBakeLimits.MaxFps}");

            var frames = new MascotCanvasFrame[state.Frames.Count];
            for (int i = 0; i < state.Frames.Count; i++)
            {
                Result<MascotCanvasFrame> baked = BakeFrame(state.Frames[i], palette, light);
                if (baked.IsSuccess)
                    frames[i] = baked.Value;
                else
                    return baked.ConvertFailure<MascotPack>();
            }

            if (custom[stateIndex])
                return Result.Failure<MascotPack>($"mascot state '{state.State}' is declared twice");
            custom[stateIndex] = true;

            if (tracks[stateIndex] is { } oldTrack)
                totalFrames -= oldTrack.Frames.Length;
            totalFrames += frames.Length;
            if (totalFrames > MascotBakeLimits.MaxTotalFrames)
                return Result.Failure<MascotPack>(
                    $"mascot pack exceeds {MascotBakeLimits.MaxTotalFrames} total frames");

            tracks[stateIndex] = new MascotCanvasTrack(StateName(state.State), state.Fps, frames);
        }

        if (footerGlyphs.Count == 0)
        {
            footerGlyphs.Add(preset switch
            {
                "portopus" => "~[•_•]~",
                "beacon" => "[(•_•)]",
                "bosun-cat" => "(=•ω•=)",
                "hermit-shell" => "(◕(oo)◕)",
                _ => "( •ᴥ• )",
            });
        }

        var quips = new Dictionary<string, IReadOnlyDictionary<string, IReadOnlyList<string>>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (locale, events) in spec.Quips)
        {
            var copied = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
            foreach (var (evt, phrases) in events)
            {
                copied[evt] = phrases;
            }
            quips[locale] = copied;
        }

        return Result.Success(MascotPack.Create(id, name, footerGlyphs, tracks, quips, spec.SdfModel));
    }

    private static MascotPalette ReadPalette(MascotPackSpec spec, out string? error)
    {
        error = null;
        MascotPalette defaults = MascotPalette.Default;
        PackedColor primary = ParseHex(spec.PalettePrimaryHex, defaults.Primary, ref error, "palette.primary");
        PackedColor accent = ParseHex(spec.PaletteAccentHex, defaults.Accent, ref error, "palette.accent");
        PackedColor body = ParseHex(spec.PaletteBodyHex, defaults.Body, ref error, "palette.body");
        return new MascotPalette(primary, accent, body);
    }

    private static MascotLight ReadLight(MascotPackSpec spec, out string? error)
    {
        error = null;
        string direction = string.IsNullOrWhiteSpace(spec.LightDirection) ? MascotLight.Default.Direction : spec.LightDirection.Trim().ToLowerInvariant();
        if (direction is not ("top-left" or "top" or "top-right" or "left" or "right" or "none"))
            error = $"unknown light direction '{spec.LightDirection}'";
        double intensity = spec.LightIntensity < 0 ? MascotLight.Default.Intensity : spec.LightIntensity;
        if (double.IsNaN(intensity) || intensity < 0 || intensity > 1)
            error ??= "light intensity must be between 0 and 1";
        return new MascotLight(direction, intensity);
    }

    private static PackedColor ParseHex(string? raw, PackedColor fallback, ref string? error, string field)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return fallback;
        if (!TryParseHex(raw, out PackedColor color))
        {
            error ??= $"{field} must be #RRGGBB";
            return fallback;
        }
        return color;
    }

    private static bool TryParseHex(string raw, out PackedColor color)
    {
        color = default;
        string value = raw.Trim();
        if (value.Length != 7 || value[0] != '#')
            return false;
        for (int i = 1; i < value.Length; i++)
        {
            if (!Uri.IsHexDigit(value[i]))
                return false;
        }

        int rgb = int.Parse(value.AsSpan(1), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture);
        color = PackedColor.Rgb((byte)((rgb >> 16) & 0xFF), (byte)((rgb >> 8) & 0xFF), (byte)(rgb & 0xFF));
        return true;
    }

    private static Result<MascotCanvasFrame> BakeFrame(MascotFrameSpec spec, MascotPalette palette, MascotLight light)
    {
        if (spec is null || spec.Lines.Count == 0)
            return Result.Failure<MascotCanvasFrame>("mascot frame has no lines");
        if (spec.Lines.Count > MascotBakeLimits.MaxRowsPerFrame)
            return Result.Failure<MascotCanvasFrame>($"mascot frame exceeds {MascotBakeLimits.MaxRowsPerFrame} rows");

        var colorByRune = new Dictionary<int, PackedColor>();
        foreach (var (token, hex) in spec.Colors)
        {
            if (!TryParseHex(hex, out PackedColor color))
                return Result.Failure<MascotCanvasFrame>($"mascot frame color '{hex}' must be #RRGGBB");
            if (Rune.DecodeFromUtf16(token.AsSpan(), out Rune rune, out _) == System.Buffers.OperationStatus.Done)
                colorByRune[rune.Value] = color;
        }

        int width = 0;
        int height = spec.Lines.Count;
        var decoded = new List<Rune>[height];
        for (int y = 0; y < height; y++)
        {
            string line = spec.Lines[y] ?? string.Empty;
            if (line.Length > MascotBakeLimits.MaxColumnsPerFrame)
                return Result.Failure<MascotCanvasFrame>(
                    $"mascot frame row exceeds {MascotBakeLimits.MaxColumnsPerFrame} columns");
            var runes = new List<Rune>(line.Length);
            foreach (Rune rune in line.EnumerateRunes())
            {
                runes.Add(rune);
            }
            decoded[y] = runes;
            if (runes.Count > width)
                width = runes.Count;
        }

        if (width > MascotBakeLimits.MaxColumnsPerFrame)
            return Result.Failure<MascotCanvasFrame>(
                $"mascot frame exceeds {MascotBakeLimits.MaxColumnsPerFrame} columns");

        var cells = new MascotCanvasCell[width * height];
        for (int y = 0; y < height; y++)
        {
            List<Rune> runes = decoded[y];
            for (int x = 0; x < width; x++)
            {
                Rune rune = x < runes.Count ? runes[x] : new Rune(' ');
                PackedColor color = colorByRune.TryGetValue(rune.Value, out PackedColor mapped)
                    ? mapped
                    : (x + y) % 2 == 0 ? palette.Primary : palette.Body;
                if (rune.Value == (int)' ')
                    color = palette.Body;
                else
                    color = ApplyLight(color, x, y, width, height, light);
                cells[(y * width) + x] = new MascotCanvasCell(rune, color);
            }
        }

        return Result.Success(new MascotCanvasFrame(width, height, cells));
    }

    internal static PackedColor ApplyLight(PackedColor color, int x, int y, int width, int height, MascotLight light)
    {
        if (string.Equals(light.Direction, "none", StringComparison.Ordinal) || light.Intensity <= 0)
            return color;
        (byte r, byte g, byte b) = color.RgbChannels;
        double nx = width <= 1 ? 0.5 : x / (double)(width - 1);
        double ny = height <= 1 ? 0.5 : y / (double)(height - 1);
        double directional = light.Direction switch
        {
            "top" => 1.0 - ny,
            "top-right" => ((nx + (1.0 - ny)) * 0.5),
            "left" => 1.0 - nx,
            "right" => nx,
            _ => ((1.0 - nx) + (1.0 - ny)) * 0.5,
        };
        double factor = 0.65 + (0.55 * directional * light.Intensity);
        return PackedColor.Rgb(
            (byte)Math.Clamp(Math.Round(r * factor), 0, 255),
            (byte)Math.Clamp(Math.Round(g * factor), 0, 255),
            (byte)Math.Clamp(Math.Round(b * factor), 0, 255));
    }

    internal static string StateName(MascotPackState state)
    {
        switch (state)
        {
            case MascotPackState.Idle: return "idle";
            case MascotPackState.Thinking: return "thinking";
            case MascotPackState.Working: return "working";
            case MascotPackState.Approval: return "approval";
            case MascotPackState.Subagents: return "subagents";
            case MascotPackState.Reconnecting: return "reconnecting";
            case MascotPackState.Error: return "error";
            case MascotPackState.Sleep: return "sleep";
            case MascotPackState.Boop: return "boop";
        }

        return "idle";
    }
}

/// <summary>Fallback half-block art for the three built-in presets; used by custom preset overrides.</summary>
internal static class BuiltInMascotPresets
{
    private static readonly MascotPackState[] AllStates =
    [
        MascotPackState.Idle, MascotPackState.Thinking, MascotPackState.Working,
        MascotPackState.Approval, MascotPackState.Subagents, MascotPackState.Reconnecting,
        MascotPackState.Error, MascotPackState.Sleep, MascotPackState.Boop,
    ];

    public static MascotCanvasTrack[] Build(string preset, MascotPalette palette, MascotLight light)
    {
        var tracks = new MascotCanvasTrack[MascotBakeLimits.StateCount];
        foreach (MascotPackState state in AllStates)
        {
            string[] lines = LinesFor(preset, state);
            var frames = new List<MascotCanvasFrame>(2);
            for (int f = 0; f < 2; f++)
            {
                string[] frameLines = lines;
                if (f == 1)
                {
                    frameLines = (string[])lines.Clone();
                    frameLines[frameLines.Length - 1] = frameLines[frameLines.Length - 1].Replace('▄', '▀');
                }
                MascotCanvasFrame frame = BuildFrame(preset, state, frameLines, palette, light);
                frames.Add(frame);
            }
            tracks[(int)state] = new MascotCanvasTrack(MascotPackBaker.StateName(state), FpsFor(state), frames.ToArray());
        }

        return tracks;
    }

    private static int FpsFor(MascotPackState state) => state switch
    {
        MascotPackState.Sleep => 2,
        MascotPackState.Idle => 3,
        MascotPackState.Working => 6,
        MascotPackState.Reconnecting => 8,
        MascotPackState.Boop => 10,
        _ => 4,
    };

    private static string[] LinesFor(string preset, MascotPackState state) => preset switch
    {
        "portopus" => state switch
        {
            MascotPackState.Approval => ["  ▄▄▄▄▄▄  ", " █ ◎  ◎ █ ", " █─┬──┬─█ ", "  ~[✓]~   "],
            MascotPackState.Error => ["  ▄▄▄▄▄▄  ", " █ ×  × █ ", " █─┬──┬─█ ", "  ~[!]~   "],
            MascotPackState.Boop => ["  ▄▄▄▄▄▄  ", " █ ^  ^ █ ", " █─┬──┬─█ ", "  ~[♥]~   "],
            _ => ["  ▄▄▄▄▄▄  ", " █ •  • █ ", " █─┬──┬─█ ", "  ~[ ]~   "],
        },
        "beacon" => state switch
        {
            MascotPackState.Approval => ["  ╔════╗  ", "  ║ !  ! ║  ", "  ╚═╦══╝  ", "  ~~[#]~~ "],
            MascotPackState.Reconnecting => ["  ╔════╗  ", "  ║ ◉  ◉ ║  ", "  ╚═╦══╝  ", "  ~~[!]~~ "],
            MascotPackState.Error => ["  ╔════╗  ", "  ║ ×  × ║  ", "  ╚═╦══╝  ", "  ~~[ ]~~ "],
            _ => ["  ╔════╗  ", "  ║ •  • ║  ", "  ╚═╦══╝  ", "  ~~[ ]~~ "],
        },
        "bosun-cat" => state switch
        {
            MascotPackState.Approval => ["  /\\_/\\  ", " ( ★  ★ )", " (  ω  )", "  (=✧=) "],
            MascotPackState.Sleep => ["  /\\_/\\  ", " ( -  - )", " (  ω  )", "  ( z ) "],
            MascotPackState.Boop => ["  /\\_/\\  ", " ( ^  ^ )", " (  ω  )", "  ( ♥ ) "],
            MascotPackState.Error => ["  /\\_/\\  ", " ( ×  × )", " (  ω  )", "  ( ! ) "],
            _ => ["  /\\_/\\  ", " ( •  • )", " (  ω  )", "  ( = ) "],
        },
        "hermit-shell" => state switch
        {
            MascotPackState.Approval => ["  /---\\  ", " ( ◉  ◉ )", " (  ω  )", "  \\---/ "],
            MascotPackState.Sleep => ["  /---\\  ", " ( -  - )", " (  ω  )", "  \\-z-/ "],
            MascotPackState.Boop => ["  /---\\  ", " ( ^  ^ )", " (  ω  )", "  \\-♥-/ "],
            MascotPackState.Error => ["  /---\\  ", " ( ×  × )", " (  ω  )", "  \\-!-/ "],
            _ => ["  /---\\  ", " ( •  • )", " (  ω  )", "  \\---/ "],
        },
        _ => state switch
        {
            MascotPackState.Approval => ["  ▄▄▄▄▄▄  ", " █ ★  ★ █ ", " █ SEAL █ ", "  ▀▀▀▀▀▀  "],
            MascotPackState.Error => ["  ▄▄▄▄▄▄  ", " █ ×  × █ ", " █  ~~  █ ", "  ▀▀▀▀▀▀  "],
            MascotPackState.Sleep => ["  ▄▄▄▄▄▄  ", " █ -  - █ ", " █  zz  █ ", "  ▀▀▀▀▀▀  "],
            MascotPackState.Boop => ["  ▄▄▄▄▄▄  ", " █ ^  ^ █ ", " █  ♥♥  █ ", "  ▀▀▀▀▀▀  "],
            _ => ["  ▄▄▄▄▄▄  ", " █ ●  ● █ ", " █  ᴥ   █ ", "  ▀▀▀▀▀▀  "],
        },
    };

    private static MascotCanvasFrame BuildFrame(
        string preset,
        MascotPackState state,
        string[] lines,
        MascotPalette palette,
        MascotLight light)
    {
        int width = 0;
        foreach (string line in lines)
        {
            int count = line.EnumerateRunes().Count();
            if (count > width)
                width = count;
        }

        int height = lines.Length;
        var cells = new MascotCanvasCell[width * height];
        for (int y = 0; y < height; y++)
        {
            int x = 0;
            foreach (Rune rune in lines[y].EnumerateRunes())
            {
                PackedColor color = RuneColor(rune, preset, state, palette);
                cells[(y * width) + x] = new MascotCanvasCell(rune, MascotPackBaker.ApplyLight(color, x, y, width, height, light));
                x++;
            }
            for (; x < width; x++)
            {
                cells[(y * width) + x] = new MascotCanvasCell(new Rune(' '), palette.Body);
            }
        }

        return new MascotCanvasFrame(width, height, cells);
    }

    private static PackedColor RuneColor(Rune rune, string preset, MascotPackState state, MascotPalette palette)
    {
        int value = rune.Value;
        if (value == '★' || value == '✓' || value == '♥' || value == '!' || value == '#' || value == 'z')
            return palette.Accent;
        if (value == '●' || value == '•' || value == '◎' || value == '◉' || value == '^'
            || value == '×' || value == '-' || value == 'ᴥ')
        {
            return state == MascotPackState.Error || state == MascotPackState.Reconnecting
                ? PaletteError()
                : palette.Body;
        }
        if (value == '~' || value == ' ' || value == '▄' || value == '▀')
            return palette.Primary;
        if (preset == "beacon"
            && (value == '║' || value == '═' || value == '╔' || value == '╗'
                || value == '╚' || value == '╝' || value == '╦'))
        {
            return palette.Accent;
        }
        return palette.Primary;
    }

    private static PackedColor PaletteError() => PackedColor.Rgb(0xFF, 0x6B, 0x6B);
}
