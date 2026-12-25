using Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Effects;

/// <summary>
/// Crossfades a destination buffer from a captured snapshot to its current
/// content. The snapshot lives in one reusable engine <see cref="ScreenBuffer"/>:
/// capture may grow it (outside the hot path), while mixing only clips to the
/// captured bounds and allocates nothing after warmup.
/// </summary>
public sealed class SnapshotCrossfade : Effect
{
    private const float BlendWidth = 0.5f;

    private readonly EffectTimer _timer;
    private readonly Pattern _pattern;
    private readonly uint _seed;
    private readonly ScreenBuffer _snapshot = new(0, 0);
    private bool _hasSnapshot;

    public SnapshotCrossfade(
        float durationMs = 300f,
        Ease ease = Ease.Linear,
        Pattern pattern = Pattern.Sweep,
        uint seed = 0,
        CellFilter filter = default)
        : base(default, filter)
    {
        _pattern = pattern;
        _seed = seed;
        _timer = new EffectTimer(durationMs, ease);
    }

    /// <summary>Effect timer driving the crossfade.</summary>
    public EffectTimer Timer => _timer;

    /// <summary>Pattern ordering the per-cell transition.</summary>
    public Pattern Pattern => _pattern;

    /// <summary>Reusable snapshot buffer; grows only during <see cref="Capture"/>.</summary>
    public ScreenBuffer Snapshot => _snapshot;

    /// <summary>True after the first <see cref="Capture"/> call.</summary>
    public bool HasSnapshot => _hasSnapshot;

    public override bool Done => _timer.Done;

    /// <summary>Copies the full source buffer into the reusable snapshot.</summary>
    public void Capture(ScreenBuffer source) =>
        Capture(source, new Rect(0, 0, source.Cols, source.Rows));

    /// <summary>
    /// Copies <paramref name="area"/> of <paramref name="source"/> into the
    /// snapshot. This is the only path that may resize the snapshot buffer.
    /// </summary>
    public void Capture(ScreenBuffer source, Rect area)
    {
        ArgumentNullException.ThrowIfNull(source);
        EnsureCapacity(source.Cols, source.Rows);
        Rect clipped = area.Intersect(new Rect(0, 0, source.Cols, source.Rows));
        for (int y = clipped.Y; y < clipped.Bottom; y++)
        {
            for (int x = clipped.X; x < clipped.Right; x++)
            {
                _snapshot.At(x, y) = source.Get(x, y);
            }
        }

        _hasSnapshot = true;
    }

    public override void Process(float deltaMs, ScreenBuffer buffer, Rect area)
    {
        _timer.Process(deltaMs);
        float progress = Reversed ? 1f - _timer.Alpha : _timer.Alpha;
        ApplyAt(progress, buffer, area);
    }

    /// <summary>Mixes the snapshot into <paramref name="buffer"/> at <paramref name="progress"/> (0 = snapshot, 1 = destination).</summary>
    public void ApplyAt(float progress, ScreenBuffer buffer, Rect area)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        if (!_hasSnapshot) return;

        Rect clipped = FadeOps.Clip(buffer, area)
            .Intersect(new Rect(0, 0, _snapshot.Cols, _snapshot.Rows));
        if (clipped.Width <= 0 || clipped.Height <= 0) return;

        float p = Math.Clamp(progress, 0f, 1f) * Alpha;
        var sampler = new PatternSampler(_pattern, clipped, _seed);
        for (int y = clipped.Y; y < clipped.Bottom; y++)
        {
            for (int x = clipped.X; x < clipped.Right; x++)
            {
                ref Cell dest = ref buffer.At(x, y);
                if (dest.Width == Cell.WSkip || !Filter.Matches(in dest, x, y, clipped))
                {
                    continue;
                }

                float local = LocalProgress(sampler.Sample(x, y), p);
                Cell snap = _snapshot.Get(x, y);
                dest = Mix(in snap, in dest, local);
            }
        }

        WideCellGuard.Repair(buffer, clipped);
    }

    public override void Reset() => _timer.Reset();

    private void EnsureCapacity(int cols, int rows)
    {
        if (_snapshot.Cols < cols || _snapshot.Rows < rows)
        {
            _snapshot.Resize(cols, rows);
        }
    }

    private static float LocalProgress(float sample, float progress)
    {
        float start = sample * (1f - BlendWidth);
        return Math.Clamp((progress - start) / BlendWidth, 0f, 1f);
    }

    private static Cell Mix(in Cell from, in Cell to, float local)
    {
        if (local <= 0f) return from;
        if (local >= 1f) return to;
        Cell source = local < 0.5f ? from : to;
        return Cell.FromRaw(
            source.Rune,
            CellFx.Blend(PackedColor.FromRaw(from.Fg), PackedColor.FromRaw(to.Fg), local).Value,
            CellFx.Blend(PackedColor.FromRaw(from.Bg), PackedColor.FromRaw(to.Bg), local).Value,
            source.Flags,
            source.Width);
    }
}
