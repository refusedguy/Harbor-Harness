using Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Effects;

/// <summary>Fixed-capacity manager of active pre-diff effects.</summary>
public sealed class EffectBatch
{
    /// <summary>Default fixed capacity.</summary>
    public const int DefaultCapacity = 16;

    private readonly EffectKey[] _keys;
    private readonly Effect?[] _effects;
    private long _nextKey = 1;
    private int _count;

    /// <summary>Creates an empty batch with a fixed capacity.</summary>
    public EffectBatch(int capacity = DefaultCapacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        _keys = new EffectKey[capacity];
        _effects = new Effect?[capacity];
    }

    /// <summary>Fixed capacity of the batch.</summary>
    public int Capacity => _effects.Length;

    /// <summary>Number of active effects.</summary>
    public int ActiveCount => _count;

    /// <summary>True when at least one effect is registered.</summary>
    public bool IsRunning => _count > 0;

    /// <summary>Adds an effect and returns its key.</summary>
    public EffectKey Add(Effect effect)
    {
        ArgumentNullException.ThrowIfNull(effect);
        EnsureCapacity();
        var key = new EffectKey(_nextKey++);
        _keys[_count] = key;
        _effects[_count] = effect;
        _count++;
        return key;
    }

    /// <summary>Adds an effect under a caller-chosen key when it is not already present.</summary>
    public EffectKey AddUnique(EffectKey key, Effect effect)
    {
        ArgumentNullException.ThrowIfNull(effect);
        if (!key.IsValid)
        {
            return Add(effect);
        }

        if (IndexOf(key) >= 0)
        {
            return key;
        }

        EnsureCapacity();
        _keys[_count] = key;
        _effects[_count] = effect;
        _count++;
        return key;
    }

    /// <summary>Cancels and removes the effect with <paramref name="key"/>.</summary>
    public bool Cancel(EffectKey key) => Remove(key);

    /// <summary>Removes the effect with <paramref name="key"/> preserving insertion order.</summary>
    public bool Remove(EffectKey key)
    {
        int index = IndexOf(key);
        if (index < 0)
        {
            return false;
        }

        RemoveAt(index);
        return true;
    }

    /// <summary>Processes every active effect for one frame over <paramref name="area"/>.</summary>
    public void Process(float deltaMs, ScreenBuffer buffer, Rect area)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        int i = 0;
        while (i < _count)
        {
            Effect? effect = _effects[i];
            if (effect is null)
            {
                RemoveAt(i);
                continue;
            }

            effect.Process(deltaMs, buffer, area);
            if (effect.Done)
            {
                RemoveAt(i);
                continue;
            }

            i++;
        }
    }

    /// <summary>Processes every active effect over the whole buffer.</summary>
    public void Process(float deltaMs, ScreenBuffer buffer)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        Process(deltaMs, buffer, new Rect(0, 0, buffer.Cols, buffer.Rows));
    }

    /// <summary>Removes every active effect.</summary>
    public void Clear()
    {
        Array.Clear(_keys, 0, _count);
        Array.Clear(_effects, 0, _count);
        _count = 0;
    }

    private void EnsureCapacity()
    {
        if (_count >= _effects.Length)
        {
            throw new InvalidOperationException("EffectBatch is full.");
        }
    }

    private int IndexOf(EffectKey key)
    {
        for (int i = 0; i < _count; i++)
        {
            if (_keys[i] == key)
            {
                return i;
            }
        }

        return -1;
    }

    private void RemoveAt(int index)
    {
        int last = _count - 1;
        for (int i = index; i < last; i++)
        {
            _keys[i] = _keys[i + 1];
            _effects[i] = _effects[i + 1];
        }

        _keys[last] = default;
        _effects[last] = null;
        _count--;
    }
}
