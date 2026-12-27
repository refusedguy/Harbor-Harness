using System.Security.Cryptography;
using Harbor.Ui.App.Settings;
using Harbor.Ui.App.Welcome;

namespace Harbor.Ui.App.Tests;

/// <summary>Six-scene welcome catalog and picker semantics (ADR-088 S12).</summary>
public sealed class WelcomeSceneTests
{
    private static UiSettings Auto() => UiSettings.Default with { Mascot = MascotMode.Auto, WelcomeScene = "auto" };

    private static UiSettings AutoAllScenes() => Auto() with { MascotCandidate = string.Empty };

    [Test]
    public async Task Catalog_HasSixScenesInDeclarationOrder()
    {
        int declaredCount = WelcomeSceneCatalog.Count;
        await Assert.That(declaredCount).IsEqualTo(6);
        await Assert.That(WelcomeSceneCatalog.All.Count).IsEqualTo(6);
        await Assert.That(WelcomeSceneCatalog.All[0].Id).IsEqualTo(WelcomeSceneChoice.BeaconHeart);
        await Assert.That(WelcomeSceneCatalog.All[1].Id).IsEqualTo(WelcomeSceneChoice.SealNightTide);
        await Assert.That(WelcomeSceneCatalog.All[2].Id).IsEqualTo(WelcomeSceneChoice.Transmission01);
        await Assert.That(WelcomeSceneCatalog.All[3].Id).IsEqualTo(WelcomeSceneChoice.DrownedKeeper);
        await Assert.That(WelcomeSceneCatalog.All[4].Id).IsEqualTo(WelcomeSceneChoice.BosunNightWatch);
        await Assert.That(WelcomeSceneCatalog.All[5].Id).IsEqualTo(WelcomeSceneChoice.HermitSignal);
    }

    [Test]
    public async Task Catalog_WireNamesLabelsAndMascotsMatchPlan()
    {
        (string Wire, string Label, string Mascot)[] expected =
        [
            ("beacon-heart", "Beacon Heart", "beacon"),
            ("seal-night-tide", "Seal of the Night Tide", "seal"),
            ("transmission-01", "Transmission 01", "portopus"),
            ("drowned-keeper", "Drowned Keeper", "portopus"),
            ("bosun-night-watch", "Bosun Night Watch", "bosun-cat"),
            ("hermit-signal", "Hermit Signal", "hermit-shell"),
        ];
        for (int i = 0; i < expected.Length; i++)
        {
            WelcomeSceneDescriptor scene = WelcomeSceneCatalog.All[i];
            await Assert.That(scene.WireName).IsEqualTo(expected[i].Wire).Because(expected[i].Wire);
            await Assert.That(scene.Label).IsEqualTo(expected[i].Label).Because(expected[i].Wire);
            await Assert.That(scene.MascotId).IsEqualTo(expected[i].Mascot).Because(expected[i].Wire);
            await Assert.That(WelcomeSceneCatalog.ToWire(scene.Id)).IsEqualTo(expected[i].Wire);
            await Assert.That(WelcomeSceneCatalog.MascotFor(scene.Id)).IsEqualTo(expected[i].Mascot);
            await Assert.That(WelcomeSceneCatalog.IsKnown(scene.Id)).IsTrue();
        }
    }

