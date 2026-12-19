using System.Text.RegularExpressions;
using Harbor.Abstractions.Extensions;

namespace Harbor.Tools.Builtin;
/// <summary>
///     Flyweight cache of compiled <see cref="Regex" /> instances (#1585):
///     key is (pattern, options, timeout), entries are shared across callers.
///     <see cref="Regex" /> is an expensive, immutable, thread-safe object —
///     compiling it once per distinct key instead of once per call is the
///     Flyweight pattern. Bounded, LRU-evicting, following the
///     <c>BoundedPatternRegexCache</c> precedent for permission patterns.
/// </summary>
internal sealed class BoundedRegexCache
{
    /// <summary>Default cap: comfortably above the distinct grep patterns a session realistically produces.</summary>
    public const int DefaultCapacity = 256;

    private readonly BoundedLruCache<Key, Regex> _cache;

    public BoundedRegexCache(int capacity = DefaultCapacity)
    {
        if (capacity < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity), "Regex cache capacity must be >= 1.");
        }

        _cache = new BoundedLruCache<Key, Regex>(capacity);
    }

    /// <summary>Process-wide cache the builtin tools compile their regexes through.</summary>
    public static BoundedRegexCache Shared { get; } = new(DefaultCapacity);

    /// <summary>Number of entries currently cached.</summary>
    public int Count => _cache.Count;

    /// <summary>
    ///     Return the shared compiled instance for <paramref name="pattern" /> under
    ///     <paramref name="options" />, compiling via <paramref name="factory" /> on a
    ///     miss only. Compilation happens outside the gate, so a slow compile never
    ///     serialises in-flight greps; a rare concurrent miss compiles twice, then
    ///     one instance is discarded.
    /// </summary>
    public Regex GetOrAdd(
        string pattern,
        RegexOptions options,
        TimeSpan matchTimeout,
        Func<string, RegexOptions, TimeSpan, Regex> factory)
    {
        // Whitespace-only is a legitimate regex (matches whitespace) and must not
        // throw here — GrepTool's validation contract expects it to compile (#181).
        ArgumentException.ThrowIfNullOrEmpty(pattern);

        var key = new Key(pattern, options, matchTimeout);
        return _cache.GetOrAdd(
            key,
            factory,
            static (k, f) => f(k.Pattern, k.Options, k.Timeout));
    }

    /// <summary>
    ///     Cache key. The timeout is part of the key on purpose: the same regex
    ///     text under different <see cref="Regex" /> match timeouts is a different
    ///     contract, and a caller must not inherit another caller's bound.
    /// </summary>
    private readonly record struct Key(string Pattern, RegexOptions Options, TimeSpan Timeout);
}
