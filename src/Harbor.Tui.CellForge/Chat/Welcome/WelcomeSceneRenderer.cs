using Harbor.Tui.CellForge.Raster;
using Harbor.Tui.CellForge.Raster.Welcome;
using Harbor.Tui.CellForge.Raster.Welcome.Scenes;
using EngineRect = Harbor.Tui.CellForge.Rendering.Rect;

namespace Harbor.Tui.CellForge.Welcome;

/// <summary>
/// In-tree <see cref="IWelcomeSceneRenderer"/> over the six approved clean
/// root scenes. Scene painters own their artwork and keep-out data; this type
/// only maps ids to painters. <see cref="GetOverlayExclusions"/> returns each
/// scene's stored keep-out rectangles unchanged: reference terminal cells
/// (150 by 40) for five scenes, design pixels for Hermit Signal. The stage
/// scales its own overlay layout from the reference stack proportions and
/// exposes area-scaled exclusions for Kitty tiling in T4b.
/// </summary>
public sealed class WelcomeSceneRenderer : IWelcomeSceneRenderer
{
    private static readonly IWelcomeScene[] Scenes =
    [
        new BeaconHeartScene(),
        new SealNightTideScene(),
        new Transmission01Scene(),
        new DrownedKeeperScene(),
        new BosunNightWatchScene(),
        new HermitSignalScene(),
    ];

    private static readonly WelcomeSceneId[] Ids =
    [
        WelcomeSceneId.BeaconHeart,
        WelcomeSceneId.SealNightTide,
        WelcomeSceneId.Transmission01,
        WelcomeSceneId.DrownedKeeper,
        WelcomeSceneId.BosunNightWatch,
        WelcomeSceneId.HermitSignal,
    ];

    private readonly WelcomeSceneDslCompositor _dsl = new();

    /// <inheritdoc />
    public IReadOnlyList<WelcomeSceneId> SceneIds => Ids;

    /// <inheritdoc />
    public IWelcomeScene? GetScene(WelcomeSceneId id) =>
        (uint)id < (uint)Scenes.Length ? Scenes[(int)id] : null;

    /// <inheritdoc />
    public void Render(Canvas canvas, WelcomeSceneId id, WelcomeSceneFrame frame)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        IWelcomeScene scene = GetScene(id)
            ?? throw new ArgumentOutOfRangeException(nameof(id), id, "Unknown welcome scene id.");
        WelcomeSceneTuning tuning = WelcomeSceneTunings.For(id);
        if (Math.Abs(tuning.MotionScale - 1f) > 0.0001f && !frame.ReducedMotion)
        {
            frame = frame with { TimeMs = (long)(frame.TimeMs * tuning.MotionScale) };
        }

        scene.Draw(canvas, frame);
        if (WelcomeSceneDsls.For(id) is { HasDeclarativeContent: true } dsl)
        {
            _dsl.Paint(canvas, frame, scene, dsl);
        }

        if (tuning.HasGrade)
        {
            ApplyGrade(canvas, tuning);
        }
    }

    private static void ApplyGrade(Canvas canvas, WelcomeSceneTuning tuning)
    {
        Span<uint> pixels = canvas.Pixels;
        int tintR = (int)((tuning.TintRgb >> 16) & 0xFFu);
        int tintG = (int)((tuning.TintRgb >> 8) & 0xFFu);
        int tintB = (int)(tuning.TintRgb & 0xFFu);
        float brightness = tuning.Brightness;
        float contrast = tuning.Contrast;
        float tint = tuning.TintStrength;
        for (int i = 0; i < pixels.Length; i++)
        {
            uint pixel = pixels[i];
            uint alpha = pixel >> 24;
            if (alpha == 0)
            {
                continue;
            }

            int r = (int)((pixel >> 16) & 0xFFu);
            int g = (int)((pixel >> 8) & 0xFFu);
            int b = (int)(pixel & 0xFFu);
            r = GradeChannel(r, brightness, contrast, tint, tintR);
            g = GradeChannel(g, brightness, contrast, tint, tintG);
            b = GradeChannel(b, brightness, contrast, tint, tintB);
            pixels[i] = (alpha << 24) | ((uint)r << 16) | ((uint)g << 8) | (uint)b;
        }
    }

    private static int GradeChannel(int value, float brightness, float contrast, float tint, int tintValue)
    {
        float v = (((value - 128f) * contrast) + 128f) * brightness;
        if (tint > 0f)
        {
            v += (tintValue - v) * tint;
        }

        return Math.Clamp((int)MathF.Round(v), 0, 255);
    }

    /// <inheritdoc />
    public IReadOnlyList<EngineRect> GetOverlayExclusions(WelcomeSceneId id) =>
        GetScene(id)?.KeepOutRects ?? [];
}
