using Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Effects;

/// <summary>Reveals cells radially outward from the center of the area.</summary>
public sealed class Expand : Effect
{
    private readonly EffectTimer _timer;
    private Cell[]? _snapshot;

    public Expand(float durationMs = 300f, Ease ease = Ease.Linear, CellFilter filter = default)
        : base(default, filter)
    {
        _timer = new EffectTimer(durationMs, ease);
    }

    public EffectTimer Timer => _timer;
    public override bool Done => _timer.Done;

    public override void Process(float deltaMs, ScreenBuffer buffer, Rect area)
    {
        _timer.Process(deltaMs);
        float threshold = Reversed ? 1f - _timer.Alpha : _timer.Alpha;
        Rect clipped = FadeOps.Clip(buffer, area);
        if (_snapshot is null)
        {
            _snapshot = FadeOps.EnsureSnapshot(buffer, clipped, ref _snapshot);
        }

        Cell[] snapshot = _snapshot;
        ExpandOps.Radial(buffer, clipped, Filter, threshold, snapshot);
    }

    public override void Reset()
    {
        _timer.Reset();
        _snapshot = null;
    }
}

/// <summary>Stretches cells outward from the center line along one direction.</summary>
public sealed class Stretch : Effect
{
    private readonly EffectTimer _timer;
    private readonly Direction _direction;
    private Cell[]? _snapshot;

    public Stretch(Direction direction, float durationMs = 300f, Ease ease = Ease.Linear, CellFilter filter = default)
        : base(default, filter)
    {
        _direction = direction;
        _timer = new EffectTimer(durationMs, ease);
    }

    public EffectTimer Timer => _timer;
    public Direction Direction => _direction;
    public override bool Done => _timer.Done;

    public override void Process(float deltaMs, ScreenBuffer buffer, Rect area)
    {
        _timer.Process(deltaMs);
        float threshold = Reversed ? 1f - _timer.Alpha : _timer.Alpha;
        Rect clipped = FadeOps.Clip(buffer, area);
        if (_snapshot is null)
        {
            _snapshot = FadeOps.EnsureSnapshot(buffer, clipped, ref _snapshot);
        }

        Cell[] snapshot = _snapshot;
        ExpandOps.Axial(buffer, clipped, Filter, _direction, threshold, snapshot);
    }

    public override void Reset()
    {
        _timer.Reset();
        _snapshot = null;
    }
}

internal static class ExpandOps
{
    internal static void Radial(ScreenBuffer buffer, Rect clipped, CellFilter filter, float threshold, Cell[] snapshot)
    {
        var sampler = new PatternSampler(Pattern.Radial, clipped);
        for (int y = clipped.Y; y < clipped.Bottom; y++)
        {
            int row = (y - clipped.Y) * clipped.Width;
            for (int x = clipped.X; x < clipped.Right; x++)
            {
                Cell source = snapshot[row + (x - clipped.X)];
                if (!filter.Matches(in source, x, y, clipped)) continue;
                buffer.At(x, y) = sampler.Sample(x, y) > threshold ? Cell.Blank : source;
            }
        }
        WideCellGuard.Repair(buffer, clipped);
    }

    internal static void Axial(ScreenBuffer buffer, Rect clipped, CellFilter filter, Direction direction, float threshold, Cell[] snapshot)
    {
        bool horizontal = direction is Direction.Left or Direction.Right;
        float center = horizontal ? clipped.X + ((clipped.Width - 1) * 0.5f) : clipped.Y + ((clipped.Height - 1) * 0.5f);
        float half = Math.Max(1f, (horizontal ? clipped.Width : clipped.Height) * 0.5f);
        for (int y = clipped.Y; y < clipped.Bottom; y++)
        {
            int row = (y - clipped.Y) * clipped.Width;
            for (int x = clipped.X; x < clipped.Right; x++)
            {
                Cell source = snapshot[row + (x - clipped.X)];
                if (!filter.Matches(in source, x, y, clipped)) continue;
                float distance = MathF.Abs((horizontal ? x : y) - center) / half;
                buffer.At(x, y) = distance > threshold ? Cell.Blank : source;
            }
        }
        WideCellGuard.Repair(buffer, clipped);
    }
}
