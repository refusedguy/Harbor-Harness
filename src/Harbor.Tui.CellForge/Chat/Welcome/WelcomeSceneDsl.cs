using System.Collections.Generic;
using Harbor.Tui.CellForge.Raster.Drawing;
using Harbor.Tui.CellForge.Raster.Welcome;

namespace Harbor.Tui.CellForge.Welcome;

/// <summary>Coordinate space for declarative geometry values.</summary>
public enum WelcomeSceneDslSpace : byte
{
    /// <summary>Fractions of the canvas width and height (0 through 1).</summary>
    Normalized = 0,

    /// <summary>Canvas pixels.</summary>
    Pixels = 1,

    /// <summary>Reference terminal cells, 150 columns by 40 rows.</summary>
    ReferenceCells = 2,
}

/// <summary>Dither strategy for cel bands.</summary>
public enum WelcomeSceneDslDither : byte
{
    /// <summary>Hard band edges.</summary>
    None = 0,

    /// <summary>Ordered Bayer 4x4 dithering between adjacent bands.</summary>
    Bayer4 = 1,
}

/// <summary>Scene-level reduced-motion policy for declarative elements.</summary>
public enum WelcomeSceneDslReducedMotion : byte
{
    /// <summary>Freeze animated elements at time zero under reduced motion.</summary>
    Freeze = 0,

    /// <summary>Keep animating elements even when reduced motion is requested.</summary>
    Animate = 1,
}

/// <summary>Per-element reduced-motion override.</summary>
public enum WelcomeSceneDslElementReducedMotion : byte
{
    /// <summary>Use the scene-level policy.</summary>
    Inherit = 0,

    /// <summary>Freeze this element under reduced motion.</summary>
    Freeze = 1,

    /// <summary>Keep animating this element under reduced motion.</summary>
    Animate = 2,

    /// <summary>Skip this element under reduced motion.</summary>
    Hide = 3,
}

/// <summary>Declarative element shape.</summary>
public enum WelcomeSceneDslElementKind : byte
{
    /// <summary>Axis-aligned rectangle, filled or stroked.</summary>
    Rect = 0,

    /// <summary>Ellipse defined by center and radii.</summary>
    Ellipse = 1,

    /// <summary>Circle defined by center and radius.</summary>
    Circle = 2,

    /// <summary>Closed polygon, filled or stroked.</summary>
    Polygon = 3,

    /// <summary>Open polyline stroke.</summary>
    Polyline = 4,

    /// <summary>Two-point line stroke.</summary>
    Line = 5,

    /// <summary>Rectangular ordered-dither stipple.</summary>
    Stipple = 6,

    /// <summary>Rectangular cel band gradient with optional Bayer dithering.</summary>
    DitherBand = 7,
}

/// <summary>Direction of a cel band gradient.</summary>
public enum WelcomeSceneDslBandDirection : byte
{
    /// <summary>Bands run along the vertical axis.</summary>
    Vertical = 0,

    /// <summary>Bands run along the horizontal axis.</summary>
    Horizontal = 1,
}

/// <summary>Time-based element motion.</summary>
public enum WelcomeSceneDslMotionKind : byte
{
    /// <summary>No motion.</summary>
    None = 0,

    /// <summary>Sinusoidal translation in x and y.</summary>
    Drift = 1,

    /// <summary>Sinusoidal opacity oscillation.</summary>
    Pulse = 2,
}

/// <summary>A literal packed ARGB color or a reference to a scene palette token.</summary>
public readonly record struct WelcomeSceneDslColor(uint Argb, string? PaletteToken = null)
{
    /// <summary>True when the color names a palette token rather than carrying ARGB.</summary>
    public bool IsPaletteReference => PaletteToken is not null;

    /// <summary>Creates a literal packed ARGB color.</summary>
    public static WelcomeSceneDslColor FromArgb(uint argb) => new(argb, null);

    /// <summary>Creates a palette token reference (name without the leading '$').</summary>
    public static WelcomeSceneDslColor FromToken(string token) => new(0u, token);
}

/// <summary>Scene palette overrides. Literal colors only; tokens cannot chain.</summary>
public sealed record WelcomeSceneDslPalette(
    uint? Ink = null,
    uint? Paper = null,
    uint? Accent = null,
    IReadOnlyDictionary<string, uint>? Colors = null)
{
    /// <summary>Empty palette that resolves reserved tokens from the frame.</summary>
    public static WelcomeSceneDslPalette Empty { get; } = new();
}

/// <summary>Cel band and dither defaults for a scene.</summary>
public sealed record WelcomeSceneDslCel(
    WelcomeSceneDslDither Dither = WelcomeSceneDslDither.Bayer4,
    float DitherStrength = 0.32f,
    int Bands = 6)
{
    /// <summary>Default cel parameters.</summary>
    public static WelcomeSceneDslCel Default { get; } = new();
}

