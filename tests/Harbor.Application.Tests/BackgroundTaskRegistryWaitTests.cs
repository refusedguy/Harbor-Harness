using CSharpFunctionalExtensions;
using Harbor.Abstractions.Agents;
using Harbor.Application.Agents;
using Harbor.TestKit;
using TUnit.Assertions;

namespace Harbor.Application.Tests;

/// <summary>
///     #1192 (steal/textual <c>wait_for_idle</c>): deterministic test-wait
///     pairing for <see cref="IBackgroundTaskRegistry" /> — poll the registry,
///     not the clock.
/// </summary>
public class BackgroundTaskRegistryWaitTests
{
    private static Func<CancellationToken, Task<Result<SubAgentRunResult>>> QuickRun(
        string output = "done") =>
        _ => Task.FromResult(Result.Success(new SubAgentRunResult("s", "explore", output, 0)));

    /// <summary>
    ///     A run that never finishes on its own and stops when its token
    ///     fires. The completion IS the cancellation (#2093): the run's task
    ///     is settled by the callback the token fires, so the wait and the
    ///     drain do not depend on a thread-pool continuation being scheduled
    ///     on a loaded runner.
    /// </summary>
    private static Func<CancellationToken, Task<Result<SubAgentRunResult>>> HangingRun() =>
        ct =>
        {
            var completion = new TaskCompletionSource<Result<SubAgentRunResult>>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            ct.Register(() => completion.TrySetCanceled(ct));
            return completion.Task;
        };

    [Test]
    public async Task WaitForIdle_EmptyRegistry_IsImmediatelyIdle()
    {
        var registry = new BackgroundTaskRegistry();

        await Assert.That(await registry.WaitForIdleAsync(timeout: TimeSpan.FromMilliseconds(50))).IsTrue();
    }

    [Test]
    public async Task WaitForIdle_CompletingRun_DrainsWithoutSleep()
    {
        var registry = new BackgroundTaskRegistry();
        var gate = new TaskCompletionSource<bool>();
        var started = registry.Start(
            "explore",
            "s-1",
            async ct =>
            {
                await gate.Task.WaitAsync(ct).ConfigureAwait(false);
                return Result.Success(new SubAgentRunResult("s-1", "explore", "done", 1));
            },
            CancellationToken.None);
        await Assert.That(started).IsSuccessful();

        gate.SetResult(true);
        await Assert.That(await registry.WaitForIdleAsync("s-1", TimeSpan.FromSeconds(10))).IsTrue();
    }

    [Test]
    public async Task WaitForIdle_HangingRun_TimesOutInsteadOfHanging()
    {
        var registry = new BackgroundTaskRegistry();
        var started = registry.Start("explore", "s-1", HangingRun(), CancellationToken.None);
        await Assert.That(started).IsSuccessful();

        await Assert.That(await registry.WaitForIdleAsync("s-1", TimeSpan.FromMilliseconds(50))).IsFalse();

        registry.CancelSession("s-1");
        await Assert.That(await registry.WaitForIdleAsync("s-1", TimeSpan.FromSeconds(10))).IsTrue();
    }

    [Test]
    public async Task WaitForIdle_SessionFilter_IgnoresOtherSessions()
    {
        var registry = new BackgroundTaskRegistry();
        var started = registry.Start("explore", "other", HangingRun(), CancellationToken.None);
        await Assert.That(started).IsSuccessful();

        await Assert.That(await registry.WaitForIdleAsync("mine", TimeSpan.FromMilliseconds(50))).IsTrue();
        await Assert.That(await registry.WaitForIdleAsync(timeout: TimeSpan.FromMilliseconds(20))).IsFalse();

        registry.CancelSession("other");
    }

    [Test]
    public async Task WaitForIdle_QuickRun_ResolvesTrue()
    {
        var registry = new BackgroundTaskRegistry();
        var started = registry.Start("explore", "s-1", QuickRun(), CancellationToken.None);
        await Assert.That(started).IsSuccessful();

        await Assert.That(await registry.WaitForIdleAsync("s-1", TimeSpan.FromSeconds(10))).IsTrue();
    }

    [Test]
    public async Task Start_ConcurrentStorm_ReservesCapExactlyOnce()
    {
        var registry = new BackgroundTaskRegistry();
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<Result<string>>[] attempts = Enumerable.Range(0, 32)
            .Select(_ => Task.Run(async () =>
            {
                await start.Task.ConfigureAwait(false);
                return registry.Start("explore", "storm", HangingRun(), CancellationToken.None);
            }))
            .ToArray();

        start.SetResult();
        Result<string>[] results = await Task.WhenAll(attempts);

        int succeeded = 0;
        foreach (Result<string> result in results)
        {
            if (result.IsSuccess)
                succeeded++;
        }

        await Assert.That(succeeded).IsEqualTo(8)
            .Because("the cap of 8 must be reserved atomically across concurrent starts from every session.");
        await Assert.That(registry.PendingCount).IsEqualTo(8);

        registry.CancelSession("storm");
        await Assert.That(await registry.WaitForIdleAsync("storm", TimeSpan.FromSeconds(10))).IsTrue();
    }

    [Test]
    public async Task Start_ThenImmediateCancel_CancelSessionSeesJustStartedRun()
    {
        var registry = new BackgroundTaskRegistry();
        Result<string> started = registry.Start("explore", "s-1", HangingRun(), CancellationToken.None);
        await Assert.That(started).IsSuccessful();

        int cancelled = registry.CancelSession("s-1");
        await Assert.That(cancelled).IsEqualTo(1)
            .Because("the run and its source are registered before the dedicated thread starts.");
        await Assert.That(await registry.WaitForIdleAsync("s-1", TimeSpan.FromSeconds(10))).IsTrue();

        IReadOnlyList<BackgroundTaskCompletion> drained = await registry.DrainCompletedAsync("s-1");
        await Assert.That(drained.Count).IsEqualTo(1);
        await Assert.That(drained[0].Result.IsFailure).IsTrue();
        await Assert.That(drained[0].Result.Error).Contains("cancelled");
    }
}
