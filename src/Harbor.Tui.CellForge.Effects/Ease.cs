namespace Harbor.Tui.CellForge.Effects;

/// <summary>Easing curve applied to a normalized effect progress value.</summary>
public enum Ease : byte
{
    Linear = 0,
    QuadIn = 1,
    QuadOut = 2,
    QuadInOut = 3,
    CubicIn = 4,
    CubicOut = 5,
    CubicInOut = 6,
    SineInOut = 7,
    QuartOut = 8,
    ExpoOut = 9,
    BackOut = 10,
    ElasticOut = 11,
    BounceOut = 12,
}

/// <summary>Evaluates normalized easing curves.</summary>
public static class EaseMath
{
    private const float BackC1 = 1.70158f;
    private const float BackC3 = BackC1 + 1f;

    /// <summary>Applies <paramref name="ease"/> to <paramref name="t"/>.</summary>
    public static float Evaluate(Ease ease, float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        switch (ease)
        {
            case Ease.QuadIn: return t * t;
            case Ease.QuadOut: { float u = 1f - t; return 1f - (u * u); }
            case Ease.QuadInOut:
                return t < 0.5f ? 2f * t * t : 1f - (2f * (1f - t) * (1f - t));
            case Ease.CubicIn: return t * t * t;
            case Ease.CubicOut: { float u = 1f - t; return 1f - (u * u * u); }
            case Ease.CubicInOut:
                if (t < 0.5f) return 4f * t * t * t;
                { float u = 1f - t; return 1f - (4f * u * u * u); }
            case Ease.SineInOut: return -(MathF.Cos(MathF.PI * t) - 1f) * 0.5f;
            case Ease.QuartOut: { float u = 1f - t; return 1f - (u * u * u * u); }
            case Ease.ExpoOut: return t >= 1f ? 1f : 1f - MathF.Pow(2f, -10f * t);
            case Ease.BackOut:
            {
                float u = t - 1f;
                return 1f + (BackC3 * u * u * u) + (BackC1 * u * u);
            }
            case Ease.ElasticOut:
                if (t <= 0f) return 0f;
                if (t >= 1f) return 1f;
                return (MathF.Pow(2f, -10f * t) * MathF.Sin(((t * 10f) - 0.75f) * (2f * MathF.PI / 3f))) + 1f;
            case Ease.BounceOut: return BounceOut(t);
            default: return t;
        }
    }

    /// <summary>Applies <paramref name="ease"/> to <paramref name="t"/>.</summary>
    public static float Apply(Ease ease, float t) => Evaluate(ease, t);

    private static float BounceOut(float t)
    {
        const float n1 = 7.5625f;
        const float d1 = 2.75f;
        if (t < 1f / d1) return n1 * t * t;
        if (t < 2f / d1)
        {
            t -= 1.5f / d1;
            return (n1 * t * t) + 0.75f;
        }
        if (t < 2.5f / d1)
        {
            t -= 2.25f / d1;
            return (n1 * t * t) + 0.9375f;
        }
        t -= 2.625f / d1;
        return (n1 * t * t) + 0.984375f;
    }
}

/// <summary>Extension helpers for <see cref="Ease"/>.</summary>
public static class EaseExtensions
{
    public static float Evaluate(this Ease ease, float t) => EaseMath.Evaluate(ease, t);
    public static float Apply(this Ease ease, float t) => EaseMath.Evaluate(ease, t);
}
