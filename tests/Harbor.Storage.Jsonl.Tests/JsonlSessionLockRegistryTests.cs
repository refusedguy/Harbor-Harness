namespace Harbor.Storage.Jsonl.Tests;

/// <summary>
///     The JSONL store's per-session lock registry keeps one semaphore per
///     session, honors cancellation before creating an entry, and drops the
///     entry on delete.
/// </summary>
public class JsonlSessionLockRegistryTests
{
    [Test]
    public async Task AcquireAsync_SameSession_SharesOneSemaphore_AndDifferentSessionsAreDistinct()
    {
        var registry = new JsonlSessionLockRegistry();

        SemaphoreSlim first = await registry.AcquireAsync("session-a", CancellationToken.None);
        SemaphoreSlim second = await registry.AcquireAsync("session-a", CancellationToken.None);
        SemaphoreSlim other = await registry.AcquireAsync("session-b", CancellationToken.None);

        await Assert.That(ReferenceEquals(first, second)).IsTrue()
            .Because("two writers to one session must serialize on the same semaphore");
        await Assert.That(ReferenceEquals(first, other)).IsFalse()
            .Because("unrelated sessions must not share a mutex");
    }

    [Test]
    public async Task AcquireAsync_PreCancelledToken_Throws_AndCreatesNoEntry()
    {
        var registry = new JsonlSessionLockRegistry();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.That(async () =>
        {
            await registry.AcquireAsync("session-a", cts.Token);
        }).Throws<OperationCanceledException>();

        await Assert.That(registry.Contains("session-a")).IsFalse()
            .Because("cancellation is observed before the registry is touched");
    }

    [Test]
    public async Task Evict_RemovesEntry_AndNextAcquireCreatesAFreshSemaphore()
    {
        var registry = new JsonlSessionLockRegistry();
        SemaphoreSlim first = await registry.AcquireAsync("session-a", CancellationToken.None);
        await Assert.That(registry.Contains("session-a")).IsTrue();

        registry.Evict("session-a");
        await Assert.That(registry.Contains("session-a")).IsFalse()
            .Because("a deleted session must not leave its semaphore pinned forever");

        SemaphoreSlim next = await registry.AcquireAsync("session-a", CancellationToken.None);
        await Assert.That(ReferenceEquals(first, next)).IsFalse()
            .Because("the evicted entry is recreated on the next acquire");
    }
}
