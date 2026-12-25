using Harbor.Tui.CellForge.Brand;
using Harbor.Tui.CellForge.Raster.Welcome;
using Harbor.Tui.CellForge.Welcome;

namespace Harbor.Tui.CellForge.Tests;

/// <summary>Six-scene welcome catalog ids, wire names, labels and mascot mapping.</summary>
public sealed class WelcomeSceneCatalogTests
{
    [Test]
    public async Task Catalog_HasSixScenesInDeclarationOrder()
    {
        int declaredCount = WelcomeSceneCatalog.Count;
        await Assert.That(declaredCount).IsEqualTo(6);
        await Assert.That(WelcomeSceneCatalog.All.Count).IsEqualTo(6);
        await Assert.That(WelcomeSceneCatalog.All[0].Id).IsEqualTo(WelcomeSceneId.BeaconHeart);
        await Assert.That(WelcomeSceneCatalog.All[1].Id).IsEqualTo(WelcomeSceneId.SealNightTide);
        await Assert.That(WelcomeSceneCatalog.All[2].Id).IsEqualTo(WelcomeSceneId.Transmission01);
        await Assert.That(WelcomeSceneCatalog.All[3].Id).IsEqualTo(WelcomeSceneId.DrownedKeeper);
        await Assert.That(WelcomeSceneCatalog.All[4].Id).IsEqualTo(WelcomeSceneId.BosunNightWatch);
        await Assert.That(WelcomeSceneCatalog.All[5].Id).IsEqualTo(WelcomeSceneId.HermitSignal);
    }

    [Test]
    public async Task Catalog_WireNamesLabelsAndMascotsMatchPlan()
    {
        (string Wire, string Label, MascotCandidateId Mascot)[] expected =
        [
            ("beacon-heart", "Beacon Heart", MascotCandidateId.BeaconBuoy),
            ("seal-night-tide", "Seal of the Night Tide", MascotCandidateId.HarborSeal),
            ("transmission-01", "Transmission 01", MascotCandidateId.Portopus),
            ("drowned-keeper", "Drowned Keeper", MascotCandidateId.Portopus),
            ("bosun-night-watch", "Bosun Night Watch", MascotCandidateId.BosunCat),
            ("hermit-signal", "Hermit Signal", MascotCandidateId.HermitShell),
        ];
        for (int i = 0; i < expected.Length; i++)
        {
            WelcomeSceneDescriptor scene = WelcomeSceneCatalog.All[i];
            await Assert.That(scene.WireName).IsEqualTo(expected[i].Wire).Because(expected[i].Wire);
            await Assert.That(scene.Label).IsEqualTo(expected[i].Label).Because(expected[i].Wire);
            await Assert.That(scene.Mascot).IsEqualTo(expected[i].Mascot).Because(expected[i].Wire);
            await Assert.That(WelcomeSceneCatalog.ToWire(scene.Id)).IsEqualTo(expected[i].Wire);
            await Assert.That(WelcomeSceneCatalog.MascotFor(scene.Id)).IsEqualTo(expected[i].Mascot);
            await Assert.That(WelcomeSceneCatalog.IsKnown(scene.Id)).IsTrue();
        }
    }

    [Test]
    public async Task TryParse_AcceptsWireAndEnumNames_RejectsUnknown()
    {
        await Assert.That(WelcomeSceneCatalog.TryParse("beacon-heart", out WelcomeSceneId wire)).IsTrue();
        await Assert.That(wire).IsEqualTo(WelcomeSceneId.BeaconHeart);
        await Assert.That(WelcomeSceneCatalog.TryParse("  SEAL-NIGHT-TIDE ", out WelcomeSceneId upper)).IsTrue();
        await Assert.That(upper).IsEqualTo(WelcomeSceneId.SealNightTide);
        await Assert.That(WelcomeSceneCatalog.TryParse("DrownedKeeper", out WelcomeSceneId named)).IsTrue();
        await Assert.That(named).IsEqualTo(WelcomeSceneId.DrownedKeeper);
        await Assert.That(WelcomeSceneCatalog.TryParse("auto", out _)).IsFalse();
        await Assert.That(WelcomeSceneCatalog.TryParse("nowhere", out _)).IsFalse();
        await Assert.That(WelcomeSceneCatalog.TryParse(string.Empty, out _)).IsFalse();
        await Assert.That(WelcomeSceneCatalog.TryParse(null, out _)).IsFalse();
        await Assert.That(WelcomeSceneCatalog.IsKnown((WelcomeSceneId)6)).IsFalse();
        await Assert.That(WelcomeSceneCatalog.IsKnown((WelcomeSceneId)byte.MaxValue)).IsFalse();
    }

    [Test]
    public async Task ScenesFor_MapsEveryMascot()
    {
        IReadOnlyList<WelcomeSceneDescriptor> portopus = WelcomeSceneCatalog.ScenesFor(MascotCandidateId.Portopus);
        await Assert.That(portopus.Count).IsEqualTo(2);
        await Assert.That(portopus[0].Id).IsEqualTo(WelcomeSceneId.Transmission01);
        await Assert.That(portopus[1].Id).IsEqualTo(WelcomeSceneId.DrownedKeeper);
        await Assert.That(WelcomeSceneCatalog.ScenesFor(MascotCandidateId.BeaconBuoy)[0].Id)
            .IsEqualTo(WelcomeSceneId.BeaconHeart);
        await Assert.That(WelcomeSceneCatalog.ScenesFor(MascotCandidateId.HarborSeal)[0].Id)
            .IsEqualTo(WelcomeSceneId.SealNightTide);
        await Assert.That(WelcomeSceneCatalog.ScenesFor(MascotCandidateId.BosunCat)[0].Id)
            .IsEqualTo(WelcomeSceneId.BosunNightWatch);
        await Assert.That(WelcomeSceneCatalog.ScenesFor(MascotCandidateId.HermitShell)[0].Id)
            .IsEqualTo(WelcomeSceneId.HermitSignal);
        await Assert.That(WelcomeSceneCatalog.ScenesFor((MascotCandidateId)byte.MaxValue).Count).IsEqualTo(0);
    }
}