    [Test]
    public async Task TryParse_AcceptsWireAndEnumNames_RejectsUnknown()
    {
        await Assert.That(WelcomeSceneCatalog.TryParse("beacon-heart", out WelcomeSceneChoice wire)).IsTrue();
        await Assert.That(wire).IsEqualTo(WelcomeSceneChoice.BeaconHeart);
        await Assert.That(WelcomeSceneCatalog.TryParse("  SEAL-NIGHT-TIDE ", out WelcomeSceneChoice upper)).IsTrue();
        await Assert.That(upper).IsEqualTo(WelcomeSceneChoice.SealNightTide);
        await Assert.That(WelcomeSceneCatalog.TryParse("DrownedKeeper", out WelcomeSceneChoice named)).IsTrue();
        await Assert.That(named).IsEqualTo(WelcomeSceneChoice.DrownedKeeper);
        await Assert.That(WelcomeSceneCatalog.TryParse("auto", out _)).IsFalse();
        await Assert.That(WelcomeSceneCatalog.TryParse("nowhere", out _)).IsFalse();
        await Assert.That(WelcomeSceneCatalog.TryParse(string.Empty, out _)).IsFalse();
        await Assert.That(WelcomeSceneCatalog.TryParse(null, out _)).IsFalse();
        await Assert.That(WelcomeSceneCatalog.IsKnown((WelcomeSceneChoice)6)).IsFalse();
        await Assert.That(WelcomeSceneCatalog.IsKnown((WelcomeSceneChoice)byte.MaxValue)).IsFalse();
    }

    [Test]
    public async Task ScenesFor_MapsEveryMascotAndAlias()
    {
        IReadOnlyList<WelcomeSceneDescriptor> portopus = WelcomeSceneCatalog.ScenesFor("portopus");
        await Assert.That(portopus.Count).IsEqualTo(2);
        await Assert.That(portopus[0].Id).IsEqualTo(WelcomeSceneChoice.Transmission01);
        await Assert.That(portopus[1].Id).IsEqualTo(WelcomeSceneChoice.DrownedKeeper);
        await Assert.That(WelcomeSceneCatalog.ScenesFor("octopus").Count).IsEqualTo(2);
        await Assert.That(WelcomeSceneCatalog.ScenesFor("beacon")[0].Id).IsEqualTo(WelcomeSceneChoice.BeaconHeart);
        await Assert.That(WelcomeSceneCatalog.ScenesFor("beacon-buoy")[0].Id).IsEqualTo(WelcomeSceneChoice.BeaconHeart);
        await Assert.That(WelcomeSceneCatalog.ScenesFor("seal")[0].Id).IsEqualTo(WelcomeSceneChoice.SealNightTide);
        await Assert.That(WelcomeSceneCatalog.ScenesFor("harbor-seal")[0].Id).IsEqualTo(WelcomeSceneChoice.SealNightTide);
        await Assert.That(WelcomeSceneCatalog.ScenesFor("bosun-cat")[0].Id).IsEqualTo(WelcomeSceneChoice.BosunNightWatch);
        await Assert.That(WelcomeSceneCatalog.ScenesFor("bosun")[0].Id).IsEqualTo(WelcomeSceneChoice.BosunNightWatch);
        await Assert.That(WelcomeSceneCatalog.ScenesFor("hermit-shell")[0].Id).IsEqualTo(WelcomeSceneChoice.HermitSignal);
        await Assert.That(WelcomeSceneCatalog.ScenesFor("crab")[0].Id).IsEqualTo(WelcomeSceneChoice.HermitSignal);
        await Assert.That(WelcomeSceneCatalog.ScenesFor("nowhere").Count).IsEqualTo(0);
        await Assert.That(WelcomeSceneCatalog.ScenesFor(string.Empty).Count).IsEqualTo(0);
        await Assert.That(WelcomeSceneCatalog.TryNormalizeMascot("  BOSUN-CAT ", out string normalized)).IsTrue();
        await Assert.That(normalized).IsEqualTo("bosun-cat");
        await Assert.That(WelcomeSceneCatalog.TryNormalizeMascot("nowhere", out _)).IsFalse();
    }

    [Test]
    public async Task Picker_PinnedScene_WinsOverExplicitMascotAndLastScene()
    {
        UiSettings settings = UiSettings.Default with { WelcomeScene = "drowned-keeper" };
        for (int seed = 0; seed < 32; seed++)
        {
            WelcomeSceneChoice resolved = WelcomeScenePicker.Resolve(settings, "seal", seed, "drowned-keeper");
            await Assert.That(resolved).IsEqualTo(WelcomeSceneChoice.DrownedKeeper).Because($"seed {seed}");
        }
    }

