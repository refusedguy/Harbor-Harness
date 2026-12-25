using Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Effects;

/// <summary>
/// Optional post-paint glitch: deterministic horizontal slice offsets plus
/// RGB-ish channel distortion, enveloped by a stateful timer. The same seed
/// and frame sequence always produce the same cells; the steady path
/// allocates nothing.
/// </summary>
public sealed class GlitchEffect : Effect
{
    private readonly EffectTimer _timer;
    private readonly float _intensity;
    private readonly uint _seed;
    private uint _frame;

    public GlitchEffect(float durationMs = 400f, float intensity = 0.75f, uint seed = 0,
        Ease ease = Ease.Linear, CellFilter filter = default)
        : base(default, filter)
    {
        _intensity = Math.Clamp(intensity, 0f, 1f);
        _seed = seed;
        _timer = new EffectTimer(durationMs, ease);
    }

    /// <summary>Effect timer driving the glitch envelope.</summary>
    public EffectTimer Timer => _timer;

    /// <summary>Glitch strength in the range 0 to 1.</summary>
    public float Intensity => _intensity;

    /// <summary>Deterministic seed for slice offsets and channel distortion.</summary>
    public uint Seed => _seed;

    /// <summary>Number of frames applied since construction or <see cref="Reset"/>.</summary>
    public uint Frame => _frame;

    public override bool Done => _timer.Done;

    public override void Process(float deltaMs, ScreenBuffer buffer, Rect area)
    {
        _timer.Process(deltaMs);
        uint frame = _frame++;
        if (_intensity <= 0f || buffer.Cols <= 0 || buffer.Rows <= 0) return;
        float progress = Reversed ? 1f - _timer.Alpha : _timer.Alpha;
        float envelope = MathF.Sin(MathF.PI * Math.Clamp(progress, 0f, 1f)) * _intensity * Alpha;
        if (envelope <= 0f) return;
        GlitchOps.Apply(buffer, area, Filter, _seed, frame, envelope);
    }

    public override void Reset()
    {
        _timer.Reset();
        _frame = 0;
    }
}

internal static class GlitchOps
{
    internal static void Apply(ScreenBuffer buffer, Rect area, CellFilter filter, uint seed, uint frame, float strength)
    {
        Rect clipped = FadeOps.Clip(buffer, area);
        if (clipped.Width <= 1 || clipped.Height <= 0) return;
        var rng = new EffectRng(seed ^ (frame * 0x9E37_79B1u));
        int maxOffset = Math.Max(1, (int)MathF.Round(4f * strength));
        for (int y = clipped.Y; y < clipped.Bottom; y++)
        {
            bool glitchRow = rng.NextFloat() < strength;
            int magnitude = 1 + rng.NextInt(maxOffset);
            int offset = rng.NextBool() ? magnitude : -magnitude;
            if (!glitchRow || !RowMatches(buffer, y, clipped, filter)) continue;
            RotateRow(buffer, y, clipped.X, clipped.Right, offset);
            DistortRow(buffer, y, clipped, filter, seed, frame, strength);
        }

        WideCellGuard.Repair(buffer, clipped);
    }

    private static bool RowMatches(ScreenBuffer buffer, int y, Rect clipped, CellFilter filter)
    {
        for (int x = clipped.X; x < clipped.Right; x++)
        {
            ref Cell cell = ref buffer.At(x, y);
            if (cell.Width != Cell.WSkip && filter.Matches(in cell, x, y, clipped)) return true;
        }

        return false;
    }

    private static void DistortRow(ScreenBuffer buffer, int y, Rect clipped, CellFilter filter, uint seed, uint frame, float strength)
    {
        for (int x = clipped.X; x < clipped.Right; x++)
        {
            ref Cell cell = ref buffer.At(x, y);
            if (cell.Width == Cell.WSkip || !filter.Matches(in cell, x, y, clipped)) continue;
            cell = DistortFg(in cell, Hash01(x, y, seed, frame), strength);
        }
    }

    private static Cell DistortFg(in Cell cell, float hash, float strength)
    {
        PackedColor fg = PackedColor.FromRaw(cell.Fg);
        if (!fg.IsRgb) return cell;
        (byte r, byte g, byte b) = fg.RgbChannels;
        int amount = (int)MathF.Round(64f * strength * hash);
        if (amount <= 0) return cell;
        var distorted = PackedColor.Rgb((byte)Math.Min(255, r + amount), g, (byte)Math.Max(0, b - amount));
        return Cell.FromRaw(cell.Rune, distorted.Value, cell.Bg, cell.Flags, cell.Width);
    }

    private static void RotateRow(ScreenBuffer buffer, int y, int left, int rightExclusive, int offset)
    {
        int width = rightExclusive - left;
        int shift = ((offset % width) + width) % width;
        if (shift <= 0) return;
        ReverseRow(buffer, y, left, rightExclusive - 1);
        ReverseRow(buffer, y, left, left + shift - 1);
        ReverseRow(buffer, y, left + shift, rightExclusive - 1);
    }

    private static void ReverseRow(ScreenBuffer buffer, int y, int left, int rightInclusive)
    {
        int lo = left;
        int hi = rightInclusive;
        while (lo < hi)
        {
            Cell tmp = buffer.At(lo, y);
            buffer.At(lo, y) = buffer.At(hi, y);
            buffer.At(hi, y) = tmp;
            lo++;
            hi--;
        }
    }

    private static float Hash01(int x, int y, uint seed, uint frame)
    {
        uint h = (uint)x * 0x9E37_79B1u;
        h ^= (uint)y * 0x85EB_CA77u;
        h ^= seed * 0xC2B2_AE3Du;
        h ^= frame * 0x27D4_EB2Fu;
        h ^= h >> 16;
        h *= 0x7FEB_352Du;
        h ^= h >> 15;
        return (h & 0x00FF_FFFFu) / 16_777_216f;
    }
}
