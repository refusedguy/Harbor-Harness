using Harbor.Tui.CellForge.Effects;

namespace Harbor.Tui.CellForge.Tests;

public sealed class EffectsTimerTests
{
    [Test]
    public async Task Ease_Curves_Keep_Endpoints()
    {
        foreach (Ease ease in Enum.GetValues<Ease>())
        {
            float start = EaseMath.Evaluate(ease, 0f);
            float end = EaseMath.Evaluate(ease, 1f);
            await Assert.That(MathF.Abs(start)).IsLessThan(0.0001f);
            await Assert.That(MathF.Abs(end - 1f)).IsLessThan(0.0001f);
            await Assert.That(ease.Evaluate(0.25f)).IsEqualTo(EaseMath.Apply(ease, 0.25f));
        }
    }

    [Test]
    public async Task Ease_Curves_Have_Expected_Shapes()
    {
        await Assert.That(Ease.QuadIn.Evaluate(0.5f)).IsEqualTo(0.25f);
        await Assert.That(Ease.QuadOut.Evaluate(0.5f)).IsEqualTo(0.75f);
        await Assert.That(Ease.QuadInOut.Evaluate(0.5f)).IsEqualTo(0.5f);
        await Assert.That(Ease.CubicOut.Evaluate(0.5f)).IsEqualTo(0.875f);
        await Assert.That(Ease.BackOut.Evaluate(0.7f)).IsGreaterThan(1f);
        await Assert.That(Ease.BounceOut.Evaluate(0.9f)).IsLessThan(1f);
    }

    [Test]
    public async Task Timer_Advances_Alpha_And_Completes()
    {
        var timer = new EffectTimer(100f, Ease.Linear);
        await Assert.That(timer.Alpha).IsEqualTo(0f);
        await Assert.That(timer.Done).IsFalse();
        timer.Process(25f);
        await Assert.That(timer.RemainingMs).IsEqualTo(75f);
        await Assert.That(timer.Alpha).IsEqualTo(0.25f);
        timer.Process(200f);
        await Assert.That(timer.Done).IsTrue();
        await Assert.That(timer.Alpha).IsEqualTo(1f);
        await Assert.That(timer.RemainingMs).IsEqualTo(0f);
    }

    [Test]
    public async Task Timer_Applies_Ease_And_Supports_Reset_And_Reuse()
    {
        var timer = new EffectTimer(100f, Ease.QuadIn);
        timer.Process(50f);
        await Assert.That(timer.Alpha).IsEqualTo(0.25f);
        timer.Reset();
        await Assert.That(timer.Alpha).IsEqualTo(0f);
        await Assert.That(timer.Done).IsFalse();
        timer.Reset(20f);
        await Assert.That(timer.TotalMs).IsEqualTo(20f);
        timer.Process(20f);
        await Assert.That(timer.Done).IsTrue();
        timer.Restart();
        await Assert.That(timer.RemainingMs).IsEqualTo(20f);
    }

    [Test]
    public async Task Timer_Reversed_And_Mirrored_Transform_Progress()
    {
        var forward = new EffectTimer(100f);
        forward.Process(25f);
        var reversed = forward.Reversed();
        reversed.Process(25f);
        await Assert.That(reversed.Alpha).IsEqualTo(0.75f);

        var mirrored = new EffectTimer(100f).Mirrored();
        mirrored.Process(25f);
        await Assert.That(mirrored.Alpha).IsEqualTo(0.5f);
        mirrored.Process(25f);
        await Assert.That(mirrored.Alpha).IsEqualTo(1f);
        mirrored.Process(50f);
        await Assert.That(mirrored.Alpha).IsEqualTo(0f);
    }

    [Test]
    public async Task Timer_Zero_Duration_Is_Immediately_Done()
    {
        var timer = new EffectTimer(0f);
        await Assert.That(timer.Done).IsTrue();
        await Assert.That(timer.Alpha).IsEqualTo(1f);
    }

    [Test]
    public async Task Rng_Is_Deterministic_And_In_Range()
    {
        var a = new EffectRng(12345u);
        var b = new EffectRng(12345u);
        uint first = a.Next();
        await Assert.That(first).IsNotEqualTo(0u);
        await Assert.That(b.Next()).IsEqualTo(first);
        var c = new EffectRng(12345u);
        var d = new EffectRng(12345u);
        for (int i = 0; i < 32; i++)
        {
            uint value = c.Next();
            await Assert.That(value).IsEqualTo(d.Next());
            float f = c.NextFloat();
            await Assert.That(f).IsEqualTo(d.NextFloat());
            await Assert.That(f).IsGreaterThanOrEqualTo(0f);
            await Assert.That(f).IsLessThan(1f);
            int n = c.NextInt(7);
            await Assert.That(n).IsEqualTo(d.NextInt(7));
            await Assert.That(n).IsGreaterThanOrEqualTo(0);
            await Assert.That(n).IsLessThan(7);
        }
        var zero = new EffectRng(0u);
        await Assert.That(zero.Next()).IsNotEqualTo(0u);
    }
}
