namespace Harbor.Tui.CellForge.Widgets;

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

/// <summary>
/// Env-resolved mascot mode — read once per process, never per frame.
/// <c>HARBOR_MASCOT=off</c> stays the hard kill-switch used by CI / golden
/// tests: it wins over <c>HARBOR_MASCOT_MODE</c> and disables everything.
/// </summary>
public static class MascotModeEnv
{
    /// <summary>Resolved once at type init; render paths only read this field.</summary>
    public static readonly MascotMode Value = Resolve(
        Environment.GetEnvironmentVariable("HARBOR_MASCOT"),
        Environment.GetEnvironmentVariable("HARBOR_MASCOT_MODE"));

    private static MascotMode? _overrideForTests;

    /// <summary>Render-path view: the test override when set, else the env value.</summary>
    internal static MascotMode Current => _overrideForTests ?? Value;

    /// <summary>Pins the mascot mode for deterministic tests; null restores the env value.</summary>
    internal static void SetOverrideForTests(MascotMode? mode) => _overrideForTests = mode;

    /// <summary>Pure resolver (unit-testable): unknown values fall back to the footer default.</summary>
    internal static MascotMode Resolve(string? mascot, string? mode)
    {
        string? primary = string.IsNullOrWhiteSpace(mascot) ? null : mascot.Trim().ToLowerInvariant();
        if (primary == "off")
        {
            return MascotMode.Off;
        }

        string? overrideMode = string.IsNullOrWhiteSpace(mode) ? null : mode.Trim().ToLowerInvariant();
        return (overrideMode ?? primary) switch
        {
            "off" => MascotMode.Off,
            "auto" => ResolveAuto(),
            "panel" or "3d" => MascotMode.Panel,
            "kitty" => MascotMode.Kitty,
            "compact" => MascotMode.Compact,
            "footer" => MascotMode.Footer,
            _ => MascotMode.Footer,
        };
    }

    /// <summary>
    /// Resolves <c>auto</c>: Kitty when the environment proves Ghostty/Kitty,
    /// 3D hybrid otherwise; tmux/screen and SSH always stay on 3D.
    /// </summary>
    public static MascotMode ResolveAuto(Func<string, string?>? lookup = null)
    {
        Func<string, string?> get = lookup ?? Environment.GetEnvironmentVariable;
        if (!string.IsNullOrEmpty(get("TMUX")) || !string.IsNullOrEmpty(get("STY"))
            || !string.IsNullOrEmpty(get("SSH_CONNECTION")) || !string.IsNullOrEmpty(get("SSH_TTY")))
        {
            return MascotMode.Panel;
        }

        bool kitty = !string.IsNullOrEmpty(get("KITTY_WINDOW_ID"))
            || !string.IsNullOrEmpty(get("KITTY_PID"))
            || (get("TERM")?.Contains("kitty", StringComparison.OrdinalIgnoreCase) == true);
        bool ghostty = !string.IsNullOrEmpty(get("GHOSTTY_RESOURCES_DIR"))
            || string.Equals(get("TERM_PROGRAM"), "ghostty", StringComparison.OrdinalIgnoreCase)
            || (get("TERM")?.Contains("ghostty", StringComparison.OrdinalIgnoreCase) == true);
        return kitty || ghostty ? MascotMode.Kitty : MascotMode.Panel;
    }
}
