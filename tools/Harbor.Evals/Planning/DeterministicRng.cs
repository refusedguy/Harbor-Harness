namespace Harbor.Evals.Planning;

// Fixed SplitMix64 stream keeps saved seeds reproducible across runtimes.
internal sealed class DeterministicRng
{
    private ulong _state;

    public DeterministicRng(int seed) => _state = unchecked((ulong)(uint)seed);

    public ulong NextUInt64()
    {
        unchecked
        {
            _state += 0x9E3779B97F4A7C15UL;
            ulong z = _state;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }
    }

    public int NextInt(int bound)
    {
        if (bound <= 1)
            return 0;
        ulong limit = ulong.MaxValue - (ulong.MaxValue % (ulong)bound);
        ulong value;
        do
        {
            value = NextUInt64();
        }
        while (value >= limit);

        return (int)(value % (ulong)bound);
    }
}
