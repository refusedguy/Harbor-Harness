using Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Effects;

/// <summary>Direction of travel for motion-based effects.</summary>
public enum Direction : byte
{
    Left = 0,
    Right = 1,
    Up = 2,
    Down = 3,
}

/// <summary>Reveals cells along a directional sweep.</summary>
public sealed class SweepIn : Effect
{
    private readonly EffectTimer _timer;
    private readonly Direction _direction;

    public SweepIn(Direction direction, float durationMs = 300f, Ease ease = Ease.Linear, CellFilter filter = default)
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
        MotionOps.Sweep(buffer, area, Filter, _direction, threshold, reveal: true);
    }

    public override void Reset() => _timer.Reset();
}

/// <summary>Removes cells along a directional sweep.</summary>
public sealed class SweepOut : Effect
{
    private readonly EffectTimer _timer;
    private readonly Direction _direction;

    public SweepOut(Direction direction, float durationMs = 300f, Ease ease = Ease.Linear, CellFilter filter = default)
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
        MotionOps.Sweep(buffer, area, Filter, _direction, threshold, reveal: false);
    }

    public override void Reset() => _timer.Reset();
}

internal static class MotionOps
{
    internal static float Axis(int x, int y, Rect rect, Direction direction, out float extent)
    {
        switch (direction)
        {
            case Direction.Left:
                extent = Math.Max(1, rect.Width - 1);
                return rect.Right - 1 - x;
            case Direction.Right:
                extent = Math.Max(1, rect.Width - 1);
                return x - rect.X;
            case Direction.Up:
                extent = Math.Max(1, rect.Height - 1);
                return rect.Bottom - 1 - y;
            default:
                extent = Math.Max(1, rect.Height - 1);
                return y - rect.Y;
        }
    }

    internal static void Sweep(
        ScreenBuffer buffer,
        Rect area,
        CellFilter filter,
        Direction direction,
        float threshold,
        bool reveal)
    {
        Rect clipped = FadeOps.Clip(buffer, area);
        for (int y = clipped.Y; y < clipped.Bottom; y++)
        {
            for (int x = clipped.X; x < clipped.Right; x++)
            {
                ref Cell cell = ref buffer.At(x, y);
                if (cell.Width == Cell.WSkip || !filter.Matches(in cell, x, y, clipped)) continue;
                float axis = Axis(x, y, clipped, direction, out float extent) / extent;
                bool hide = reveal ? axis > threshold : axis <= threshold;
                if (hide) cell = Cell.Blank;
            }
        }
        WideCellGuard.Repair(buffer, clipped);
    }
}
