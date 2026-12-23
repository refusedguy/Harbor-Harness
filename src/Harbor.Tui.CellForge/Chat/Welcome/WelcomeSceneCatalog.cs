using System;
using System.Collections.Generic;
using Harbor.Tui.CellForge.Brand;
using Harbor.Tui.CellForge.Raster.Welcome;

namespace Harbor.Tui.CellForge.Welcome;

/// <summary>Immutable metadata for one welcome scene.</summary>
public sealed record WelcomeSceneDescriptor(
    WelcomeSceneId Id,
    string WireName,
    string Label,
    MascotCandidateId Mascot,
    string PaletteRole,
    bool SupportsParticles,
    bool SupportsWater);

/// <summary>Six welcome root scenes and their mascot mapping.</summary>
public static class WelcomeSceneCatalog
{
    /// <summary>Number of built-in scenes.</summary>
    public const int Count = 6;

    private static readonly WelcomeSceneDescriptor[] Scenes =
    [
        new(WelcomeSceneId.BeaconHeart, "beacon-heart", "Beacon Heart", MascotCandidateId.BeaconBuoy, "beacon-amber", true, true),
        new(WelcomeSceneId.SealNightTide, "seal-night-tide", "Seal of the Night Tide", MascotCandidateId.HarborSeal, "tide-teal", true, true),
        new(WelcomeSceneId.Transmission01, "transmission-01", "Transmission 01", MascotCandidateId.Portopus, "noir-amber", true, false),
        new(WelcomeSceneId.DrownedKeeper, "drowned-keeper", "Drowned Keeper", MascotCandidateId.Portopus, "keeper-blue", true, true),
        new(WelcomeSceneId.BosunNightWatch, "bosun-night-watch", "Bosun Night Watch", MascotCandidateId.BosunCat, "bosun-dusk", true, true),
        new(WelcomeSceneId.HermitSignal, "hermit-signal", "Hermit Signal", MascotCandidateId.HermitShell, "hermit-deep", false, true),
    ];

    /// <summary>All six scenes in declaration order.</summary>
    public static IReadOnlyList<WelcomeSceneDescriptor> All { get; } = Array.AsReadOnly(Scenes);

    /// <summary>Returns the descriptor for <paramref name="id"/>.</summary>
    public static WelcomeSceneDescriptor Get(WelcomeSceneId id) => Scenes[(int)id];

    /// <summary>Returns the mascot mapped to <paramref name="id"/>.</summary>
    public static MascotCandidateId MascotFor(WelcomeSceneId id) => Get(id).Mascot;

    /// <summary>True when <paramref name="id"/> is one of the six catalog scenes.</summary>
    public static bool IsKnown(WelcomeSceneId id) => (uint)id < Count;

    /// <summary>Scenes painted with <paramref name="mascot"/>, in catalog order; empty for unknown candidates.</summary>
    public static IReadOnlyList<WelcomeSceneDescriptor> ScenesFor(MascotCandidateId mascot)
    {
        var matches = new List<WelcomeSceneDescriptor>(Count);
        for (int i = 0; i < Scenes.Length; i++)
        {
            if (Scenes[i].Mascot == mascot)
            {
                matches.Add(Scenes[i]);
            }
        }

        return matches;
    }

    /// <summary>Wire spelling of a scene id.</summary>
    public static string ToWire(WelcomeSceneId id) => Get(id).WireName;

    /// <summary>Parses a persisted scene id.</summary>
    public static bool TryParse(string? raw, out WelcomeSceneId id)
    {
        ReadOnlySpan<char> value = raw.AsSpan().Trim();
        if (value.Length == 0)
        {
            id = default;
            return false;
        }

        for (int i = 0; i < Scenes.Length; i++)
        {
            string wire = Scenes[i].WireName;
            if (value.Equals(wire.AsSpan(), StringComparison.OrdinalIgnoreCase)
                || value.Equals(Scenes[i].Id.ToString().AsSpan(), StringComparison.OrdinalIgnoreCase))
            {
                id = Scenes[i].Id;
                return true;
            }
        }

        id = default;
        return false;
    }
}
