// AsyncWaits.cs — the shared bounded-poll waits (V14-05).
//
// Five test projects kept their own copy of this idiom (plus one inline
// loop), differing only in timeout, poll interval, throw-vs-report, and
// message. The differences are parameters here; the defaults are the most
// common shape (5 s timeout, 5 ms poll).

using System.Diagnostics;

namespace Harbor.TestKit;

/// <summary>
///     Bounded polls for a condition a background run establishes
///     asynchronously — a bare <c>Task.Yield()</c> is not a synchronisation
///     point, and an unbounded wait hangs the shard instead of failing it.
/// </summary>
public static class AsyncWaits
{
    /// <summary>
    ///     Polls <paramref name="condition" /> until it holds, then returns.
    ///     Throws <see cref="TimeoutException" /> when the deadline passes
    ///     first; a caller with its own failure wording passes
    ///     <paramref name="timeoutMessage" /> verbatim.
    /// </summary>
    public static async Task WaitForAsync(
        Func<bool> condition,
        string what = "",
        TimeSpan? timeout = null,
        TimeSpan? pollInterval = null,
        string? timeoutMessage = null)
    {
        TimeSpan limit = timeout ?? TimeSpan.FromSeconds(5);
        TimeSpan poll = pollInterval ?? TimeSpan.FromMilliseconds(5);

        var sw = Stopwatch.StartNew();
        while (!condition() && sw.Elapsed < limit)
        {
            await Task.Delay(poll).ConfigureAwait(false);
        }

        if (!condition())
        {
            throw new TimeoutException(timeoutMessage ?? $"Timed out waiting for: {what}");
        }
    }

    /// <summary>
    ///     Polls <paramref name="condition" /> until it holds or the deadline
    ///     passes, and reports which happened instead of throwing.
    /// </summary>
    public static async Task<bool> WaitUntilAsync(
        Func<bool> condition,
        TimeSpan? timeout = null,
        TimeSpan? pollInterval = null)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow + (timeout ?? TimeSpan.FromSeconds(5));
        TimeSpan poll = pollInterval ?? TimeSpan.FromMilliseconds(5);
        while (!condition() && DateTimeOffset.UtcNow < deadline)
        {
            await Task.Delay(poll);
        }

        return condition();
    }

    /// <summary>
    ///     The async-predicate shape: each poll awaits the condition itself
    ///     (a process scan, an HTTP probe), for up to <paramref name="deadline" />.
    /// </summary>
    public static async Task<bool> WaitUntilAsync(
        Func<Task<bool>> condition,
        TimeSpan deadline,
        TimeSpan pollInterval)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < deadline)
        {
            if (await condition())
            {
                return true;
            }

            await Task.Delay(pollInterval);
        }

        return await condition();
    }
}
