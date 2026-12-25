using Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Effects;

/// <summary>Remaps the alpha of a child effect, optionally driven by its own envelope timer.</summary>
public sealed class RemapAlphaEffect : Effect
{
    private readonly Effect _inner;
    private readonly Ease _ease;
    private readonly float _minAlpha;
    private readonly float _maxAlpha;
    private readonly EffectTimer? _timer;

    /// <summary>Remaps the child's own alpha through <paramref name="ease"/> into a new range.</summary>
    public RemapAlphaEffect(Effect inner, Ease ease = Ease.Linear, float minAlpha = 0f, float maxAlpha = 1f)
        : base(default)
    {
        ArgumentNullException.ThrowIfNull(inner);
        _inner = inner;
        _ease = ease;
        _minAlpha = minAlpha;
        _maxAlpha = maxAlpha;
    }

    /// <summary>Drives the child's alpha from <paramref name="timer"/> into a new range.</summary>
    public RemapAlphaEffect(Effect inner, EffectTimer timer, float minAlpha = 0f, float maxAlpha = 1f)
        : this(inner, Ease.Linear, minAlpha, maxAlpha)
    {
        _timer = timer ?? throw new ArgumentNullException(nameof(timer));
    }

    /// <summary>Optional envelope timer driving the remap.</summary>
    public EffectTimer? Timer => _timer;

    /// <summary>Lower bound of the remapped alpha range.</summary>
    public float MinAlpha => _minAlpha;

    /// <summary>Upper bound of the remapped alpha range.</summary>
    public float MaxAlpha => _maxAlpha;

    /// <inheritdoc/>
    public override bool Done => _inner.Done;

    /// <inheritdoc/>
    public override void Process(float deltaMs, ScreenBuffer buffer, Rect area)
    {
        if (_timer is not null)
        {
            _timer.Process(deltaMs);
            _inner.Alpha = Remap(_timer.Alpha);
        }

        _inner.Process(deltaMs, buffer, area);

        if (_timer is null)
        {
            _inner.Alpha = Remap(_inner.Alpha);
        }
    }

    /// <inheritdoc/>
    public override void Reset()
    {
        _timer?.Reset();
        _inner.Reset();
    }

    private float Remap(float alpha)
    {
        float eased = EaseMath.Evaluate(_ease, Math.Clamp(alpha, 0f, 1f));
        return _minAlpha + ((_maxAlpha - _minAlpha) * eased);
    }
}
