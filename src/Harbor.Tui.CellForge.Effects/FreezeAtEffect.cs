using Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Effects;

/// <summary>Stops advancing its child once the effect reaches a fixed time.</summary>
public sealed class FreezeAtEffect : Effect
{
    private readonly Effect _inner;
    private readonly float _freezeAtMs;
    private float _elapsedMs;
    private bool _frozen;

    /// <summary>Runs <paramref name="inner"/> until <paramref name="freezeAtMs"/> elapses.</summary>
    public FreezeAtEffect(Effect inner, float freezeAtMs)
        : base(default)
    {
        ArgumentNullException.ThrowIfNull(inner);
        _inner = inner;
        _freezeAtMs = Math.Max(0f, freezeAtMs);
    }

    /// <summary>Runs <paramref name="inner"/> until <paramref name="freezeAtMs"/> elapses.</summary>
    public FreezeAtEffect(float freezeAtMs, Effect inner)
        : this(inner, freezeAtMs)
    {
    }

    /// <summary>Time at which the wrapper freezes in milliseconds.</summary>
    public float FreezeAtMs => _freezeAtMs;

    /// <summary>Elapsed time in milliseconds, capped at <see cref="FreezeAtMs"/>.</summary>
    public float ElapsedMs => _elapsedMs;

    /// <summary>True once the freeze point was reached.</summary>
    public bool IsFrozen => _frozen;

    /// <inheritdoc/>
    public override bool Done => _frozen || _inner.Done;

    /// <inheritdoc/>
    public override void Process(float deltaMs, ScreenBuffer buffer, Rect area)
    {
        if (_frozen || _inner.Done)
        {
            return;
        }

        if (_freezeAtMs <= 0f)
        {
            _frozen = true;
            return;
        }

        float remaining = _freezeAtMs - _elapsedMs;
        if (deltaMs >= remaining)
        {
            _inner.Process(remaining, buffer, area);
            _elapsedMs = _freezeAtMs;
            _frozen = true;
            return;
        }

        if (deltaMs > 0f)
        {
            _inner.Process(deltaMs, buffer, area);
            _elapsedMs += deltaMs;
        }
    }

    /// <inheritdoc/>
    public override void Reset()
    {
        _elapsedMs = 0f;
        _frozen = false;
        _inner.Reset();
    }
}
