using System.Text;
using Harbor.Abstractions.Models;
using Microsoft.Extensions.Logging.Abstractions;
using TUnit.Core;
using Harbor.TestKit;
namespace Harbor.Storage.Jsonl.Tests;

/// <summary>
/// Allocation-budget coverage for the JSONL read hot path (#186).
/// <c>JsonlLineParser.Parse</c> is the per-line span fast path (no
/// per-line <c>JsonDocument</c>); <c>GetMessagesAsync</c> is the
/// store-level read it feeds. Bounds are generous, CI-safe tripwires in the
/// <c>SpanParserTests</c> tradition — a <c>JsonDocument</c>-per-line revert
/// blows them, the span path stays comfortably inside.
///
/// <para>
///     <see cref="GetMessages_SeededStore_StaysBounded" /> measures an awaited
///     loop, so it uses <see cref="AllocationProbe.MeasureProcessAsync" /> (the
///     process-wide counter) and the class runs bare
///     <see cref="NotInParallelAttribute" />: a per-thread counter read across
///     an await can resume on another thread and undercount (#741).
/// </para>
/// </summary>
[NotInParallel]
public class JsonlAllocationBudgetTests
{
    private static JsonlSessionStore CreateStore()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"harbor-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        return new JsonlSessionStore(tempDir, NullLogger<JsonlSessionStore>.Instance);
    }

    [Test]
    public async Task Parse_UserLine_StaysBounded()
    {
        byte[] line = Encoding.UTF8.GetBytes(
            """{"type":"message","id":"m1","createdAt":"2026-01-01T00:00:00Z","role":"user","payload":{"content":"hello","agent":"code","model":"test-model"}}""");

        var first = JsonlLineParser.Parse(line, "sess-1");
        await Assert.That(first).IsSuccessful();
        await Assert.That(((UserMessage)first.Value).Content).IsEqualTo("hello");

        for (int i = 0; i < 200; i++)
        {
            _ = JsonlLineParser.Parse(line, "sess-1");
        }

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        long before = GC.GetAllocatedBytesForCurrentThread();
        const int parses = 1_000;
        for (int i = 0; i < parses; i++)
        {
            _ = JsonlLineParser.Parse(line, "sess-1");
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        TestContext.Current?.Output.WriteLine($"jsonl-alloc: Parse avg = {(double)allocated / parses:F0} B over {parses} user lines");
        await Assert.That(allocated).IsGreaterThan(0L)
            .Because("a zero-byte parse measurement would satisfy the ceiling without measuring the parse path");
        await Assert.That(allocated).IsLessThanOrEqualTo(parses * 8L * 1_024L)
            .Because(
                $"jsonl-alloc: Parse avg = {(double)allocated / parses:F0} B over {parses} user lines "
                + $"(budget {parses * 8L * 1_024L} B in total)");
    }

    [Test]
    public async Task GetMessages_SeededStore_StaysBounded()
    {
        var store = CreateStore();
        try
        {
            var session = (await store.CreateAsync("/test", "code", "anthropic", "claude-opus-4")).Value;
            for (int i = 0; i < 100; i++)
            {
                await store.AppendMessageAsync(session.Id, TestMessages.User($"message {i}", id: $"m{i}", sessionId: session.Id, model: "claude-opus-4"));
            }

            var first = await store.GetMessagesAsync(session.Id);
            await Assert.That(first).IsSuccessful();
            await Assert.That(first.Value.Count).IsEqualTo(100);

            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();

            const int reads = 20;
            (int delivered, long allocated) = await AllocationProbe.MeasureProcessAsync(async () =>
            {
                int messagesRead = 0;
                for (int i = 0; i < reads; i++)
                {
                    var messages = await store.GetMessagesAsync(session.Id);
                    if (messages.IsSuccess)
                    {
                        messagesRead += messages.Value.Count;
                    }
                }

                return messagesRead;
            });

            TestContext.Current?.Output.WriteLine($"jsonl-alloc: GetMessages(100 msgs) avg = {(double)allocated / reads:F0} B over {reads} reads");
            await Assert.That(delivered).IsEqualTo(reads * 100)
                .Because("the measured window must have read all 100 messages on every one of the reads");
            await Assert.That(allocated).IsGreaterThan(0L)
                .Because("a zero-byte read measurement would satisfy the ceiling without measuring the store read");
            await Assert.That(allocated).IsLessThanOrEqualTo(reads * 512L * 1_024L)
                .Because(
                    $"jsonl-alloc: GetMessages(100 msgs) avg = {(double)allocated / reads:F0} B over {reads} reads "
                    + $"(budget {reads * 512L * 1_024L} B in total)");
        }
        finally
        {
            if (Directory.Exists(store.GetRootDirectory())) Directory.Delete(store.GetRootDirectory(), true);
        }
    }

    [Test]
    public async Task PagedReadAndStats_OnLongSession_DoNotAllocateTheWholeMessageGraph()
    {
        if (!OperatingSystem.IsLinux())
            return; // Tripwire is linux-only: GC accounting varies across OS runtimes.

        const int seedMessages = 300;
        const int bodyPadding = 1024;
        const long maxBytesPerOperation = 512L * 1024L;
        var epoch = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        var store = CreateStore();
        try
        {
            var created = await store.CreateAsync("/test", "code", "anthropic", "claude-opus-4");
            await Assert.That(created).IsSuccessful();
            string sessionId = created.Value.Id;
            for (int i = 0; i < seedMessages; i++)
            {
                string body = $"body {i} " + new string('x', bodyPadding);
                AgentMessage message = i % 2 == 0
                    ? TestMessages.User(body, id: $"m{i}", sessionId: sessionId, createdAt: epoch.AddSeconds(i), model: "claude-opus-4")
                    : TestMessages.Assistant(body, id: $"m{i}", sessionId: sessionId, createdAt: epoch.AddSeconds(i), usage: new Usage(1, 1), model: "claude-opus-4");
                var append = await store.AppendMessageAsync(sessionId, message);
                await Assert.That(append).IsSuccessful();
            }

            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();

            (int pageCount, long pageAllocated) = await AllocationProbe.MeasureProcessAsync(async () =>
            {
                var page = await store.GetMessagesPageAsync(sessionId, 10);
                return page.IsSuccess ? page.Value.Messages.Count : -1;
            });

            await Assert.That(pageCount).IsEqualTo(10)
                .Because("the measured window must have produced the tail page");
            await Assert.That(pageAllocated).IsGreaterThan(0L);
            await Assert.That(pageAllocated).IsLessThanOrEqualTo(maxBytesPerOperation)
                .Because($"a tail page allocated {pageAllocated} B (budget {maxBytesPerOperation} B); the full message graph is far larger");

            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();

            (int statsCount, long statsAllocated) = await AllocationProbe.MeasureProcessAsync(async () =>
            {
                var stats = await store.GetStatsAsync(sessionId);
                return stats.IsSuccess ? stats.Value.MessageCount : -1;
            });

            await Assert.That(statsCount).IsEqualTo(seedMessages / 2)
                .Because("stats aggregate every assistant message on the surface");
            await Assert.That(statsAllocated).IsGreaterThan(0L);
            await Assert.That(statsAllocated).IsLessThanOrEqualTo(maxBytesPerOperation)
                .Because($"streaming stats allocated {statsAllocated} B (budget {maxBytesPerOperation} B); the full message graph is far larger");
            await Assert.That(store.Cache.CachedSessionCount).IsEqualTo(0)
                .Because("neither paged reads nor stats may populate the full message cache");
        }
        finally
        {
            if (Directory.Exists(store.GetRootDirectory())) Directory.Delete(store.GetRootDirectory(), true);
        }
    }

    [Test]
    public async Task AppendThenRead_CostPerPair_StaysWithinBudget()
    {
        if (!OperatingSystem.IsLinux())
            return; // Tripwire is linux-only: GC accounting varies across OS runtimes.

        const int seedMessages = 200;
        const int pairsPerWindow = 16;
        const int windows = 3;
        const long maxBytesPerPair = 32 * 1024;
        long maxTotalBytes = pairsPerWindow * maxBytesPerPair;
        var epoch = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        var store = CreateStore();
        try
        {
            var sessionResult = await store.CreateAsync("/test", "code", "anthropic", "claude-opus-4");
            await Assert.That(sessionResult).IsSuccessful();
            string sessionId = sessionResult.Value.Id;

            for (int i = 0; i < seedMessages; i++)
            {
                var append = await store.AppendMessageAsync(
                    sessionId,
                    TestMessages.User($"seed {i}", id: $"seed-{i}", sessionId: sessionId, createdAt: epoch.AddSeconds(i + 1)));
                await Assert.That(append).IsSuccessful();
            }

            var warm = await store.GetMessagesAsync(sessionId);
            await Assert.That(warm).IsSuccessful();
            await Assert.That(warm.Value.Count).IsEqualTo(seedMessages);

            long best = long.MaxValue;
            int nextId = 0;
            for (int window = 0; window < windows; window++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();

                int startCount = seedMessages + nextId;
                (int pairs, long allocated) = await AllocationProbe.MeasureProcessAsync(async () =>
                {
                    int completed = 0;
                    for (int i = 0; i < pairsPerWindow; i++)
                    {
                        int id = nextId++;
                        var append = await store.AppendMessageAsync(
                            sessionId,
                            TestMessages.User($"tail {id}", id: $"tail-{id}", sessionId: sessionId, createdAt: epoch.AddSeconds(10_000 + id)));
                        if (append.IsFailure)
                            throw new InvalidOperationException(append.Error);

                        var read = await store.GetMessagesAsync(sessionId);
                        if (read.IsFailure || read.Value.Count != startCount + completed + 1)
                            throw new InvalidOperationException("Append+read did not observe the appended message.");
                        completed++;
                    }

                    return completed;
                });

                await Assert.That(pairs).IsEqualTo(pairsPerWindow);
                if (allocated < best) best = allocated;
            }

            TestContext.Current?.Output.WriteLine(
                $"jsonl-alloc: append+read over {seedMessages}-message session = {best / pairsPerWindow} B per pair "
                + $"(min of {windows}; budget {maxBytesPerPair} B per pair)");
            await Assert.That(best).IsGreaterThan(0L)
                .Because("a zero-byte append+read measurement would satisfy the ceiling without measuring the work");
            await Assert.That(best).IsLessThanOrEqualTo(maxTotalBytes)
                .Because(
                    $"jsonl-alloc: append+read after append must hit the updated parse cache instead of reparsing "
                    + $"{seedMessages}+ messages: {best / pairsPerWindow} B per pair (budget {maxBytesPerPair} B/pair)");
        }
        finally
        {
            if (Directory.Exists(store.GetRootDirectory())) Directory.Delete(store.GetRootDirectory(), true);
        }
    }
}
