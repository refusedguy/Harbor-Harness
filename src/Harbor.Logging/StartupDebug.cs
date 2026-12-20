using System.Diagnostics;

namespace Harbor.Logging;

/// <summary>
///     Opt-in startup phase marks that <see cref="TraceRecorder" /> drains into one
///     <c>startup</c> trace record when <c>HARBOR_DEBUG</c> is enabled.
/// </summary>
/// <remarks>
///     Marks are checked behind one cached flag, so normal runs pay only a branch
///     and allocate nothing. The first mark anchors the total; each subsequent mark
///     stores its elapsed milliseconds.
/// </remarks>
public static class StartupDebug
{
    /// <summary>One recorded startup phase name and its elapsed milliseconds since the first mark.</summary>
    internal readonly record struct Phase(string Name, double Milliseconds);

    private static readonly object Gate = new();
    private static readonly List<Phase> Phases = [];
    private static long _firstTimestamp;
    private static int _enabled = -1;

    /// <summary>Record a startup phase mark; no-op when <c>HARBOR_DEBUG</c> is off.</summary>
    /// <param name="phase">Short stable phase name, for example <c>entry</c> or <c>host-built</c>.</param>
    public static void Mark(string phase)
    {
        if (string.IsNullOrEmpty(phase) || !IsEnabled()) return;
        long now = Stopwatch.GetTimestamp();
        long first = Volatile.Read(ref _firstTimestamp);
        if (first == 0)
        {
            long prior = Interlocked.CompareExchange(ref _firstTimestamp, now, 0);
            first = prior == 0 ? now : prior;
        }

        double milliseconds = Math.Round((now - first) * 1000.0 / Stopwatch.Frequency, 3);
        lock (Gate)
        {
            Phases.Add(new Phase(phase, milliseconds));
        }
    }

    internal static bool IsEnabled()
    {
        int state = Volatile.Read(ref _enabled);
        if (state >= 0) return state == 1;
        int computed = TraceRecorder.IsEnabledValue(Environment.GetEnvironmentVariable(TraceRecorder.DebugEnvironmentVariable)) ? 1 : 0;
        int prior = Interlocked.CompareExchange(ref _enabled, computed, -1);
        return (prior == -1 ? computed : prior) == 1;
    }

    internal static IReadOnlyList<Phase> Drain(out double totalMilliseconds)
    {
        totalMilliseconds = 0;
        lock (Gate)
        {
            if (Phases.Count == 0) return [];
            Phase[] phases = [.. Phases];
            Phases.Clear();
            long first = Interlocked.Exchange(ref _firstTimestamp, 0);
            long now = Stopwatch.GetTimestamp();
            totalMilliseconds = first != 0
                ? Math.Round((now - first) * 1000.0 / Stopwatch.Frequency, 3)
                : phases[^1].Milliseconds;
            return phases;
        }
    }

    internal static void ResetForTests(bool? enabled = null)
    {
        lock (Gate)
        {
            Phases.Clear();
            Interlocked.Exchange(ref _firstTimestamp, 0);
            Volatile.Write(ref _enabled, enabled.HasValue ? (enabled.Value ? 1 : 0) : -1);
        }
    }
}
