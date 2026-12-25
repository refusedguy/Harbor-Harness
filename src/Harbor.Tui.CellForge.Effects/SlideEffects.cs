using Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Effects;

/// <summary>Slides cells into their painted positions toward a direction.</summary>
public sealed class SlideIn : Effect
{
    private readonly EffectTimer _timer;
    private readonly Direction _direction;

    public SlideIn(Direction direction, float durationMs = 300f, Ease ease = Ease.Linear)
        : base(default)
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
        float progress = Reversed ? 1f - _timer.Alpha : _timer.Alpha;
        float remaining = 1f - progress;
        float dx = _direction switch
        {
            Direction.Right => -remaining,
            Direction.Left => remaining,
            _ => 0f,
        };
        float dy = _direction switch
        {
            Direction.Down => -remaining,
            Direction.Up => remaining,
            _ => 0f,
        };
        SlideOps.Shift(buffer, area, dx, dy);
    }

    public override void Reset() => _timer.Reset();
}

/// <summary>Slides cells out of place toward a direction.</summary>
public sealed class SlideOut : Effect
{
    private readonly EffectTimer _timer;
    private readonly Direction _direction;

    public SlideOut(Direction direction, float durationMs = 300f, Ease ease = Ease.Linear)
        : base(default)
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
        float progress = Reversed ? 1f - _timer.Alpha : _timer.Alpha;
        float dx = _direction switch
        {
            Direction.Right => progress,
            Direction.Left => -progress,
            _ => 0f,
        };
        float dy = _direction switch
        {
            Direction.Down => progress,
            Direction.Up => -progress,
            _ => 0f,
        };
        SlideOps.Shift(buffer, area, dx, dy);
    }

    public override void Reset() => _timer.Reset();
}

internal static class SlideOps
{
    internal static void Shift(ScreenBuffer buffer, Rect area, float dxNorm, float dyNorm)
    {
        Rect clipped = FadeOps.Clip(buffer, area);
        if (clipped.Width <= 0 || clipped.Height <= 0) return;
        int dx = (int)MathF.Round(dxNorm * clipped.Width);
        int dy = (int)MathF.Round(dyNorm * clipped.Height);
        if (dx == 0 && dy == 0) return;

        if (dy != 0)
        {
            ShiftVertical(buffer, clipped, dy);
        }
        else
        {
            ShiftHorizontal(buffer, clipped, dx);
        }

        WideCellGuard.Repair(buffer, clipped);
    }

    private static void ShiftHorizontal(ScreenBuffer buffer, Rect rect, int dx)
    {
        for (int y = rect.Y; y < rect.Bottom; y++)
        {
            if (dx > 0)
            {
                for (int x = rect.Right - 1; x >= rect.X; x--)
                {
                    int src = x - dx;
                    buffer.At(x, y) = src >= rect.X ? buffer.Get(src, y) : Cell.Blank;
                }
            }
            else
            {
                for (int x = rect.X; x < rect.Right; x++)
                {
                    int src = x - dx;
                    buffer.At(x, y) = src < rect.Right ? buffer.Get(src, y) : Cell.Blank;
                }
            }
        }
    }

    private static void ShiftVertical(ScreenBuffer buffer, Rect rect, int dy)
    {
        if (dy > 0)
        {
            for (int y = rect.Bottom - 1; y >= rect.Y; y--)
            {
                int srcY = y - dy;
                for (int x = rect.X; x < rect.Right; x++)
                {
                    buffer.At(x, y) = srcY >= rect.Y ? buffer.Get(x, srcY) : Cell.Blank;
                }
            }
        }
        else
        {
            for (int y = rect.Y; y < rect.Bottom; y++)
            {
                int srcY = y - dy;
                for (int x = rect.X; x < rect.Right; x++)
                {
                    buffer.At(x, y) = srcY < rect.Bottom ? buffer.Get(x, srcY) : Cell.Blank;
                }
            }
        }
    }
}
