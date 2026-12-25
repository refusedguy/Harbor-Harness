namespace Harbor.Tui.CellForge.Effects;

/// <summary>Deterministic xorshift RNG seeded per effect; allocation-free.</summary>
public struct EffectRng
{
    private uint _state;

    /// <summary>Creates a generator with the given seed; zero is remapped to a non-zero state.</summary>
    public EffectRng(uint seed)
    {
        _state = seed == 0 ? 0x9E37_79B9u : seed;
    }

    /// <summary>Current internal state.</summary>
    public uint State => _state;

    /// <summary>Resets the generator state.</summary>
    public void Reset(uint seed)
    {
        _state = seed == 0 ? 0x9E37_79B9u : seed;
    }

    /// <summary>Returns the next pseudo-random 32-bit value.</summary>
    public uint Next()
    {
        uint x = _state;
        x ^= x << 13;
        x ^= x >> 17;
        x ^= x << 5;
        _state = x;
        return x;
    }

    /// <summary>Returns a pseudo-random value in the range 0 to 1.</summary>
    public float NextFloat() => (Next() & 0x00FF_FFFFu) / 16_777_216f;

    /// <summary>Returns a pseudo-random integer in the range 0 (inclusive) to <paramref name="maxExclusive"/>.</summary>
    public int NextInt(int maxExclusive)
    {
        if (maxExclusive <= 1)
        {
            return 0;
        }

        return (int)(((ulong)Next() * (ulong)maxExclusive) >> 32);
    }

    /// <summary>Returns true roughly half of the time.</summary>
    public bool NextBool() => (Next() & 1u) != 0;
}
