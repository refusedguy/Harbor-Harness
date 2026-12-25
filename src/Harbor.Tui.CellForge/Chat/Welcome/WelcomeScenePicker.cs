using System.Security.Cryptography;
using Harbor.Tui.CellForge.Brand;
using Harbor.Tui.CellForge.Raster.Welcome;
using Harbor.Tui.CellForge.Widgets;

namespace Harbor.Tui.CellForge.Welcome;

/// <summary>
/// Resolves which welcome scene launches for the current settings. A pinned
/// <see cref="UiSettings.WelcomeScene"/> wins, then an explicit mascot (the
/// argument, or the candidate selection when the mascot mode is not auto),
/// then every scene for <see cref="MascotMode.Auto"/>. The previous scene is
/// excluded whenever more than one candidate remains. Unknown values fall
/// back to the auto pool instead of throwing.
/// </summary>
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
        return ResolveCore(settings, explicitMascot, lastSceneId, count => NextIndex(rng, count));
    }

    /// <summary>Deterministic overload used by tests and UiDebug.</summary>
    public static WelcomeSceneId Resolve(
        UiSettings settings,
        MascotCandidateId? explicitMascot,
        int seed,
        string? lastSceneId = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var random = new SeededRandom(seed);
        return ResolveCore(settings, explicitMascot, lastSceneId, count => random.NextIndex(count));
    }

    /// <summary>Canonical wire id for a resolved scene, for <c>lastWelcomeScene</c> persistence.</summary>
    public static string ToWire(WelcomeSceneId scene) => WelcomeSceneCatalog.ToWire(scene);

    private static WelcomeSceneId ResolveCore(
        UiSettings settings,
        MascotCandidateId? explicitMascot,
        string? lastSceneId,
        Func<int, int> pickIndex)
    {
        if (TryPinned(settings, out WelcomeSceneId pinned))
        {
            return pinned;
        }

        List<WelcomeSceneId> candidates = CandidateScenes(settings, explicitMascot);
        List<WelcomeSceneId> pool = ExcludeLast(candidates, lastSceneId ?? settings.LastWelcomeScene);
        return pool[pickIndex(pool.Count)];
    }

    private static bool TryPinned(UiSettings settings, out WelcomeSceneId scene)
    {
        scene = default;
        string pinned = UiSettings.ParseWelcomeScene(settings.WelcomeScene);
        return pinned != "auto" && WelcomeSceneCatalog.TryParse(pinned, out scene);
    }

    private static List<WelcomeSceneId> CandidateScenes(UiSettings settings, MascotCandidateId? explicitMascot)
    {
        MascotCandidateId? mascot = explicitMascot;
        if (mascot is null && settings.Mascot != MascotMode.Auto
            && MascotCandidates.TryParse(settings.MascotCandidate, out MascotCandidateId selected))
        {
            mascot = selected;
        }

        var scenes = new List<WelcomeSceneId>(WelcomeSceneCatalog.Count);
        if (mascot is { } candidate)
        {
            IReadOnlyList<WelcomeSceneDescriptor> matching = WelcomeSceneCatalog.ScenesFor(candidate);
            if (matching.Count > 0)
            {
                for (int i = 0; i < matching.Count; i++)
                {
                    scenes.Add(matching[i].Id);
                }

                return scenes;
            }
        }

        for (int i = 0; i < WelcomeSceneCatalog.All.Count; i++)
        {
            scenes.Add(WelcomeSceneCatalog.All[i].Id);
        }

        return scenes;
    }

    private static List<WelcomeSceneId> ExcludeLast(List<WelcomeSceneId> candidates, string? lastSceneId)
    {
        if (candidates.Count <= 1 || !WelcomeSceneCatalog.TryParse(lastSceneId, out WelcomeSceneId last))
        {
            return candidates;
        }

        var pool = new List<WelcomeSceneId>(candidates.Count - 1);
        for (int i = 0; i < candidates.Count; i++)
        {
            if (candidates[i] != last)
            {
                pool.Add(candidates[i]);
            }
        }

        return pool.Count > 0 ? pool : candidates;
    }

    private static int NextIndex(RandomNumberGenerator rng, int count)
    {
        if (count <= 1)
        {
            return 0;
        }

        Span<byte> bytes = stackalloc byte[4];
        uint limit = uint.MaxValue - (uint.MaxValue % (uint)count);
        while (true)
        {
            rng.GetBytes(bytes);
            uint value = BitConverter.ToUInt32(bytes);
            if (value < limit)
            {
                return (int)(value % (uint)count);
            }
        }
    }

    private struct SeededRandom
    {
        private ulong _state;

        public SeededRandom(int seed)
        {
            _state = unchecked((ulong)seed * 0x9E3779B97F4A7C15UL) + 0x2545F4914F6CDD1DUL;
            if (_state == 0)
            {
                _state = 0x9E3779B97F4A7C15UL;
            }
        }

        public int NextIndex(int count)
        {
            if (count <= 1)
            {
                return 0;
            }

            ulong limit = ulong.MaxValue - (ulong.MaxValue % (ulong)count);
            while (true)
            {
                ulong value = NextUInt64();
                if (value < limit)
                {
                    return (int)(value % (ulong)count);
                }
            }
        }

        private ulong NextUInt64()
        {
            ulong x = _state;
            x ^= x >> 12;
            x ^= x << 25;
            x ^= x >> 27;
            _state = x;
            return unchecked(x * 0x2545F4914F6CDD1DUL);
        }
    }
}
