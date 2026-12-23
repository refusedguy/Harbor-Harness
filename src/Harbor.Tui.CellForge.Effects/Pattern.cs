using Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Effects;

/// <summary>Precomputed spatial pattern family used to order cell transitions.</summary>
public enum Pattern : byte
{
    /// <summary>Radial distance from the effect center.</summary>
    Radial = 0,

    /// <summary>Diagonal sweep across the area.</summary>
    Diagonal = 1,

    /// <summary>Linear sweep across the area.</summary>
    Sweep = 2,

    /// <summary>Deterministic dissolve order.</summary>
    Dissolve = 3,

    /// <summary>Wave-shaped threshold.</summary>
    Wave = 4,

    /// <summary>Combined pattern composition.</summary>
    Combined = 5,

    /// <summary>Inverted pattern order.</summary>
    Inverted = 6,
}

/// <summary>Allocation-free sampler for spatial <see cref="Pattern"/> values in 0..1.</summary>
public readonly struct PatternSampler
{
    private readonly Pattern _pattern;
    private readonly Rect _area;
    private readonly float _centerX;
    private readonly float _centerY;
    private readonly float _maxDistance;
    private readonly float _widthScale;
    private readonly float _heightScale;
    private readonly uint _seed;

    public PatternSampler(Pattern pattern, Rect area, uint seed = 0)
    {
        _pattern = pattern;
        _area = area;
        _seed = seed;
        _centerX = area.X + (area.Width - 1) * 0.5f;
        _centerY = area.Y + (area.Height - 1) * 0.5f;
        _widthScale = 1f / Math.Max(1, area.Width - 1);
        _heightScale = 1f / Math.Max(1, area.Height - 1);
        float dx = Math.Max(_centerX - area.X, area.Right - 1 - _centerX);
        float dy = Math.Max(_centerY - area.Y, area.Bottom - 1 - _centerY);
        _maxDistance = MathF.Sqrt((dx * dx) + (dy * dy));
        if (_maxDistance <= 0f) _maxDistance = 1f;
    }

    /// <summary>Pattern family sampled by this sampler.</summary>
    public Pattern Kind => _pattern;

    /// <summary>Area used for normalization.</summary>
    public Rect Area => _area;

    /// <summary>Samples the pattern at cell <paramref name="x"/>, <paramref name="y"/>.</summary>
    public float Sample(int x, int y)
    {
        float radial = SampleRadial(x, y);
        switch (_pattern)
        {
            case Pattern.Diagonal:
                return Math.Clamp((NormalizedX(x) + NormalizedY(y)) * 0.5f, 0f, 1f);
            case Pattern.Sweep:
                return Math.Clamp(NormalizedX(x), 0f, 1f);
            case Pattern.Dissolve:
                return Hash(x, y, _seed);
            case Pattern.Wave:
            {
                float nx = NormalizedX(x);
                float ny = NormalizedY(y);
                return 0.5f + (0.5f * MathF.Sin((nx * 2f * MathF.PI) + (ny * MathF.PI)));
            }
            case Pattern.Combined:
            {
                float diagonal = Math.Clamp((NormalizedX(x) + NormalizedY(y)) * 0.5f, 0f, 1f);
                return (radial + diagonal) * 0.5f;
            }
            case Pattern.Inverted:
                return 1f - radial;
            default:
                return radial;
        }
    }

    /// <summary>Alias for <see cref="Sample(int, int)"/>.</summary>
    public float At(int x, int y) => Sample(x, y);

    /// <summary>Static convenience sampler.</summary>
    public static float Sample(Pattern pattern, int x, int y, Rect area, uint seed = 0) =>
        new PatternSampler(pattern, area, seed).Sample(x, y);

    /// <summary>Static alias for <see cref="Sample(Pattern, int, int, Rect, uint)"/>.</summary>
    public static float Evaluate(Pattern pattern, int x, int y, Rect area, uint seed = 0) =>
        Sample(pattern, x, y, area, seed);

    private float NormalizedX(int x) => Math.Clamp((x - _area.X) * _widthScale, 0f, 1f);

    private float NormalizedY(int y) => Math.Clamp((y - _area.Y) * _heightScale, 0f, 1f);

    private float SampleRadial(int x, int y)
    {
        float dx = x - _centerX;
        float dy = y - _centerY;
        return Math.Clamp(MathF.Sqrt((dx * dx) + (dy * dy)) / _maxDistance, 0f, 1f);
    }

    private static float Hash(int x, int y, uint seed)
    {
        uint h = (uint)x * 0x9E37_79B1u;
        h ^= (uint)y * 0x85EB_CA77u;
        h ^= seed * 0xC2B2_AE3Du;
        h ^= h >> 16;
        h *= 0x7FEB_352Du;
        h ^= h >> 15;
        return (h & 0x00FF_FFFFu) / 16_777_216f;
    }
}
