namespace Harbor.Tui.CellForge.Streaming;

/// <summary>How much of the pending line queue a tick should drain.</summary>
public enum DrainPlanKind : byte
{
    /// <summary>Reveal one line this tick — looks like typing at ~tick rate.</summary>
    Single = 0,

    /// <summary>Reveal everything queued this tick — final flush / commit.</summary>
    BatchAll = 1,

    /// <summary>Bounded catch-up batch (~1/8 of the queue, at least one line).</summary>
    CatchUp = 2,
}

/// <summary>Queue pressure snapshot for <see cref="CommitTickPacer.Decide"/>.</summary>
public readonly record struct QueueSnapshot(int Depth, TimeSpan OldestAge);

/// <summary>
/// Adaptive commit pacing with codex-rs hysteresis (widgets §3.4):
/// enter CatchUp when the queue holds ≥ 8 lines OR the oldest line is older
/// than 120 ms; exit when ≤ 2 lines AND ≤ 40 ms, held for 250 ms inside the
/// mode; re-entry blocked for another 250 ms after exit (anti-flapping);
/// age > 300 ms asks for a catch-up batch regardless of mode.
///
/// CatchUp is proportional, never an all-at-once dump: each tick reveals
/// <see cref="TakeCount"/> (queue/8, minimum one line), so a burst still
/// paints a smooth tail instead of a second-tick teleport.
///
/// Deterministic: time is injected as monotonic milliseconds — no wall clock.
/// </summary>
public sealed class CommitTickPacer
{
    public const int EnterDepth = 8;
    public static readonly TimeSpan EnterAge = TimeSpan.FromMilliseconds(120);
    public const int ExitDepth = 2;
    public static readonly TimeSpan ExitAge = TimeSpan.FromMilliseconds(40);
    public static readonly TimeSpan ExitHold = TimeSpan.FromMilliseconds(250);
    public static readonly TimeSpan ReenterHold = TimeSpan.FromMilliseconds(250);
    public static readonly TimeSpan SevereAge = TimeSpan.FromMilliseconds(300);

    /// <summary>Current pacing mode.</summary>
    public bool IsCatchUp { get; private set; }

    private long _enteredAtMs = long.MinValue;
    private long _exitedAtMs = long.MinValue;

    /// <summary>
    /// Number of queued lines one tick reveals under <paramref name="plan"/>.
    /// CatchUp scales with the queue (ceil(depth/8)) with a one-line floor;
    /// BatchAll is the explicit final-flush path only.
    /// </summary>
    public static int TakeCount(DrainPlanKind plan, int depth)
    {
        if (depth <= 0)
        {
            return 0;
        }

        return plan switch
        {
            DrainPlanKind.BatchAll => depth,
            DrainPlanKind.CatchUp => Math.Max(1, (depth + 7) / 8),
            _ => 1,
        };
    }

    /// <summary>
    /// Decides how much to drain on this tick and advances the hysteresis
    /// state machine. <paramref name="nowMs"/> is monotonic.
    /// </summary>
    public DrainPlanKind Decide(QueueSnapshot snap, long nowMs)
    {
        if (!IsCatchUp)
        {
            // Severe lag asks for the catch-up batch without switching modes.
            if (snap.OldestAge > SevereAge)
            {
                return DrainPlanKind.CatchUp;
            }

            bool pressure = snap.Depth >= EnterDepth || snap.OldestAge > EnterAge;
            bool reentryAllowed = _exitedAtMs == long.MinValue || nowMs - _exitedAtMs >= ReenterHold.TotalMilliseconds;
            if (pressure && reentryAllowed)
            {
                IsCatchUp = true;
                _enteredAtMs = nowMs;
            }

            return DrainPlanKind.Single;
        }

        // CatchUp mode: leave only after both thresholds are calm AND the
        // minimum stay has elapsed. The exit decision still takes one bounded
        // batch this tick.
        bool calm = snap.Depth <= ExitDepth && snap.OldestAge <= ExitAge;
        bool heldLongEnough = nowMs - _enteredAtMs >= ExitHold.TotalMilliseconds;
        if (calm && heldLongEnough)
        {
            IsCatchUp = false;
            _exitedAtMs = nowMs;
        }

        return DrainPlanKind.CatchUp;
    }
}
