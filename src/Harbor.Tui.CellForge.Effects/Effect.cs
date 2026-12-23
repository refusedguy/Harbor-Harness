using Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Effects;

/// <summary>Base type for a pre-diff effect that mutates cells in the engine buffer.</summary>
public abstract class Effect
{
    /// <summary>Creates an effect over <paramref name="area"/> with an optional cell filter.</summary>
    protected Effect(Rect area, CellFilter filter = default)
    {
        Area = area;
        Filter = filter;
    }

    /// <summary>Area the effect is allowed to transform.</summary>
    public Rect Area { get; set; }

    /// <summary>Cell filter applied inside <see cref="Area"/>.</summary>
    public CellFilter Filter { get; set; }

    /// <summary>Alpha modulation in the range 0 to 1; wrappers may drive this.</summary>
    public virtual float Alpha { get; set; } = 1f;

    /// <summary>When true a reversible effect plays its progress backwards.</summary>
    public virtual bool Reversed { get; set; }

    /// <summary>True when the effect has finished and may be removed.</summary>
    public abstract bool Done { get; }

    /// <summary>Advances and applies the effect for one frame.</summary>
    public abstract void Process(float deltaMs, ScreenBuffer buffer, Rect area);

    /// <summary>Resets the effect to its initial state for replay by a repeat or ping-pong wrapper.</summary>
    public virtual void Reset()
    {
    }
}
