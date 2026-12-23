using System.Collections.Generic;
using Harbor.Tui.CellForge.Brand;
using Harbor.Tui.CellForge.Capabilities;
using Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Raster.Welcome;

/// <summary>Stable identifiers for the six welcome root scenes.</summary>
public enum WelcomeSceneId : byte
{
    /// <summary>Beacon Heart.</summary>
    BeaconHeart = 0,

    /// <summary>Seal of the Night Tide.</summary>
    SealNightTide = 1,

    /// <summary>Transmission 01.</summary>
    Transmission01 = 2,

    /// <summary>Drowned Keeper.</summary>
    DrownedKeeper = 3,

    /// <summary>Bosun Night Watch.</summary>
    BosunNightWatch = 4,

    /// <summary>Hermit Signal.</summary>
    HermitSignal = 5,
}

/// <summary>Per-layer welcome stage intensity values in the range 0 to 1.</summary>
public readonly record struct WelcomeLayerIntensities(
    float Light = 1f,
    float Water = 1f,
    float Particles = 1f,
    float Mascot = 1f,
    float PostFx = 0f);

/// <summary>Shared per-frame data passed to a welcome scene painter.</summary>
public readonly record struct WelcomeSceneFrame(
    long TimeMs,
    bool ReducedMotion,
    RgbColor Ink,
    RgbColor Paper,
    RgbColor Accent,
    int Width,
    int Height,
    MascotCandidateId MascotCandidate,
    MascotVisualState MascotState,
    MascotArtStyle MascotStyle,
    WelcomeLayerIntensities Layers)
{
    /// <summary>Neutral frame used by stubs and empty previews.</summary>
    public static WelcomeSceneFrame Default => new(
        0,
        false,
        default,
        default,
        default,
        0,
        0,
        MascotCandidateId.Portopus,
        MascotVisualState.Idle,
        MascotArtStyles.Default,
        new WelcomeLayerIntensities());
}

/// <summary>Contract for one welcome root scene.</summary>
public interface IWelcomeScene
{
    /// <summary>Stable scene identifier.</summary>
    WelcomeSceneId Id { get; }

    /// <summary>Short scene label for settings and debug snapshots.</summary>
    string Label { get; }

    /// <summary>Rectangles the scene must keep clear for the logo, input card and mascot.</summary>
    IReadOnlyList<Rect> KeepOutRects { get; }

    /// <summary>Draws the scene root into <paramref name="canvas"/>.</summary>
    void Draw(Canvas canvas, WelcomeSceneFrame frame);
}

/// <summary>Resolves and renders welcome scenes and exposes overlay exclusions.</summary>
public interface IWelcomeSceneRenderer
{
    /// <summary>All scene ids this renderer supports.</summary>
    IReadOnlyList<WelcomeSceneId> SceneIds { get; }

    /// <summary>Returns the scene registered for <paramref name="id"/>, or null.</summary>
    IWelcomeScene? GetScene(WelcomeSceneId id);

    /// <summary>Renders <paramref name="id"/> into <paramref name="canvas"/>.</summary>
    void Render(Canvas canvas, WelcomeSceneId id, WelcomeSceneFrame frame);

    /// <summary>Overlay rectangles that must stay excluded from Kitty scene placements.</summary>
    IReadOnlyList<Rect> GetOverlayExclusions(WelcomeSceneId id);
}
