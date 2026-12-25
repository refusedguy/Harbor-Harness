namespace Harbor.Tui.CellForge.Effects;

/// <summary>Mutable effect timer carrying total and remaining milliseconds.</summary>
public sealed class EffectTimer
{
    private readonly bool _reversed;
    private readonly bool _mirrored;
    private float _totalMs;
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

    /// <summary>Elapsed time in milliseconds.</summary>
    public float ElapsedMs => _totalMs - _remainingMs;

    /// <summary>Easing curve used by <see cref="Alpha"/>.</summary>
    public Ease Ease { get; set; }

    /// <summary>Raw progress in the range 0 to 1 without ease or mirror/reverse.</summary>
    public float Progress => _totalMs <= 0f ? 1f : Math.Clamp(1f - (_remainingMs / _totalMs), 0f, 1f);

    /// <summary>Normalized progress in the range 0 to 1 with easing applied.</summary>
    public float Alpha
    {
        get
        {
            float progress = Progress;
            if (_mirrored)
            {
                progress = progress <= 0.5f ? progress * 2f : (1f - progress) * 2f;
            }

            if (_reversed)
            {
                progress = 1f - progress;
            }

            return EaseMath.Evaluate(Ease, progress);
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

    /// <summary>Restarts this timer with its original duration.</summary>
    public void Reset() => _remainingMs = _totalMs;

    /// <summary>Restarts this timer with a new duration.</summary>
    public void Reset(float durationMs)
    {
        _totalMs = Math.Max(0f, durationMs);
        _remainingMs = _totalMs;
    }

    /// <summary>Alias for <see cref="Reset()"/>.</summary>
    public void Restart() => Reset();

    /// <summary>Returns a timer that reads its alpha in reverse.</summary>
    public EffectTimer Reversed() => new(_totalMs, Ease, reversed: !_reversed, mirrored: _mirrored);

    /// <summary>Returns a timer that mirrors its progress around the midpoint.</summary>
    public EffectTimer Mirrored() => new(_totalMs, Ease, reversed: _reversed, mirrored: !_mirrored);

    /// <summary>Returns a copy preserving duration, ease, state and orientation.</summary>
    public EffectTimer Clone()
    {
        var copy = new EffectTimer(_totalMs, Ease, _reversed, _mirrored);
        copy._remainingMs = _remainingMs;
        return copy;
    }
}
