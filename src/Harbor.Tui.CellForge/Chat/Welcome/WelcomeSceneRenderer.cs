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
        scene.Draw(canvas, frame);
    }

    /// <inheritdoc />
    public IReadOnlyList<EngineRect> GetOverlayExclusions(WelcomeSceneId id) =>
        GetScene(id)?.KeepOutRects ?? [];
}