/// <summary>Element motion parameters. Amplitudes use the element coordinate space.</summary>
public sealed record WelcomeSceneDslMotion(
    WelcomeSceneDslMotionKind Kind = WelcomeSceneDslMotionKind.None,
    float AmplitudeX = 0f,
    float AmplitudeY = 0f,
    float FrequencyHz = 0f,
    float Phase = 0f,
    float PulseDepth = 0f)
{
    /// <summary>Static motion record.</summary>
    public static WelcomeSceneDslMotion None { get; } = new();
}

/// <summary>Extra keep-out rectangle that declarative elements must not paint over.</summary>
public readonly record struct WelcomeSceneDslKeepOut(
    float X,
    float Y,
    float Width,
    float Height,
    WelcomeSceneDslSpace Space = WelcomeSceneDslSpace.Normalized);

/// <summary>One ordered declarative draw element.</summary>
public sealed record WelcomeSceneDslElement(
    WelcomeSceneDslElementKind Kind,
    WelcomeSceneDslSpace Space = WelcomeSceneDslSpace.Normalized,
    WelcomeSceneDslColor Color = default,
    float Opacity = 1f,
    float StrokeWidth = 0f,
    float X = 0f,
    float Y = 0f,
    float Width = 0f,
    float Height = 0f,
    float CornerRadius = 0f,
    float Cx = 0f,
    float Cy = 0f,
    float Rx = 0f,
    float Ry = 0f,
    float R = 0f,
    float X2 = 0f,
    float Y2 = 0f,
    IReadOnlyList<ShapePoint>? Points = null,
    float Density = 0.5f,
    IReadOnlyList<WelcomeSceneDslColor>? Colors = null,
    WelcomeSceneDslColor From = default,
    WelcomeSceneDslColor To = default,
    bool UsesGradient = false,
    int Bands = 0,
    WelcomeSceneDslBandDirection Direction = WelcomeSceneDslBandDirection.Vertical,
    WelcomeSceneDslDither? Dither = null,
    float? DitherStrength = null,
    WelcomeSceneDslMotion? Motion = null,
    WelcomeSceneDslElementReducedMotion ReducedMotion = WelcomeSceneDslElementReducedMotion.Inherit,
    bool ClipToKeepOut = true,
    string? Id = null);

/// <summary>Declarative additions for one welcome scene.</summary>
public sealed record WelcomeSceneDslScene(
    WelcomeSceneTuning Tuning,
    WelcomeSceneDslReducedMotion ReducedMotion = WelcomeSceneDslReducedMotion.Freeze,
    WelcomeSceneDslPalette? Palette = null,
    WelcomeSceneDslCel? Cel = null,
    IReadOnlyList<WelcomeSceneDslKeepOut>? KeepOut = null,
    IReadOnlyList<WelcomeSceneDslElement>? Background = null,
    IReadOnlyList<WelcomeSceneDslElement>? Elements = null)
{
    /// <summary>True when the scene declares at least one drawable element.</summary>
    public bool HasDeclarativeContent =>
        (Background is { Count: > 0 }) || (Elements is { Count: > 0 });
}

/// <summary>Parsed welcome-scene document: tunings plus optional declarative scenes.</summary>
public sealed record WelcomeSceneDslDocument(
    int Version,
    IReadOnlyDictionary<WelcomeSceneId, WelcomeSceneDslScene> Scenes,
    IReadOnlyDictionary<WelcomeSceneId, WelcomeSceneTuning> Tunings,
    IReadOnlyList<string> Warnings)
{
    /// <summary>Empty document: compiled defaults for every scene.</summary>
    public static WelcomeSceneDslDocument Empty { get; } = new(
        0,
        new Dictionary<WelcomeSceneId, WelcomeSceneDslScene>(),
        new Dictionary<WelcomeSceneId, WelcomeSceneTuning>(),
        []);
}

/// <summary>
///     In-memory registry of declarative scene extensions. The composition root
///     installs parsed documents once at startup; with no document every lookup
///     is null and the six built-in scenes render unchanged.
/// </summary>
public static class WelcomeSceneDsls
{
    private static IReadOnlyDictionary<WelcomeSceneId, WelcomeSceneDslScene> _scenes =
        new Dictionary<WelcomeSceneId, WelcomeSceneDslScene>();

    /// <summary>Generation counter bumped on every <see cref="Configure"/>.</summary>
    internal static int Generation { get; private set; }

    /// <summary>Installs parsed scene extensions at startup.</summary>
    public static void Configure(IReadOnlyDictionary<WelcomeSceneId, WelcomeSceneDslScene>? scenes)
    {
        _scenes = scenes ?? new Dictionary<WelcomeSceneId, WelcomeSceneDslScene>();
        Generation++;
    }

    /// <summary>Clears all declarative extensions.</summary>
    public static void Reset() => Configure(null);

    /// <summary>Returns the declarative scene for <paramref name="id"/>, or null.</summary>
    public static WelcomeSceneDslScene? For(WelcomeSceneId id) =>
        _scenes.TryGetValue(id, out WelcomeSceneDslScene? scene) ? scene : null;
}