    [Test]
    public async Task Picker_ExplicitMascot_PicksOnlyMatchingScenes()
    {
        for (int seed = 0; seed < 64; seed++)
        {
            WelcomeSceneChoice resolved = WelcomeScenePicker.Resolve(Auto(), "portopus", seed);
            await Assert.That(resolved is WelcomeSceneChoice.Transmission01 or WelcomeSceneChoice.DrownedKeeper)
                .IsTrue().Because($"seed {seed} gave {resolved}");
        }

        for (int seed = 0; seed < 8; seed++)
        {
            await Assert.That(WelcomeScenePicker.Resolve(Auto(), "seal", seed))
                .IsEqualTo(WelcomeSceneChoice.SealNightTide);
            await Assert.That(WelcomeScenePicker.Resolve(Auto(), "beacon", seed))
                .IsEqualTo(WelcomeSceneChoice.BeaconHeart);
        }
    }

    [Test]
    public async Task Picker_AutoMascot_PicksAcrossAllSixScenes_WhenCandidateIsBlank()
    {
        var seen = new HashSet<WelcomeSceneChoice>();
        for (int seed = 0; seed < 240; seed++)
        {
            seen.Add(WelcomeScenePicker.Resolve(AutoAllScenes(), explicitMascot: null, seed));
        }

        await Assert.That(seen.Count).IsEqualTo(6);
    }

    [Test]
    public async Task Picker_ConfiguredCandidate_SelectsMatchingScene_EvenInAutoMode()
    {
        foreach ((string candidate, WelcomeSceneChoice expected) in new[]
        {
            ("portopus", WelcomeSceneChoice.DrownedKeeper),
            ("beacon", WelcomeSceneChoice.BeaconHeart),
            ("bosun-cat", WelcomeSceneChoice.BosunNightWatch),
            ("hermit-shell", WelcomeSceneChoice.HermitSignal),
            ("seal", WelcomeSceneChoice.SealNightTide),
        })
        {
            UiSettings settings = Auto() with { MascotCandidate = candidate };
            for (int seed = 0; seed < 8; seed++)
            {
                WelcomeSceneChoice resolved = WelcomeScenePicker.Resolve(settings, explicitMascot: null, seed);
                if (candidate == "portopus")
                {
                    await Assert.That(resolved is WelcomeSceneChoice.Transmission01 or WelcomeSceneChoice.DrownedKeeper).IsTrue();
                }
                else
                {
                    await Assert.That(resolved).IsEqualTo(expected).Because(candidate);
                }
            }
        }
    }

    [Test]
    public async Task Picker_LastScene_ExcludedWhenMoreThanOneCandidate()
    {
        for (int seed = 0; seed < 64; seed++)
        {
            await Assert.That(WelcomeScenePicker.Resolve(Auto(), "portopus", seed, "transmission-01"))
                .IsEqualTo(WelcomeSceneChoice.DrownedKeeper).Because($"seed {seed}");
            await Assert.That(WelcomeScenePicker.Resolve(Auto(), "portopus", seed, "DrownedKeeper"))
                .IsEqualTo(WelcomeSceneChoice.Transmission01).Because($"seed {seed}");
        }

        for (int seed = 0; seed < 240; seed++)
        {
            WelcomeSceneChoice resolved = WelcomeScenePicker.Resolve(AutoAllScenes(), explicitMascot: null, seed, "beacon-heart");
            await Assert.That(resolved).IsNotEqualTo(WelcomeSceneChoice.BeaconHeart).Because($"seed {seed}");
        }
    }

