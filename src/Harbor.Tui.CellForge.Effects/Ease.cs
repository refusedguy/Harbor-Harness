namespace Harbor.Tui.CellForge.Effects;

/// <summary>Easing curve applied to a normalized effect progress value.</summary>
public enum Ease : byte
{
    /// <summary>Constant movement.</summary>
    Linear = 0,

    /// <summary>Quadratic ease in.</summary>
    QuadIn = 1,

    /// <summary>Quadratic ease out.</summary>
    QuadOut = 2,

    /// <summary>Quadratic ease in and out.</summary>
    QuadInOut = 3,

    /// <summary>Cubic ease out.</summary>
    CubicOut = 4,

    /// <summary>Sine ease in and out.</summary>
    SineInOut = 5,

    /// <summary>Back ease out with a small overshoot.</summary>
    BackOut = 6,

    /// <summary>Elastic ease out.</summary>
    ElasticOut = 7,

    /// <summary>Bounce ease out.</summary>
    BounceOut = 8,
}
