using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;

namespace Harbor.Abstractions.Extensions;

/// <summary>
///     Thread-safe bounded LRU cache core. Callers keep the cache-specific
///     policy — key shape, factory, compile scope — in their adapter; this
///     type owns only capacity, eviction order and the lock around the map.
/// </summary>
/// <typeparam name="TKey">Cache key type.</typeparam>
/// <typeparam name="TValue">Cached value type.</typeparam>
public sealed class BoundedLruCache<TKey, TValue>
    where TKey : notnull
{
    private readonly int _capacity;
    private readonly Dictionary<TKey, TValue> _entries;
    private readonly Dictionary<TKey, LinkedListNode<TKey>> _nodes;
    private readonly LinkedList<TKey> _recency = new();
    private readonly object _gate = new();

    /// <summary>Creates a cache that holds at most <paramref name="capacity" /> entries.</summary>
    /// <param name="capacity">Maximum number of entries; must be at least 1.</param>
    /// <param name="comparer">Optional key comparer; defaults to the key type's default equality.</param>
    public BoundedLruCache(int capacity, IEqualityComparer<TKey>? comparer = null)
    {
        if (capacity < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity), "Cache capacity must be >= 1.");
        }

        _capacity = capacity;
        _entries = new Dictionary<TKey, TValue>(capacity, comparer);
        _nodes = new Dictionary<TKey, LinkedListNode<TKey>>(capacity, comparer);
    }

    /// <summary>Number of entries currently cached.</summary>
    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _entries.Count;
            }
        }
    }

    /// <summary>
    ///     Return the cached value for <paramref name="key" />, or create it via
    ///     <paramref name="factory" /> on a miss. The factory runs outside the
    ///     lock, so a slow value never serialises in-flight lookups; a rare
    ///     concurrent miss creates twice and keeps the first published value.
    /// </summary>
    /// <typeparam name="TState">Caller state passed through to the factory.</typeparam>
    /// <param name="key">Cache key.</param>
    /// <param name="state">State forwarded to the factory.</param>
    /// <param name="factory">Value factory invoked on miss.</param>
    /// <returns>The cached or newly created value.</returns>
    public TValue GetOrAdd<TState>(TKey key, TState state, Func<TKey, TState, TValue> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);

        if (TryGet(key, out TValue? hit))
        {
            return hit!;
        }

        TValue created = factory(key, state);

        lock (_gate)
        {
            if (_entries.TryGetValue(key, out TValue? race) && race is not null)
            {
                Touch(key);
                return race!;
            }

            if (_entries.Count >= _capacity)
            {
                TKey oldest = _recency.First!.Value;
                _recency.RemoveFirst();
                _nodes.Remove(oldest);
                _entries.Remove(oldest);
            }

            _nodes[key] = _recency.AddLast(key);
            _entries[key] = created;
            return created;
        }
    }

    private bool TryGet(TKey key, [NotNullWhen(true)] out TValue? value)
    {
        lock (_gate)
        {
            if (_entries.TryGetValue(key, out TValue? found) && found is not null)
            {
                value = found;
                Touch(key);
                return true;
            }

            value = default;
            return false;
        }
    }

    private void Touch(TKey key)
    {
        LinkedListNode<TKey> node = _nodes[key];
        _recency.Remove(node);
        _recency.AddLast(node);
    }
}