    [Test]
    public async Task Picker_LastSceneFromSettings_ExcludedWhenArgumentOmitted()
    {
        UiSettings settings = AutoAllScenes() with { LastWelcomeScene = "hermit-signal" };
        for (int seed = 0; seed < 64; seed++)
        {
            await Assert.That(WelcomeScenePicker.Resolve(settings, explicitMascot: null, seed))
                .IsNotEqualTo(WelcomeSceneChoice.HermitSignal).Because($"seed {seed}");
        }
    }

    [Test]
    public async Task Picker_SingleCandidate_RepeatIsUnavoidable()
    {
        for (int seed = 0; seed < 8; seed++)
        {
            await Assert.That(WelcomeScenePicker.Resolve(Auto(), "seal", seed, "seal-night-tide"))
                .IsEqualTo(WelcomeSceneChoice.SealNightTide);
        }
    }

    [Test]
    public async Task Picker_DeterministicSeed_SameSeedSameScene()
    {
        foreach (int seed in new[] { 0, 1, 42, -7, int.MaxValue, int.MinValue })
        {
            WelcomeSceneChoice first = WelcomeScenePicker.Resolve(Auto(), explicitMascot: null, seed);
            WelcomeSceneChoice second = WelcomeScenePicker.Resolve(Auto(), explicitMascot: null, seed);
            await Assert.That(second).IsEqualTo(first).Because($"seed {seed}");
        }

        var distinct = new HashSet<WelcomeSceneChoice>();
        for (int seed = 0; seed < 64; seed++)
        {
            distinct.Add(WelcomeScenePicker.Resolve(Auto(), "portopus", seed));
        }

        await Assert.That(distinct.Count).IsEqualTo(2);
    }

    [Test]
    public async Task Picker_UnknownValues_FallBackToAutoPool()
    {
        UiSettings settings = AutoAllScenes() with { WelcomeScene = "nowhere" };
        for (int seed = 0; seed < 64; seed++)
        {
            WelcomeSceneChoice resolved = WelcomeScenePicker.Resolve(settings, explicitMascot: null, seed, "also-nowhere");
            await Assert.That(WelcomeSceneCatalog.IsKnown(resolved)).IsTrue().Because($"seed {seed}");
        }

        await Assert.That(WelcomeScenePicker.Resolve(settings, explicitMascot: null, 7, "also-nowhere"))
            .IsEqualTo(WelcomeScenePicker.Resolve(AutoAllScenes(), explicitMascot: null, 7, "also-nowhere"));
    }

    [Test]
    public async Task Picker_NonAutoMode_UsesSelectedMascotCandidate()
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
                .IsEqualTo(WelcomeSceneChoice.SealNightTide);
        }
    }

    [Test]
    public async Task Picker_RngOverload_RespectsPinAndExclusion()
    {
        using RandomNumberGenerator rng = RandomNumberGenerator.Create();
        UiSettings pinned = UiSettings.Default with { WelcomeScene = "bosun-night-watch" };
        await Assert.That(WelcomeScenePicker.Resolve(pinned, "portopus", rng))
            .IsEqualTo(WelcomeSceneChoice.BosunNightWatch);
        for (int i = 0; i < 32; i++)
        {
            WelcomeSceneChoice resolved = WelcomeScenePicker.Resolve(AutoAllScenes(), explicitMascot: null, rng, "beacon-heart");
            await Assert.That(resolved).IsNotEqualTo(WelcomeSceneChoice.BeaconHeart);
            await Assert.That(WelcomeSceneCatalog.IsKnown(resolved)).IsTrue();
        }
    }

    [Test]
    public async Task Picker_NullArguments_AreRefused()
    {
        await Assert.That(() => WelcomeScenePicker.Resolve(null!, explicitMascot: null, 1))
            .Throws<ArgumentNullException>();
        await Assert.That(() => WelcomeScenePicker.Resolve(
                Auto(), explicitMascot: null, (RandomNumberGenerator)null!))
            .Throws<ArgumentNullException>();
    }
}
