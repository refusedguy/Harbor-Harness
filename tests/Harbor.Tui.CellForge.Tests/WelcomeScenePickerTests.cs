using System.Security.Cryptography;
using Harbor.Tui.CellForge.Brand;
using Harbor.Tui.CellForge.Raster.Welcome;
using Harbor.Tui.CellForge.Welcome;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.App.Settings;

namespace Harbor.Tui.CellForge.Tests;

/// <summary>Welcome scene picker: pin, explicit mascot, auto pool, repeat avoidance, seeds.</summary>
public sealed class WelcomeScenePickerTests
{
    private static UiSettings Auto() => UiSettings.Default with { Mascot = MascotMode.Auto, WelcomeScene = "auto" };

    private static UiSettings AutoAllScenes() => Auto() with { MascotCandidate = string.Empty };

    [Test]
    public async Task PinnedScene_WinsOverExplicitMascotAndLastScene()
    {
        UiSettings settings = UiSettings.Default with { WelcomeScene = "drowned-keeper" };
        for (int seed = 0; seed < 32; seed++)
        {
            WelcomeSceneId resolved = WelcomeScenePicker.Resolve(settings, MascotCandidateId.HarborSeal, seed, "drowned-keeper");
            await Assert.That(resolved).IsEqualTo(WelcomeSceneId.DrownedKeeper).Because($"seed {seed}");
        }
    }

    [Test]
    public async Task ExplicitMascot_PicksOnlyMatchingScenes()
    {
        for (int seed = 0; seed < 64; seed++)
        {
            WelcomeSceneId resolved = WelcomeScenePicker.Resolve(Auto(), MascotCandidateId.Portopus, seed);
            await Assert.That(resolved is WelcomeSceneId.Transmission01 or WelcomeSceneId.DrownedKeeper)
                .IsTrue().Because($"seed {seed} gave {resolved}");
        }

        for (int seed = 0; seed < 8; seed++)
        {
            await Assert.That(WelcomeScenePicker.Resolve(Auto(), MascotCandidateId.HarborSeal, seed))
                .IsEqualTo(WelcomeSceneId.SealNightTide);
            await Assert.That(WelcomeScenePicker.Resolve(Auto(), MascotCandidateId.BeaconBuoy, seed))
                .IsEqualTo(WelcomeSceneId.BeaconHeart);
        }
    }

    [Test]
    public async Task AutoMascot_PicksAcrossAllSixScenes_WhenCandidateIsBlank()
    {
        var seen = new HashSet<WelcomeSceneId>();
        for (int seed = 0; seed < 240; seed++)
        {
            seen.Add(WelcomeScenePicker.Resolve(AutoAllScenes(), explicitMascot: null, seed));
        }

        await Assert.That(seen.Count).IsEqualTo(6);
    }

    [Test]
    public async Task ConfiguredCandidate_SelectsMatchingScene_EvenInAutoMode()
    {
        foreach ((string candidate, WelcomeSceneId expected) in new[]
        {
            ("portopus", WelcomeSceneId.DrownedKeeper),
            ("beacon", WelcomeSceneId.BeaconHeart),
            ("bosun-cat", WelcomeSceneId.BosunNightWatch),
            ("hermit-shell", WelcomeSceneId.HermitSignal),
            ("seal", WelcomeSceneId.SealNightTide),
        })
        {
            UiSettings settings = Auto() with { MascotCandidate = candidate };
            for (int seed = 0; seed < 8; seed++)
            {
                WelcomeSceneId resolved = WelcomeScenePicker.Resolve(settings, explicitMascot: null, seed);
                if (candidate == "portopus")
                {
                    await Assert.That(resolved is WelcomeSceneId.Transmission01 or WelcomeSceneId.DrownedKeeper).IsTrue();
                }
                else
                {
                    await Assert.That(resolved).IsEqualTo(expected).Because(candidate);
                }
            }
        }
    }

    [Test]
    public async Task LastScene_ExcludedWhenMoreThanOneCandidate()
    {
        for (int seed = 0; seed < 64; seed++)
        {
            await Assert.That(WelcomeScenePicker.Resolve(Auto(), MascotCandidateId.Portopus, seed, "transmission-01"))
                .IsEqualTo(WelcomeSceneId.DrownedKeeper).Because($"seed {seed}");
            await Assert.That(WelcomeScenePicker.Resolve(Auto(), MascotCandidateId.Portopus, seed, "DrownedKeeper"))
                .IsEqualTo(WelcomeSceneId.Transmission01).Because($"seed {seed}");
        }

        for (int seed = 0; seed < 240; seed++)
        {
            WelcomeSceneId resolved = WelcomeScenePicker.Resolve(AutoAllScenes(), explicitMascot: null, seed, "beacon-heart");
            await Assert.That(resolved).IsNotEqualTo(WelcomeSceneId.BeaconHeart).Because($"seed {seed}");
        }
    }

