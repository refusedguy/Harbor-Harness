using Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Effects;

/// <summary>Runs child effects one after another; only the current child is advanced.</summary>
public sealed class SequenceEffect : Effect
{
    private readonly Effect[] _children;
    private int _index;

    /// <summary>Creates a sequence over <paramref name="children"/>.</summary>
    public SequenceEffect(params Effect[] children)
        : base(default)
    {
        ArgumentNullException.ThrowIfNull(children);
        _children = new Effect[children.Length];
        for (int i = 0; i < children.Length; i++)
        {
            _children[i] = children[i] ?? throw new ArgumentException("Child effect is null.", nameof(children));
        }
    }

    /// <summary>Creates a sequence over <paramref name="area"/>.</summary>
    public SequenceEffect(Rect area, params Effect[] children)
        : this(children)
    {
        Area = area;
    }

    /// <summary>Index of the current child, or child count when done.</summary>
    public int CurrentIndex => _index;

    /// <inheritdoc/>
    public override bool Done => _index >= _children.Length;

    /// <inheritdoc/>
    public override void Process(float deltaMs, ScreenBuffer buffer, Rect area)
    {
        while (_index < _children.Length && _children[_index].Done)
        {
            _index++;
        }

        if (_index >= _children.Length)
        {
            return;
        }

        Effect child = _children[_index];
        child.Process(deltaMs, buffer, area);
        if (child.Done)
        {
            _index++;
        }
    }

    /// <inheritdoc/>
    public override void Reset()
    {
        _index = 0;
        for (int i = 0; i < _children.Length; i++)
        {
            _children[i].Reset();
        }
    }
}
