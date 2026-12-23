using Harbor.Tui.CellForge.Effects;
using Engine = Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Tests;

public sealed class EffectsPatternTests
{
    private static readonly Engine.Rect Area = new(0, 0, 9, 5);

    [Test]
    public async Task Every_Pattern_Stays_Normalized()
    {
        foreach (Pattern pattern in Enum.GetValues<Pattern>())
        {
            var sampler = new PatternSampler(pattern, Area, seed: 7u);
            for (int y = -1; y <= Area.Bottom; y++)
            {
                for (int x = -1; x <= Area.Right; x++)
                {
                    float value = sampler.Sample(x, y);
                    await Assert.That(value).IsGreaterThanOrEqualTo(0f);
                    await Assert.That(value).IsLessThanOrEqualTo(1f);
                }
            }
        }
    }

    [Test]
    public async Task Radial_Grows_From_Center_And_Inverted_Complements_It()
    {
        var radial = new PatternSampler(Pattern.Radial, Area);
        float center = radial.Sample(4, 2);
        float corner = radial.Sample(0, 0);
        await Assert.That(center).IsLessThan(corner);
        await Assert.That(center).IsEqualTo(0f);
        await Assert.That(corner).IsEqualTo(1f);

        var inverted = new PatternSampler(Pattern.Inverted, Area);
        await Assert.That(inverted.Sample(0, 0)).IsEqualTo(0f);
        await Assert.That(inverted.Sample(4, 2)).IsEqualTo(1f);
        await Assert.That(inverted.Sample(2, 1)).IsEqualTo(1f - radial.Sample(2, 1));
    }

    [Test]
    public async Task Sweep_And_Diagonal_Follow_Axis_Order()
    {
        var sweep = new PatternSampler(Pattern.Sweep, Area);
        await Assert.That(sweep.Sample(0, 2)).IsEqualTo(0f);
        await Assert.That(sweep.Sample(8, 2)).IsEqualTo(1f);
        await Assert.That(sweep.Sample(2, 4)).IsEqualTo(sweep.Sample(2, 0));

        var diagonal = new PatternSampler(Pattern.Diagonal, Area);
        await Assert.That(diagonal.Sample(0, 0)).IsEqualTo(0f);
        await Assert.That(diagonal.Sample(8, 4)).IsEqualTo(1f);
        await Assert.That(diagonal.Sample(4, 2)).IsEqualTo(0.5f);
    }

    [Test]
    public async Task Dissolve_Is_Deterministic_And_Seed_Sensitive()
    {
        var a = new PatternSampler(Pattern.Dissolve, Area, 99u);
        var b = new PatternSampler(Pattern.Dissolve, Area, 99u);
        var c = new PatternSampler(Pattern.Dissolve, Area, 100u);
        int differences = 0;
        for (int y = 0; y < Area.Height; y++)
        {
            for (int x = 0; x < Area.Width; x++)
            {
                float first = a.Sample(x, y);
                await Assert.That(first).IsEqualTo(b.Sample(x, y));
                if (first != c.Sample(x, y))
                {
                    differences++;
                }
            }
        }

        await Assert.That(differences).IsGreaterThan(0);
    }

    [Test]
    public async Task Wave_And_Combined_Are_Bounded_And_Vary()
    {
        var wave = new PatternSampler(Pattern.Wave, Area);
        var combined = new PatternSampler(Pattern.Combined, Area);
        float minWave = 1f;
        float maxWave = 0f;
        for (int y = 0; y < Area.Height; y++)
        {
            for (int x = 0; x < Area.Width; x++)
            {
                float value = wave.Sample(x, y);
                minWave = MathF.Min(minWave, value);
                maxWave = MathF.Max(maxWave, value);
                await Assert.That(combined.Sample(x, y)).IsEqualTo(PatternSampler.Sample(Pattern.Combined, x, y, Area));
            }
        }

        await Assert.That(maxWave).IsGreaterThan(minWave);
        await Assert.That(combined.Sample(0, 0)).IsEqualTo(0.5f);
        await Assert.That(combined.Sample(8, 4)).IsEqualTo(1f);
    }
}
