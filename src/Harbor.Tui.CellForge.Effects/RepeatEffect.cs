using Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Effects;

/// <summary>Replays a child effect a fixed number of times.</summary>
public sealed class RepeatEffect : Effect
{
    private readonly Effect _inner;
    private readonly int _count;
    private int _completed;
    private bool _done;

    /// <summary>Repeats <paramref name="inner"/> <paramref name="count"/> times.</summary>
    public RepeatEffect(Effect inner, int count)
        : base(default)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
        _inner = inner;
        _count = count;
        _done = false;
    }

    /// <summary>Repeats <paramref name="inner"/> <paramref name="count"/> times.</summary>
    public RepeatEffect(int count, Effect inner)
        : this(inner, count)
    {
    }

    /// <summary>Total repetitions.</summary>
    public int Count => _count;

    /// <summary>Number of completed repetitions.</summary>
    public int Completed => _completed;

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

        _completed++;
        if (_completed >= _count)
        {
            _done = true;
            return;
        }

        _inner.Reset();
    }

    /// <inheritdoc/>
    public override void Reset()
    {
        _completed = 0;
        _done = false;
        _inner.Reset();
    }
}
