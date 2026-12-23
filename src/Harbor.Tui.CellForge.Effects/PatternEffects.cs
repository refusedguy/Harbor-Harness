using Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Effects;

/// <summary>Removes cells in a deterministic pattern order over time.</summary>
public sealed class Dissolve : Effect
{
    private readonly EffectTimer _timer;
    private readonly Pattern _pattern;
    private readonly uint _seed;

    public Dissolve(
        float durationMs = 500f,
        Pattern pattern = Pattern.Dissolve,
        Ease ease = Ease.Linear,
        uint seed = 0,
        CellFilter filter = default)
        : base(default, filter)
    {
        _timer = new EffectTimer(durationMs, ease);
        _pattern = pattern;
        _seed = seed;
    }

    public EffectTimer Timer => _timer;
    public Pattern Pattern => _pattern;
    public override bool Done => _timer.Done;

    public override void Process(float deltaMs, ScreenBuffer buffer, Rect area)
    {
        _timer.Process(deltaMs);
        float threshold = Reversed ? 1f - _timer.Alpha : _timer.Alpha;
        PatternOps.Hide(buffer, area, Filter, _pattern, _seed, threshold, hideBelow: true);
    }

    public override void Reset() => _timer.Reset();
}

/// <summary>Reveals cells in a deterministic pattern order over time.</summary>
public sealed class Coalesce : Effect
{
    private readonly EffectTimer _timer;
    private readonly Pattern _pattern;
    private readonly uint _seed;
    private Cell[]? _snapshot;

    public Coalesce(
        float durationMs = 500f,
        Pattern pattern = Pattern.Dissolve,
        Ease ease = Ease.Linear,
        uint seed = 0,
        CellFilter filter = default)
        : base(default, filter)
    {
        _timer = new EffectTimer(durationMs, ease);
        _pattern = pattern;
        _seed = seed;
    }

    public EffectTimer Timer => _timer;
    public Pattern Pattern => _pattern;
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
        PatternOps.Reveal(buffer, clipped, Filter, _pattern, _seed, threshold, snapshot);
    }

    public override void Reset()
    {
        _timer.Reset();
        _snapshot = null;
    }
}

internal static class PatternOps
{
    internal static void Hide(
        ScreenBuffer buffer,
        Rect area,
        CellFilter filter,
        Pattern pattern,
        uint seed,
        float threshold,
        bool hideBelow)
    {
        Rect clipped = FadeOps.Clip(buffer, area);
        var sampler = new PatternSampler(pattern, clipped, seed);
        for (int y = clipped.Y; y < clipped.Bottom; y++)
        {
            for (int x = clipped.X; x < clipped.Right; x++)
            {
                ref Cell cell = ref buffer.At(x, y);
                if (cell.Width == Cell.WSkip || !filter.Matches(in cell, x, y, clipped)) continue;
                float sample = sampler.Sample(x, y);
                bool hide = hideBelow ? threshold >= 1f || sample < threshold : sample > threshold;
                if (hide) cell = Cell.Blank;
            }
        }
        WideCellGuard.Repair(buffer, clipped);
    }

    internal static void Reveal(
        ScreenBuffer buffer,
        Rect clipped,
        CellFilter filter,
        Pattern pattern,
        uint seed,
        float threshold,
        Cell[] snapshot)
    {
        var sampler = new PatternSampler(pattern, clipped, seed);
        for (int y = clipped.Y; y < clipped.Bottom; y++)
        {
            int row = (y - clipped.Y) * clipped.Width;
            for (int x = clipped.X; x < clipped.Right; x++)
            {
                Cell source = snapshot[row + (x - clipped.X)];
                if (!filter.Matches(in source, x, y, clipped)) continue;
                bool hide = sampler.Sample(x, y) > threshold;
                buffer.At(x, y) = hide ? Cell.Blank : source;
            }
        }
        WideCellGuard.Repair(buffer, clipped);
    }
}
