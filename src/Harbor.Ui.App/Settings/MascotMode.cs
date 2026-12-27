namespace Harbor.Ui.App.Settings;

/// <summary>Where the mascot lives (sprint mascot-brand T2).</summary>
public enum MascotMode : byte
{
    /// <summary>One trailing-edge row inside the status footer (legacy mode).</summary>
    Footer = 0,

    /// <summary>A dedicated 3-row cat panel beside the composer, or the 3D sidebar canvas.</summary>
    Panel,

    /// <summary>No mascot at all.</summary>
    Off,

    /// <summary>Kitty graphics experiment; the half-block canvas is the safe fallback.</summary>
    Kitty,

    /// <summary>Auto: Kitty in confirmed Ghostty/Kitty, 3D elsewhere; tmux/SSH stays 3D.</summary>
    Auto,

    /// <summary>Explicit compact spelling for the footer mascot.</summary>
    Compact,
}
