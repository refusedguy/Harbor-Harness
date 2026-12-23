namespace Harbor.Tui.CellForge.Effects;

/// <summary>Mutable effect timer carrying total and remaining milliseconds.</summary>
public sealed class EffectTimer
{
    private readonly float _totalMs;
    private readonly bool _reversed;
    private readonly bool _mirrored;
    private float _remainingMs;

    /// <summary>Creates a timer that runs for <paramref name="durationMs"/>.</summary>
    public EffectTimer(float durationMs, Ease ease = Ease.Linear)
        : this(durationMs, ease, reversed: false, mirrored: false)
    {
    }

    private EffectTimer(float durationMs, Ease ease, bool reversed, bool mirrored)
    {
        _totalMs = Math.Max(0f, durationMs);
        _remainingMs = _totalMs;
        Ease = ease;
        _reversed = reversed;
        _mirrored = mirrored;
    }

    /// <summary>Timer duration in milliseconds.</summary>
    public float TotalMs => _totalMs;

    /// <summary>Remaining time in milliseconds.</summary>
    public float RemainingMs => _remainingMs;

    /// <summary>Easing curve used by <see cref="Alpha"/>.</summary>
    public Ease Ease { get; }

    /// <summary>Normalized progress in the range 0 to 1.</summary>
    public float Alpha
    {
        get
        {
            if (_totalMs <= 0f)
            {
                return 1f;
            }

            float progress = Math.Clamp(1f - (_remainingMs / _totalMs), 0f, 1f);
            if (_mirrored)
            {
                progress = progress <= 0.5f ? progress * 2f : (1f - progress) * 2f;
            }

            return _reversed ? 1f - progress : progress;
        }
    }

    /// <summary>True when the timer has no time left.</summary>
    public bool Done => _remainingMs <= 0f;

    /// <summary>Advances the timer by <paramref name="deltaMs"/> milliseconds.</summary>
    public void Process(float deltaMs)
    {
        if (deltaMs <= 0f)
        {
            return;
        }

        _remainingMs = Math.Max(0f, _remainingMs - deltaMs);
    }

    /// <summary>Returns a timer that reads its alpha in reverse.</summary>
    public EffectTimer Reversed() => new(_totalMs, Ease, reversed: !_reversed, mirrored: _mirrored);

    /// <summary>Returns a timer that mirrors its progress around the midpoint.</summary>
    public EffectTimer Mirrored() => new(_totalMs, Ease, reversed: _reversed, mirrored: !_mirrored);
}
