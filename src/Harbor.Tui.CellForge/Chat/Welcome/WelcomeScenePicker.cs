using System.Security.Cryptography;
using Harbor.Tui.CellForge.Brand;
using Harbor.Tui.CellForge.Raster.Welcome;
using Harbor.Tui.CellForge.Widgets;

namespace Harbor.Tui.CellForge.Welcome;

/// <summary>Resolves which welcome scene launches for the current settings.</summary>
public static class WelcomeScenePicker
{
    /// <summary>Resolves a scene with a caller-supplied random generator.</summary>
    public static WelcomeSceneId Resolve(
        UiSettings settings,
        MascotCandidateId? explicitMascot,
        RandomNumberGenerator rng,
        string? lastSceneId = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(rng);
        _ = explicitMascot;
        _ = lastSceneId;
        throw new NotImplementedException("Welcome scene selection is implemented by T7.");
    }

    /// <summary>Deterministic overload used by tests and UiDebug.</summary>
    public static WelcomeSceneId Resolve(
        UiSettings settings,
        MascotCandidateId? explicitMascot,
        int seed,
        string? lastSceneId = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _ = explicitMascot;
        _ = seed;
        _ = lastSceneId;
        throw new NotImplementedException("Welcome scene selection is implemented by T7.");
    }
}
