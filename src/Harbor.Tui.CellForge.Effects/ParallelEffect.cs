using Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Effects;

/// <summary>Runs several child effects in parallel; done when all children are done.</summary>
public sealed class ParallelEffect : Effect
{
    private readonly Effect[] _children;
    private readonly bool[] _active;
    private int _count;

    /// <summary>Creates a parallel group over <paramref name="children"/>.</summary>
    public ParallelEffect(params Effect[] children)
        : base(default)
    {
        ArgumentNullException.ThrowIfNull(children);
        _children = new Effect[children.Length];
        _active = new bool[children.Length];
        for (int i = 0; i < children.Length; i++)
        {
            _children[i] = children[i] ?? throw new ArgumentException("Child effect is null.", nameof(children));
            _active[i] = true;
        }

        _count = children.Length;
    }

    /// <summary>Creates a parallel group over <paramref name="area"/>.</summary>
    public ParallelEffect(Rect area, params Effect[] children)
        : this(children)
    {
        Area = area;
    }

    /// <summary>Number of active children remaining.</summary>
    public int ActiveCount => _count;

    /// <inheritdoc/>
    public override bool Done => _count == 0;

    /// <inheritdoc/>
    public override void Process(float deltaMs, ScreenBuffer buffer, Rect area)
    {
        for (int i = 0; i < _children.Length; i++)
        {
            if (!_active[i])
            {
                continue;
            }

            Effect child = _children[i];
            child.Process(deltaMs, buffer, area);
            if (child.Done)
            {
                _active[i] = false;
                _count--;
            }
        }
    }

    /// <inheritdoc/>
    public override void Reset()
    {
        _count = _children.Length;
        for (int i = 0; i < _children.Length; i++)
        {
            _active[i] = true;
            _children[i].Reset();
        }
    }
}
