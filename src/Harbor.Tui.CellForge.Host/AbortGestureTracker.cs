namespace Harbor.Tui.CellForge.Host;

/// <summary>
///     Owns the idle double-Ctrl+C quit gesture window (#49 PR1): arms on the
///     first idle Ctrl+C, confirms quit on the second press inside the window,
///     and re-arms after the window elapses or on <see cref="Reset()" />.
/// </summary>
internal sealed class AbortGestureTracker
{
    /// <summary>Idle-Ctrl+C window for the «press again to quit» gesture.</summary>
    internal const long QuitGestureWindowMs = 2000;

    // -1, NOT long.MinValue: TickCount64 is non-negative uptime ms, so
    // `now − long.MinValue` overflows to a NEGATIVE value and the first idle
    // Ctrl+C would satisfy the quit-window check immediately (CE-5 PTY-suite
    // finding: paste scenario exited on the FIRST press with no hint).
    private long _lastIdlePressMs = -1;

    /// <summary>Timestamp of the armed idle press, or -1 when no press is armed.</summary>
    internal long LastIdlePressMs => _lastIdlePressMs;

    /// <summary>Disarms the gesture (after a submit or a busy abort).</summary>
    internal void Reset() => _lastIdlePressMs = -1;

    /// <summary>
    ///     Records an idle quit press at <paramref name="now" />. Returns
    ///     <see langword="true" /> when it is the second press inside the
    ///     window and the quit should proceed; otherwise arms the gesture for
    ///     the hint path and returns <see langword="false" />.
    /// </summary>
    internal bool TryConfirmQuit(long now)
    {
        if (!IsSecondPressWithinWindow(now, _lastIdlePressMs))
        {
            _lastIdlePressMs = now;
            return false;
        }

        return true;
    }

    /// <summary>
    ///     The #49 PR1 double-press window as a pure predicate, so the timer
    ///     decision is testable without a terminal. A negative
    ///     <paramref name="lastPressMs" /> is the "no press yet" sentinel and
    ///     never satisfies the window (CE-5: uptime arithmetic must not let the
    ///     first Ctrl+C quit on its own).
    /// </summary>
    internal static bool IsSecondPressWithinWindow(long now, long lastPressMs) =>
        lastPressMs >= 0 && now - lastPressMs <= QuitGestureWindowMs;
}
