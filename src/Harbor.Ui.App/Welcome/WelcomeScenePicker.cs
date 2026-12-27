using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using Harbor.Ui.App.Settings;

namespace Harbor.Ui.App.Welcome;

/// <summary>
///     Resolves which welcome scene launches for the current settings (ADR-088
///     S12). A pinned <see cref="UiSettings.WelcomeScene" /> wins, then an
///     explicit mascot (the argument, or the configured mascot candidate), then
///     every scene when the candidate is blank or unknown. The previous scene is
///     excluded whenever more than one candidate remains. Unknown values fall
///     back to the auto pool instead of throwing.
/// </summary>
public static class WelcomeScenePicker
{
    /// <summary>Resolves a scene with a caller-supplied random generator.</summary>
    public static WelcomeSceneChoice Resolve(
        UiSettings settings,
        string? explicitMascot,
        RandomNumberGenerator rng,
        string? lastSceneId = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(rng);
        return ResolveCore(settings, explicitMascot, lastSceneId, count => NextIndex(rng, count));
    }

    /// <summary>Deterministic overload used by tests and UiDebug.</summary>
    public static WelcomeSceneChoice Resolve(
        UiSettings settings,
        string? explicitMascot,
        int seed,
        string? lastSceneId = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var random = new SeededRandom(seed);
        return ResolveCore(settings, explicitMascot, lastSceneId, count => random.NextIndex(count));
    }

    /// <summary>Canonical wire id for a resolved scene, for <c>lastWelcomeScene</c> persistence.</summary>
    public static string ToWire(WelcomeSceneChoice scene) => WelcomeSceneCatalog.ToWire(scene);

    private static WelcomeSceneChoice ResolveCore(
        UiSettings settings,
        string? explicitMascot,
        string? lastSceneId,
        Func<int, int> pickIndex)
    {
        if (TryPinned(settings, out WelcomeSceneChoice pinned))
        {
            return pinned;
        }

        List<WelcomeSceneChoice> candidates = CandidateScenes(settings, explicitMascot);
        List<WelcomeSceneChoice> pool = ExcludeLast(candidates, lastSceneId ?? settings.LastWelcomeScene);
        return pool[pickIndex(pool.Count)];
    }

    private static bool TryPinned(UiSettings settings, out WelcomeSceneChoice scene)
    {
        scene = default;
        string pinned = UiSettings.ParseWelcomeScene(settings.WelcomeScene);
        return pinned != "auto" && WelcomeSceneCatalog.TryParse(pinned, out scene);
    }

    private static List<WelcomeSceneChoice> CandidateScenes(UiSettings settings, string? explicitMascot)
    {
        string? mascot = explicitMascot;
        if (!WelcomeSceneCatalog.TryNormalizeMascot(mascot, out string _)
            && WelcomeSceneCatalog.TryNormalizeMascot(settings.MascotCandidate, out string configured))
        {
            mascot = configured;
        }

        var scenes = new List<WelcomeSceneChoice>(WelcomeSceneCatalog.Count);
        if (mascot is not null)
        {
            IReadOnlyList<WelcomeSceneDescriptor> matching = WelcomeSceneCatalog.ScenesFor(mascot);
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

    private static List<WelcomeSceneChoice> ExcludeLast(List<WelcomeSceneChoice> candidates, string? lastSceneId)
    {
        if (candidates.Count <= 1 || !WelcomeSceneCatalog.TryParse(lastSceneId, out WelcomeSceneChoice last))
        {
            return candidates;
        }

        var pool = new List<WelcomeSceneChoice>(candidates.Count - 1);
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
