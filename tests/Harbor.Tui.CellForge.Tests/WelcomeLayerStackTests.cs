using Harbor.Tui.CellForge.Welcome;

namespace Harbor.Tui.CellForge.Tests;

/// <summary>Welcome layer stack order, switches and reduced-motion rules.</summary>
public sealed class WelcomeLayerStackTests
{
    [Test]
    public async Task PaintOrder_RootFirstOverlayLast_OnePostFx()
    {
        int declaredCount = WelcomeLayerStack.Count;
        await Assert.That(declaredCount).IsEqualTo(7);
        await Assert.That(WelcomeLayerStack.PaintOrder[0]).IsEqualTo(WelcomeLayerId.SceneRoot);
        await Assert.That(WelcomeLayerStack.PaintOrder[^1]).IsEqualTo(WelcomeLayerId.Overlay);
        int postFxCount = 0;
        foreach (WelcomeLayerId id in WelcomeLayerStack.PaintOrder)
        {
            postFxCount += id == WelcomeLayerId.PostFx ? 1 : 0;
        }

        await Assert.That(postFxCount).IsEqualTo(1);
    }

    [Test]
    public async Task Defaults_EffectsOnPostFxOff()
    {
        var stack = new WelcomeLayerStack();
        await Assert.That(stack.IsEnabled(WelcomeLayerId.PostFx)).IsFalse();
        await Assert.That(stack.IsEnabled(WelcomeLayerId.SceneRoot)).IsTrue();
        await Assert.That(stack.IsEnabled(WelcomeLayerId.Overlay)).IsTrue();
        await Assert.That(stack.EffectiveIntensity(WelcomeLayerId.LightBeamFog, reducedMotion: false)).IsEqualTo(1f);
        await Assert.That(stack.EffectiveIntensity(WelcomeLayerId.PostFx, reducedMotion: false)).IsEqualTo(0f);
    }

    [Test]
    public async Task Intensity_ClampsAndDisableZeroes()
    {
        var stack = new WelcomeLayerStack();
        stack.SetIntensity(WelcomeLayerId.Particles, 2.5f);
        await Assert.That(stack.IntensityOf(WelcomeLayerId.Particles)).IsEqualTo(1f);
        stack.SetIntensity(WelcomeLayerId.Particles, -1f);
        await Assert.That(stack.IntensityOf(WelcomeLayerId.Particles)).IsEqualTo(0f);
        stack.SetIntensity(WelcomeLayerId.WaterReflection, 0.5f);
        stack.SetEnabled(WelcomeLayerId.WaterReflection, false);
        await Assert.That(stack.EffectiveIntensity(WelcomeLayerId.WaterReflection, reducedMotion: false)).IsEqualTo(0f);
        await Assert.That(stack.IntensityOf(WelcomeLayerId.WaterReflection)).IsEqualTo(0.5f);
    }

    [Test]
    public async Task ReducedMotion_ForcesPostFxOffOnly()
    {
        var stack = new WelcomeLayerStack();
        stack.SetEnabled(WelcomeLayerId.PostFx, true);
        stack.SetIntensity(WelcomeLayerId.PostFx, 0.8f);
        await Assert.That(stack.PostFxActive(reducedMotion: false)).IsTrue();
        await Assert.That(stack.PostFxActive(reducedMotion: true)).IsFalse();
        await Assert.That(stack.EffectiveIntensity(WelcomeLayerId.LightBeamFog, reducedMotion: true)).IsEqualTo(1f);
        await Assert.That(stack.EffectiveIntensity(WelcomeLayerId.Overlay, reducedMotion: true)).IsEqualTo(1f);
    }

    [Test]
    public async Task AllEffectLayersZero_MapsToZeroSceneIntensities()
    {
        var stack = new WelcomeLayerStack();
        stack.SetEnabled(WelcomeLayerId.PostFx, true);
        foreach (WelcomeLayerId id in WelcomeLayerStack.PaintOrder)
        {
            if (id is WelcomeLayerId.SceneRoot or WelcomeLayerId.Overlay)
            {
                continue;
            }

            stack.SetIntensity(id, 0f);
        }

        var mapped = stack.ToSceneIntensities(reducedMotion: false);
        await Assert.That(mapped.Light).IsEqualTo(0f);
        await Assert.That(mapped.Water).IsEqualTo(0f);
        await Assert.That(mapped.Particles).IsEqualTo(0f);
        await Assert.That(mapped.Mascot).IsEqualTo(0f);
        await Assert.That(mapped.PostFx).IsEqualTo(0f);
    }
}
