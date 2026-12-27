using System;
using System.Collections.Generic;

namespace Harbor.Ui.App.Welcome;

/// <summary>Stable app-layer identifiers for the six welcome root scenes.</summary>
public enum WelcomeSceneChoice : byte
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

/// <summary>Immutable metadata for one welcome scene.</summary>
public sealed record WelcomeSceneDescriptor(
    WelcomeSceneChoice Id,
    string WireName,
    string Label,
    string MascotId,
    string PaletteRole,
    bool SupportsParticles,
    bool SupportsWater);

/// <summary>
///     Six welcome root scenes and their mascot mapping (ADR-088 S12). The
///     catalog is renderer-neutral: scene ids, wire names and mascot wire ids
///     live here so the welcome picker and state resolve without CellForge or
///     raster assemblies.
/// </summary>
public static class WelcomeSceneCatalog
{
    /// <summary>Number of built-in scenes.</summary>
    public const int Count = 6;

    private static readonly WelcomeSceneDescriptor[] Scenes =
    [
        new(WelcomeSceneChoice.BeaconHeart, "beacon-heart", "Beacon Heart", "beacon", "beacon-amber", true, true),
        new(WelcomeSceneChoice.SealNightTide, "seal-night-tide", "Seal of the Night Tide", "seal", "tide-teal", true, true),
        new(WelcomeSceneChoice.Transmission01, "transmission-01", "Transmission 01", "portopus", "noir-amber", true, false),
        new(WelcomeSceneChoice.DrownedKeeper, "drowned-keeper", "Drowned Keeper", "portopus", "keeper-blue", true, true),
        new(WelcomeSceneChoice.BosunNightWatch, "bosun-night-watch", "Bosun Night Watch", "bosun-cat", "bosun-dusk", true, true),
        new(WelcomeSceneChoice.HermitSignal, "hermit-signal", "Hermit Signal", "hermit-shell", "hermit-deep", false, true),
    ];

    /// <summary>All six scenes in declaration order.</summary>
    public static IReadOnlyList<WelcomeSceneDescriptor> All { get; } = Array.AsReadOnly(Scenes);

    /// <summary>Returns the descriptor for <paramref name="id"/>.</summary>
    public static WelcomeSceneDescriptor Get(WelcomeSceneChoice id) => Scenes[(int)id];

    /// <summary>Canonical mascot wire id mapped to <paramref name="id"/>.</summary>
    public static string MascotFor(WelcomeSceneChoice id) => Get(id).MascotId;

    /// <summary>True when <paramref name="id"/> is one of the six catalog scenes.</summary>
    public static bool IsKnown(WelcomeSceneChoice id) => (uint)id < Count;

    /// <summary>Scenes painted with <paramref name="mascot"/>, in catalog order; empty for unknown candidates.</summary>
    public static IReadOnlyList<WelcomeSceneDescriptor> ScenesFor(string? mascot)
    {
        if (!TryNormalizeMascot(mascot, out string canonical))
        {
            return Array.Empty<WelcomeSceneDescriptor>();
        }

        var matches = new List<WelcomeSceneDescriptor>(Count);
        for (int i = 0; i < Scenes.Length; i++)
        {
            if (string.Equals(Scenes[i].MascotId, canonical, StringComparison.Ordinal))
            {
                matches.Add(Scenes[i]);
            }
        }

        return matches;
    }

    private static readonly Dictionary<string, string> MascotAliases = new(StringComparer.Ordinal)
    {
        ["portopus"] = "portopus",
        ["octopus"] = "portopus",
        ["beacon"] = "beacon",
        ["beacon-buoy"] = "beacon",
        ["beaconbuoy"] = "beacon",
        ["buoy"] = "beacon",
        ["bosun-cat"] = "bosun-cat",
        ["bosuncat"] = "bosun-cat",
        ["bosun"] = "bosun-cat",
        ["cat"] = "bosun-cat",
        ["hermit-shell"] = "hermit-shell",
        ["hermitshell"] = "hermit-shell",
        ["hermit"] = "hermit-shell",
        ["crab"] = "hermit-shell",
        ["seal"] = "seal",
        ["harbor-seal"] = "seal",
        ["harborseal"] = "seal",
    };

    /// <summary>Normalizes a persisted mascot candidate wire name or alias.</summary>
    public static bool TryNormalizeMascot(string? raw, out string canonical)
    {
        string value = (raw ?? string.Empty).Trim().ToLowerInvariant();
        if (MascotAliases.TryGetValue(value, out string? matched) && matched is not null)
        {
            canonical = matched;
            return true;
        }

        canonical = string.Empty;
        return false;
    }

    /// <summary>Wire spelling of a scene id.</summary>
    public static string ToWire(WelcomeSceneChoice id) => Get(id).WireName;

    /// <summary>Parses a persisted scene id.</summary>
    public static bool TryParse(string? raw, out WelcomeSceneChoice id)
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
