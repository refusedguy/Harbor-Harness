using Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Effects;

/// <summary>Reveals cells radially outward from the center of the area.</summary>
public sealed class Expand : Effect
{
    private readonly EffectTimer _timer;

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
        ExpandOps.Radial(buffer, area, Filter, threshold);
    }

    public override void Reset() => _timer.Reset();
}

/// <summary>Stretches cells outward from the center line along one direction.</summary>
public sealed class Stretch : Effect
{
    private readonly EffectTimer _timer;
    private readonly Direction _direction;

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
        ExpandOps.Axial(buffer, area, Filter, _direction, threshold);
    }

    public override void Reset() => _timer.Reset();
}

internal static class ExpandOps
{
    internal static void Radial(ScreenBuffer buffer, Rect area, CellFilter filter, float threshold)
    {
        Rect clipped = FadeOps.Clip(buffer, area);
        var sampler = new PatternSampler(Pattern.Radial, clipped);
        for (int y = clipped.Y; y < clipped.Bottom; y++)
        {
            for (int x = clipped.X; x < clipped.Right; x++)
            {
                ref Cell cell = ref buffer.At(x, y);
                if (cell.Width == Cell.WSkip || !filter.Matches(in cell, x, y, clipped)) continue;
                if (sampler.Sample(x, y) > threshold) cell = Cell.Blank;
            }
        }
        WideCellGuard.Repair(buffer, clipped);
    }

    internal static void Axial(ScreenBuffer buffer, Rect area, CellFilter filter, Direction direction, float threshold)
    {
        Rect clipped = FadeOps.Clip(buffer, area);
        bool horizontal = direction is Direction.Left or Direction.Right;
        float center = horizontal ? clipped.X + ((clipped.Width - 1) * 0.5f) : clipped.Y + ((clipped.Height - 1) * 0.5f);
        float half = Math.Max(1f, (horizontal ? clipped.Width : clipped.Height) * 0.5f);
        for (int y = clipped.Y; y < clipped.Bottom; y++)
        {
            for (int x = clipped.X; x < clipped.Right; x++)
            {
                ref Cell cell = ref buffer.At(x, y);
                if (cell.Width == Cell.WSkip || !filter.Matches(in cell, x, y, clipped)) continue;
                float distance = MathF.Abs((horizontal ? x : y) - center) / half;
                if (distance > threshold) cell = Cell.Blank;
            }
        }
        WideCellGuard.Repair(buffer, clipped);
    }
}
