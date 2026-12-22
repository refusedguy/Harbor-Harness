using System.Reflection;
using Harbor.Abstractions.Resilience;

namespace Harbor.Storage.Jsonl.Tests;

/// <summary>
/// #1586 — the bounded snapshot retry is a Decorator over a single attempt
/// (<see cref="SessionSnapshotRetryPolicy" />), not a loop inside the reader:
/// the attempt budget and the backoff are the shared
/// <see cref="TransientFailurePolicy" /> verdict, and the last attempt is
/// returned as-is.
/// </summary>
public class SessionSnapshotRetryPolicyTests
{
    [Test]
    public async Task ExecuteAsync_CompleteOnFirstAttempt_RunsOnceAndReturnsIt()
    {
        int calls = 0;

        string result = await SessionSnapshotRetryPolicy.ExecuteAsync(
            attempt: _ =>
            {
                calls++;
                return Task.FromResult("stable");
            },
            isComplete: _ => true,
            CancellationToken.None);

        await Assert.That(result).IsEqualTo("stable");
        await Assert.That(calls).IsEqualTo(1);
    }

    [Test]
    public async Task ExecuteAsync_NeverComplete_StopsAtSharedBudgetAndReturnsLastAttempt()
    {
        int calls = 0;

        int result = await SessionSnapshotRetryPolicy.ExecuteAsync(
            attempt: _ =>
            {
                calls++;
                return Task.FromResult(calls);
            },
            isComplete: _ => false,
            CancellationToken.None);

        // The budget is the shared verdict's, not a reader-private constant.
        await Assert.That(calls).IsEqualTo(TransientFailurePolicy.DefaultMaxAttempts);
        await Assert.That(result).IsEqualTo(TransientFailurePolicy.DefaultMaxAttempts);
    }

    [Test]
    public async Task ExecuteAsync_CompletesLate_ReturnsWinningAttempt()
    {
        int calls = 0;

        string result = await SessionSnapshotRetryPolicy.ExecuteAsync(
            attempt: _ =>
            {
                calls++;
                return Task.FromResult(calls < 2 ? "moving" : "settled");
            },
            isComplete: value => value == "settled",
            CancellationToken.None);

        await Assert.That(result).IsEqualTo("settled");
        await Assert.That(calls).IsEqualTo(2);
    }

    [Test]
    public async Task ExecuteAsync_UnretryableOutcome_ReturnsImmediately()
    {
        // A failure (e.g. an unbounded file) is complete on arrival: retrying
        // cannot fix it, so the decorator must not burn the budget on it.
        int calls = 0;

        string result = await SessionSnapshotRetryPolicy.ExecuteAsync(
            attempt: _ =>
            {
                calls++;
                return Task.FromResult("fatal");
            },
            isComplete: value => value == "fatal",
            CancellationToken.None);

        await Assert.That(result).IsEqualTo("fatal");
        await Assert.That(calls).IsEqualTo(1);
    }

    [Test]
    [NotInParallel]
    public async Task ExecuteAsync_MovingFileRetry_DoesNotStallForTransportBackoff()
    {
        // Regression for subagent parent-turn stalls: a concurrent append makes
        // one snapshot attempt unstable, and the retry used to sleep the 200 ms
        // transport default. A local file race must settle on the short ladder.
        int calls = 0;
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();

        string result = await SessionSnapshotRetryPolicy.ExecuteAsync(
            attempt: _ =>
            {
                calls++;
                return Task.FromResult(calls < 2 ? "moving" : "settled");
            },
            isComplete: value => value == "settled",
            CancellationToken.None);

        stopwatch.Stop();

        await Assert.That(result).IsEqualTo("settled");
        await Assert.That(calls).IsEqualTo(2);
        await Assert.That(stopwatch.ElapsedMilliseconds)
            .IsLessThan((long)(TransientFailurePolicy.DefaultFirstRetryDelay.TotalMilliseconds * 0.75))
            .Because(
                $"a local snapshot race retried after {stopwatch.ElapsedMilliseconds} ms; "
                + $"the transport backoff is {TransientFailurePolicy.DefaultFirstRetryDelay.TotalMilliseconds} ms");
    }

    [Test]
    [NotInParallel]
    public async Task ExecuteAsync_FileGrowthRace_RetriesAndSettlesOnTheNewGeneration()
    {
        string path = Path.Combine(
            Path.GetTempPath(), $"harbor-snapshot-race-{Guid.NewGuid():N}.txt");
        try
        {
            await File.WriteAllTextAsync(path, "header\n");
            int calls = 0;
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();

            string result = await SessionSnapshotRetryPolicy.ExecuteAsync(
                attempt: _ =>
                {
                    calls++;
                    if (calls == 1)
                    {
                        // A concurrent append lands while this attempt is in flight,
                        // so the reader's pre/post stat pairing reports instability.
                        File.AppendAllText(path, "appended\n");
                        return Task.FromResult("header\n");
                    }

                    return Task.FromResult(File.ReadAllText(path));
                },
                isComplete: value => value.Contains("appended", StringComparison.Ordinal),
                CancellationToken.None);

            stopwatch.Stop();
            await Assert.That(result).Contains("appended");
            await Assert.That(calls).IsEqualTo(2);
            await Assert.That(stopwatch.ElapsedMilliseconds)
                .IsLessThan((long)(TransientFailurePolicy.DefaultFirstRetryDelay.TotalMilliseconds * 0.75));
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Test]
    public async Task RetryDelay_StaysInsideTheLocalFileBounds()
    {
        for (int attempt = 1; attempt <= TransientFailurePolicy.DefaultMaxAttempts; attempt++)
        {
            TimeSpan delay = SessionSnapshotRetryPolicy.RetryDelay(attempt);
            await Assert.That(delay).IsGreaterThan(TimeSpan.Zero);
            await Assert.That(delay.TotalMilliseconds)
                .IsLessThanOrEqualTo(50d)
                .Because("the snapshot retry step is capped for a local file append race");
            await Assert.That(delay.TotalMilliseconds)
                .IsLessThan(TransientFailurePolicy.DefaultFirstRetryDelay.TotalMilliseconds);
        }
    }

    [Test]
    public async Task ExecuteAsync_CancelledToken_ThrowsWithoutRunning()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        int calls = 0;
        await Assert.That(async () =>
            await SessionSnapshotRetryPolicy.ExecuteAsync(
                attempt: _ =>
                {
                    calls++;
                    return Task.FromResult(0);
                },
                isComplete: _ => true,
                cts.Token)
        ).Throws<OperationCanceledException>();
        await Assert.That(calls).IsEqualTo(0);
    }

    [Test]
    public async Task SessionFileReader_DeclaresNoRetryBudgetOfItsOwn()
    {
        // #1586 pin: the attempt cap and the first-retry delay belong to the
        // shared policy (TransientFailurePolicy), not to the reader — otherwise
        // the same knob is edited in two places and the copies quietly disagree
        // (#572 shape). Mirrors TransportRetryOwnershipRules for the MCP side.
        string[] banned = ["MaxSnapshotAttempts", "MaxAttempts", "FirstRetryDelay"];

        FieldInfo[] ownFields = typeof(SessionFileReader).GetFields(
            BindingFlags.Public | BindingFlags.NonPublic
            | BindingFlags.Static | BindingFlags.Instance
            | BindingFlags.DeclaredOnly);

        List<string> violations = ownFields
            .Where(f => banned.Contains(f.Name, StringComparer.Ordinal))
            .Select(f => f.Name)
            .ToList();

        await Assert.That(violations).IsEmpty();
    }
}