    [Test]
    public async Task LastSceneFromSettings_ExcludedWhenArgumentOmitted()
    {
        UiSettings settings = AutoAllScenes() with { LastWelcomeScene = "hermit-signal" };
        for (int seed = 0; seed < 64; seed++)
        {
            await Assert.That(WelcomeScenePicker.Resolve(settings, explicitMascot: null, seed))
                .IsNotEqualTo(WelcomeSceneId.HermitSignal).Because($"seed {seed}");
        }
    }

    [Test]
    public async Task SingleCandidate_RepeatIsUnavoidable()
    {
        for (int seed = 0; seed < 8; seed++)
        {
            await Assert.That(WelcomeScenePicker.Resolve(Auto(), MascotCandidateId.HarborSeal, seed, "seal-night-tide"))
                .IsEqualTo(WelcomeSceneId.SealNightTide);
        }
    }

    [Test]
    public async Task DeterministicSeed_SameSeedSameScene()
    {
        foreach (int seed in new[] { 0, 1, 42, -7, int.MaxValue, int.MinValue })
        {
            WelcomeSceneId first = WelcomeScenePicker.Resolve(Auto(), explicitMascot: null, seed);
            WelcomeSceneId second = WelcomeScenePicker.Resolve(Auto(), explicitMascot: null, seed);
            await Assert.That(second).IsEqualTo(first).Because($"seed {seed}");
        }

        var distinct = new HashSet<WelcomeSceneId>();
        for (int seed = 0; seed < 64; seed++)
        {
            distinct.Add(WelcomeScenePicker.Resolve(Auto(), MascotCandidateId.Portopus, seed));
        }

        await Assert.That(distinct.Count).IsEqualTo(2);
    }

    [Test]
    public async Task UnknownValues_FallBackToAutoPool()
    {
        UiSettings settings = AutoAllScenes() with { WelcomeScene = "nowhere" };
        for (int seed = 0; seed < 64; seed++)
        {
            WelcomeSceneId resolved = WelcomeScenePicker.Resolve(settings, explicitMascot: null, seed, "also-nowhere");
            await Assert.That(WelcomeSceneCatalog.IsKnown(resolved)).IsTrue().Because($"seed {seed}");
        }

        await Assert.That(WelcomeScenePicker.Resolve(settings, explicitMascot: null, 7, "also-nowhere"))
            .IsEqualTo(WelcomeScenePicker.Resolve(AutoAllScenes(), explicitMascot: null, 7, "also-nowhere"));
    }

    [Test]
    public async Task NonAutoMode_UsesSelectedMascotCandidate()
    {
        UiSettings settings = UiSettings.Default with
        {
            Mascot = MascotMode.Panel,
            MascotCandidate = "seal",
            WelcomeScene = "auto",
        };
        for (int seed = 0; seed < 8; seed++)
        {
            await Assert.That(WelcomeScenePicker.Resolve(settings, explicitMascot: null, seed))
                .IsEqualTo(WelcomeSceneId.SealNightTide);
        }
    }

    [Test]
    public async Task RngOverload_RespectsPinAndExclusion()
    {
        using RandomNumberGenerator rng = RandomNumberGenerator.Create();
        UiSettings pinned = UiSettings.Default with { WelcomeScene = "bosun-night-watch" };
        await Assert.That(WelcomeScenePicker.Resolve(pinned, MascotCandidateId.Portopus, rng))
            .IsEqualTo(WelcomeSceneId.BosunNightWatch);
        for (int i = 0; i < 32; i++)
        {
            WelcomeSceneId resolved = WelcomeScenePicker.Resolve(AutoAllScenes(), explicitMascot: null, rng, "beacon-heart");
            await Assert.That(resolved).IsNotEqualTo(WelcomeSceneId.BeaconHeart);
            await Assert.That(WelcomeSceneCatalog.IsKnown(resolved)).IsTrue();
        }
    }

    [Test]
    public async Task NullArguments_AreRefused()
    {
        await Assert.That(() => WelcomeScenePicker.Resolve(null!, explicitMascot: null, 1))
            .Throws<ArgumentNullException>();
        await Assert.That(() => WelcomeScenePicker.Resolve(
                Auto(), explicitMascot: null, (RandomNumberGenerator)null!))
            .Throws<ArgumentNullException>();
    }
}
