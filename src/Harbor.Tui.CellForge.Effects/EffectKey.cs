namespace Harbor.Tui.CellForge.Effects;

/// <summary>Handle for an effect registered in an <see cref="EffectBatch"/>.</summary>
public readonly record struct EffectKey(long Value)
{
    /// <summary>An unassigned key that never matches a live effect.</summary>
    public static EffectKey None => default;

    /// <summary>True when the key can identify a registered effect.</summary>
    public bool IsValid => Value != 0;
}
