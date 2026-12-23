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
