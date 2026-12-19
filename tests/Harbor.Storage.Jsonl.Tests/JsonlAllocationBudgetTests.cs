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
}
