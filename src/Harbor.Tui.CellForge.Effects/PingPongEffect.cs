using Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Effects;

/// <summary>Plays a child effect forward, then again in reverse.</summary>
public sealed class PingPongEffect : Effect
{
    private readonly Effect _inner;
    private readonly bool _startReversed;
    private bool _reversePass;
    private bool _done;

    /// <summary>Ping-pongs <paramref name="inner"/>, optionally starting on its reverse pass.</summary>
    public PingPongEffect(Effect inner, bool startReversed = false)
        : base(default)
    {
        ArgumentNullException.ThrowIfNull(inner);
        _inner = inner;
        _startReversed = startReversed;
        _inner.Reversed = startReversed;
    }

    /// <summary>True while the reverse pass is playing.</summary>
    public bool IsReversePass => _reversePass;

    /// <inheritdoc/>
    public override bool Done => _done;

    /// <inheritdoc/>
    public override void Process(float deltaMs, ScreenBuffer buffer, Rect area)
    {
        if (_done)
        {
            return;
        }

        _inner.Process(deltaMs, buffer, area);
        if (!_inner.Done)
        {
            return;
        }

        if (_reversePass)
        {
            _done = true;
            return;
        }

        _reversePass = true;
        _inner.Reset();
        _inner.Reversed = !_startReversed;
    }

    /// <inheritdoc/>
    public override void Reset()
    {
        _reversePass = false;
        _done = false;
        _inner.Reset();
        _inner.Reversed = _startReversed;
    }
}
