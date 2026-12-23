using Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Effects;

/// <summary>Waits for a number of milliseconds before forwarding frames to its child.</summary>
public sealed class DelayEffect : Effect
{
    private readonly float _delayMs;
    private readonly Effect _inner;
    private float _remainingDelayMs;

    /// <summary>Delays <paramref name="inner"/> by <paramref name="delayMs"/> milliseconds.</summary>
    public DelayEffect(float delayMs, Effect inner)
        : base(default)
    {
        ArgumentNullException.ThrowIfNull(inner);
        _delayMs = Math.Max(0f, delayMs);
        _remainingDelayMs = _delayMs;
        _inner = inner;
    }

    /// <summary>Delays <paramref name="inner"/> by <paramref name="delayMs"/> milliseconds.</summary>
    public DelayEffect(Effect inner, float delayMs)
        : this(delayMs, inner)
    {
    }

    /// <summary>Delay duration in milliseconds.</summary>
    public float DelayMs => _delayMs;

    /// <summary>Remaining delay in milliseconds.</summary>
    public float RemainingDelayMs => _remainingDelayMs;

    /// <inheritdoc/>
    public override bool Done => _remainingDelayMs <= 0f && _inner.Done;

    /// <inheritdoc/>
    public override void Process(float deltaMs, ScreenBuffer buffer, Rect area)
    {
        if (_remainingDelayMs > 0f)
        {
            if (deltaMs > 0f)
            {
                float consumed = Math.Min(_remainingDelayMs, deltaMs);
                _remainingDelayMs -= consumed;
                deltaMs -= consumed;
            }

            if (_remainingDelayMs > 0f)
            {
                return;
            }
        }

        _inner.Process(deltaMs, buffer, area);
    }

    /// <inheritdoc/>
    public override void Reset()
    {
        _remainingDelayMs = _delayMs;
        _inner.Reset();
    }
}
