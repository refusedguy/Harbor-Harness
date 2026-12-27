using Harbor.Tui.CellForge.Brand;
using Harbor.Tui.CellForge.Raster.Welcome;
using Harbor.Ui.App.Welcome;

namespace Harbor.Tui.CellForge.Welcome;

/// <summary>
///     Maps the renderer's raster scene ids onto the app-layer welcome scene
///     catalog (ADR-088 S12). The app owns scene choice, wire names and mascot
///     mapping; CellForge keeps this conversion next to the raster painters.
/// </summary>
public static class WelcomeSceneIds
{
    /// <summary>Converts a raster scene id to its app-layer choice.</summary>
    public static WelcomeSceneChoice ToChoice(WelcomeSceneId id) => id switch
    {
        WelcomeSceneId.BeaconHeart => WelcomeSceneChoice.BeaconHeart,
        WelcomeSceneId.SealNightTide => WelcomeSceneChoice.SealNightTide,
        WelcomeSceneId.Transmission01 => WelcomeSceneChoice.Transmission01,
        WelcomeSceneId.DrownedKeeper => WelcomeSceneChoice.DrownedKeeper,
        WelcomeSceneId.BosunNightWatch => WelcomeSceneChoice.BosunNightWatch,
        WelcomeSceneId.HermitSignal => WelcomeSceneChoice.HermitSignal,
        _ => WelcomeSceneChoice.BeaconHeart,
    };

    /// <summary>Converts an app-layer scene choice to its raster scene id.</summary>
    public static WelcomeSceneId ToSceneId(WelcomeSceneChoice choice) => choice switch
    {
        WelcomeSceneChoice.BeaconHeart => WelcomeSceneId.BeaconHeart,
        WelcomeSceneChoice.SealNightTide => WelcomeSceneId.SealNightTide,
        WelcomeSceneChoice.Transmission01 => WelcomeSceneId.Transmission01,
        WelcomeSceneChoice.DrownedKeeper => WelcomeSceneId.DrownedKeeper,
        WelcomeSceneChoice.BosunNightWatch => WelcomeSceneId.BosunNightWatch,
        WelcomeSceneChoice.HermitSignal => WelcomeSceneId.HermitSignal,
        _ => WelcomeSceneId.BeaconHeart,
    };

    /// <summary>Mascot candidate mapped to a raster scene id.</summary>
    public static MascotCandidateId MascotFor(WelcomeSceneId id) =>
        MascotCandidates.TryParse(WelcomeSceneCatalog.MascotFor(ToChoice(id)), out MascotCandidateId mascot)
            ? mascot
            : MascotCandidateId.Portopus;

    /// <summary>Canonical wire spelling of a raster scene id.</summary>
    public static string ToWire(WelcomeSceneId id) => WelcomeSceneCatalog.ToWire(ToChoice(id));

    /// <summary>Parses a persisted scene id into the raster enum.</summary>
    public static bool TryParse(string? raw, out WelcomeSceneId id)
    {
        if (WelcomeSceneCatalog.TryParse(raw, out WelcomeSceneChoice choice))
        {
            id = ToSceneId(choice);
            return true;
        }

        id = default;
        return false;
    }
}
