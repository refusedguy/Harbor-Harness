using BenchmarkDotNet.Attributes;
using Harbor.Abstractions.Models;
using Harbor.Storage.Jsonl;
using Harbor.TestKit;
using Microsoft.Extensions.Logging.Abstractions;

namespace Harbor.Benchmarks;

/// <summary>
///     Benchmarks the JSONL paging, cache and append-refresh paths on a
///     realistic 5,000-message session fixture. The session file is seeded once
///     in <c>GlobalSetup</c> with the store's own line encoder (header through
///     <see cref="JsonlSessionStore.CreateAsync" />, alternating user/assistant
///     messages through the internal <c>MessageEntry</c> encoder), so the
///     measured operations see the same on-disk shape a real session has.
///     Rows cover tail paging with a cold and a warm tail window, a page before
///     the tail cursor with a cold and a warm window, a full 5k read cold and
///     warm, stats derivation cold and warm, and appending after the 5,000th
///     message with a cold cache and with a warm cache refresh (plus the
///     immediate read after refresh).
///     <para><b>Measurement contract (#408)</b> — what each row includes:</para>
///     <list type="bullet">
///         <item><c>Operation:</c> one <see cref="JsonlSessionStore.GetMessagesPageAsync" />
///         call (limit 50, tail or cursor), one
///         <see cref="JsonlSessionStore.GetMessagesAsync" /> call, one
///         <see cref="JsonlSessionStore.GetStatsAsync" /> call, or one
///         <see cref="JsonlSessionStore.AppendMessageAsync" /> call over the
///         5,000-message session (the append-then-read row adds one cached full
///         read).</item>
///         <item><c>Payload:</c> a deterministic 5,000-message JSONL session:
///         alternating user and assistant messages with fixed ids/timestamps, a
///         256-character assistant text part and usage on every assistant
///         message; the appended message is one fixed user message with id
///         <c>m5000</c>.</item>
///         <item><c>StateReset:</c> cold rows create a fresh
///         <see cref="JsonlSessionStore" /> per iteration so both caches start
///         empty; warm rows reuse a store warmed in <c>GlobalSetup</c>; append
///         rows copy the seeded master file into a fresh temp directory per
///         iteration, then delete that directory in <c>[IterationCleanup]</c>.
///         The master file is never mutated.</item>
///         <item><c>Drain:</c> none — the store has no background queue or flusher;
///         every append is awaited and the file is closed before the row returns.</item>
///         <item><c>RetainedState:</c> the warm paging store retains its bounded tail
///         window, the warm read store retains the parsed 5k surface/log cache
///         (under the store's byte budget), and append setup retains the parsed
///         warm cache for that iteration; the per-iteration directory is removed
///         after each iteration.</item>
///         <item><c>AwaitSemantics:</c> every row awaits the store operation(s);
///         the append rows await both the append and, where present, the
///         subsequent read. Setup calls are synchronous BDN hooks.</item>
///         <item><c>AllocAttribution:</c> cold paging scans and parses only the tail
///         suffix and allocates the returned page/message graph; warm paging
///         allocates the returned page object/list; full cold/warm reads allocate
///         the result wrapper (cold also allocates the parsed graph); stats cold
///         streams the file and allocates the metadata result (warm aggregates the
///         cached surface); append rows allocate the encoded message line and the
///         refresh result, and the append-then-read row adds the cached result
///         wrapper without reparsing the file.</item>
///     </list>
/// </summary>
[MemoryDiagnoser]
[SimpleJob(warmupCount: 3, iterationCount: 5)]
public class JsonlSessionPagingBenchmark
{
    private const int SeedMessageCount = 5_000;
    private const int PageLimit = 50;
    private const string SessionDirectory = "/tmp/bench";

    private static readonly DateTimeOffset Epoch =
        new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private string _masterRoot = null!;
    private string _masterFile = null!;
    private string _sessionId = null!;
    private string _beforeCursor = null!;

    private JsonlSessionStore _warmPagingStore = null!;
    private JsonlSessionStore _warmReadStore = null!;
    private JsonlSessionStore _coldStore = null!;

    private JsonlSessionStore _appendStore = null!;
    private UserMessage _appendMessage = null!;
    private string? _iterationRoot;

    [GlobalSetup]
    public void Setup()
    {
        _masterRoot = Path.Combine(
            Path.GetTempPath(),
            "harbor-bench-jsonl-paging-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_masterRoot);

        var seedStore = new JsonlSessionStore(_masterRoot, NullLogger<JsonlSessionStore>.Instance);
#pragma warning disable RS0030 // Do not use APIs banned for analyzers — BenchmarkDotNet GlobalSetup is sync
        var created = seedStore.CreateAsync(SessionDirectory, "code", "stub", "stub-1")
            .GetAwaiter().GetResult();
#pragma warning restore RS0030
        if (created.IsFailure)
        {
            throw new InvalidOperationException($"seed create failed: {created.Error}");
        }

        _sessionId = created.Value.Id;
        _masterFile = Path.Combine(_masterRoot, _sessionId + ".jsonl");
        SeedSessionFile(_masterFile, _sessionId);

        _warmPagingStore = new JsonlSessionStore(_masterRoot, NullLogger<JsonlSessionStore>.Instance);
#pragma warning disable RS0030 // sync BDN setup hook
        var tail = _warmPagingStore.GetMessagesPageAsync(_sessionId, PageLimit)
            .GetAwaiter().GetResult();
        if (tail.IsFailure || tail.Value.Messages.Count != PageLimit || tail.Value.NextCursor is null)
        {
            throw new InvalidOperationException("seed tail page failed");
        }

        _beforeCursor = tail.Value.NextCursor;
        var earlier = _warmPagingStore.GetMessagesPageAsync(_sessionId, PageLimit, _beforeCursor)
            .GetAwaiter().GetResult();
        if (earlier.IsFailure || earlier.Value.Messages.Count != PageLimit)
        {
            throw new InvalidOperationException("seed earlier page failed");
        }

        _warmReadStore = new JsonlSessionStore(_masterRoot, NullLogger<JsonlSessionStore>.Instance);
        var warmFull = _warmReadStore.GetMessagesAsync(_sessionId).GetAwaiter().GetResult();
#pragma warning restore RS0030
        if (warmFull.IsFailure || warmFull.Value.Count != SeedMessageCount)
        {
            throw new InvalidOperationException("seed warm read failed");
        }
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        TryDeleteDirectory(_iterationRoot);
        TryDeleteDirectory(_masterRoot);
    }

    [IterationSetup(Targets =
    [
        nameof(PageTail_Cold),
        nameof(PageBeforeCursor_Cold),
        nameof(FullRead_Cold),
        nameof(Stats_Cold),
    ])]
    public void ColdStoreSetup()
    {
        _coldStore = new JsonlSessionStore(_masterRoot, NullLogger<JsonlSessionStore>.Instance);
    }

    [IterationSetup(Target = nameof(Append_After5k_Cold))]
    public void AppendColdSetup()
    {
        RestoreAppendFile(warmCache: false);
    }

    [IterationSetup(Targets =
    [
        nameof(Append_After5k_CacheRefresh),
        nameof(AppendThenRead_After5k_CacheRefresh),
    ])]
    public void AppendWarmSetup()
    {
        RestoreAppendFile(warmCache: true);
    }

    [IterationCleanup]
    public void IterationCleanup()
    {
        TryDeleteDirectory(_iterationRoot);
        _iterationRoot = null;
    }

    [Benchmark(Description = "GetMessagesPageAsync tail limit 50 (cold tail cache, 5k session)")]
    public async Task<int> PageTail_Cold()
    {
        var page = await _coldStore.GetMessagesPageAsync(_sessionId, PageLimit).ConfigureAwait(false);
        if (page.IsFailure)
        {
            throw new InvalidOperationException(page.Error);
        }

        return page.Value.Messages.Count;
    }

    [Benchmark(Description = "GetMessagesPageAsync tail limit 50 (warm tail cache, 5k session)")]
    public async Task<int> PageTail_Warm()
    {
        var page = await _warmPagingStore.GetMessagesPageAsync(_sessionId, PageLimit).ConfigureAwait(false);
        if (page.IsFailure)
        {
            throw new InvalidOperationException(page.Error);
        }

        return page.Value.Messages.Count;
    }

    [Benchmark(Description = "GetMessagesPageAsync before tail cursor (cold tail cache, 5k session)")]
    public async Task<int> PageBeforeCursor_Cold()
    {
        var page = await _coldStore.GetMessagesPageAsync(_sessionId, PageLimit, _beforeCursor)
            .ConfigureAwait(false);
        if (page.IsFailure)
        {
            throw new InvalidOperationException(page.Error);
        }

        return page.Value.Messages.Count;
    }

    [Benchmark(Description = "GetMessagesPageAsync before tail cursor (warm tail cache, 5k session)")]
    public async Task<int> PageBeforeCursor_Warm()
    {
        var page = await _warmPagingStore.GetMessagesPageAsync(_sessionId, PageLimit, _beforeCursor)
            .ConfigureAwait(false);
        if (page.IsFailure)
        {
            throw new InvalidOperationException(page.Error);
        }

        return page.Value.Messages.Count;
    }

    [Benchmark(Description = "GetMessagesAsync full 5k read (cold cache)")]
    public async Task<int> FullRead_Cold()
    {
        var messages = await _coldStore.GetMessagesAsync(_sessionId).ConfigureAwait(false);
        if (messages.IsFailure)
        {
            throw new InvalidOperationException(messages.Error);
        }

        return messages.Value.Count;
    }

    [Benchmark(Description = "GetMessagesAsync full 5k read (warm cache)")]
    public async Task<int> FullRead_Warm()
    {
        var messages = await _warmReadStore.GetMessagesAsync(_sessionId).ConfigureAwait(false);
        if (messages.IsFailure)
        {
            throw new InvalidOperationException(messages.Error);
        }

        return messages.Value.Count;
    }

    [Benchmark(Description = "GetStatsAsync 5k session (cold stats scan)")]
    public async Task<int> Stats_Cold()
    {
        var stats = await _coldStore.GetStatsAsync(_sessionId).ConfigureAwait(false);
        if (stats.IsFailure)
        {
            throw new InvalidOperationException(stats.Error);
        }

        return stats.Value.MessageCount;
    }

    [Benchmark(Description = "GetStatsAsync 5k session (warm parsed cache)")]
    public async Task<int> Stats_Warm()
    {
        var stats = await _warmReadStore.GetStatsAsync(_sessionId).ConfigureAwait(false);
        if (stats.IsFailure)
        {
            throw new InvalidOperationException(stats.Error);
        }

        return stats.Value.MessageCount;
    }

    [Benchmark(Description = "AppendMessageAsync after 5k (cold cache)")]
    public async Task<int> Append_After5k_Cold()
    {
        var appended = await _appendStore.AppendMessageAsync(_sessionId, _appendMessage).ConfigureAwait(false);
        if (appended.IsFailure)
        {
            throw new InvalidOperationException(appended.Error);
        }

        return _appendStore.CachedSessionCount;
    }

    [Benchmark(Description = "AppendMessageAsync after 5k (warm cache incremental refresh)")]
    public async Task<int> Append_After5k_CacheRefresh()
    {
        var appended = await _appendStore.AppendMessageAsync(_sessionId, _appendMessage).ConfigureAwait(false);
        if (appended.IsFailure || _appendStore.CachedSessionCount != 1)
        {
            throw new InvalidOperationException("warm append did not refresh the cached surface");
        }

        return _appendStore.CachedSessionCount;
    }

    [Benchmark(Description = "AppendMessageAsync after 5k + cached read (warm refresh)")]
    public async Task<int> AppendThenRead_After5k_CacheRefresh()
    {
        var appended = await _appendStore.AppendMessageAsync(_sessionId, _appendMessage).ConfigureAwait(false);
        if (appended.IsFailure)
        {
            throw new InvalidOperationException(appended.Error);
        }

        var read = await _appendStore.GetMessagesAsync(_sessionId).ConfigureAwait(false);
        if (read.IsFailure
            || read.Value.Count != SeedMessageCount + 1
            || read.Value[^1].Id != _appendMessage.Id)
        {
            throw new InvalidOperationException("cached read did not observe the refreshed append");
        }

        return read.Value.Count;
    }

    private void RestoreAppendFile(bool warmCache)
    {
        _iterationRoot = Path.Combine(
            Path.GetTempPath(),
            "harbor-bench-jsonl-paging-iter-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_iterationRoot);
        string target = Path.Combine(_iterationRoot, _sessionId + ".jsonl");
        File.Copy(_masterFile, target, overwrite: true);
        _appendStore = new JsonlSessionStore(_iterationRoot, NullLogger<JsonlSessionStore>.Instance);
        _appendMessage = CreateAppendMessage(_sessionId);

        if (!warmCache)
        {
            return;
        }

#pragma warning disable RS0030 // sync BDN setup hook
        var warm = _appendStore.GetMessagesAsync(_sessionId).GetAwaiter().GetResult();
#pragma warning restore RS0030
        if (warm.IsFailure || warm.Value.Count != SeedMessageCount)
        {
            throw new InvalidOperationException("append warm cache setup failed");
        }
    }

    private static void SeedSessionFile(string file, string sessionId)
    {
        using var stream = new FileStream(
            file, FileMode.Append, FileAccess.Write, FileShare.Read, bufferSize: 64 * 1024);
        for (int i = 0; i < SeedMessageCount; i++)
        {
            AgentMessage message = CreateSeedMessage(sessionId, i);
            var entry = new MessageEntry(
                "message",
                message.Id,
                message.ParentId,
                message.Role,
                message.CreatedAt,
                JsonlMessageCodec.SerializeMessagePayload(message));
            byte[] line = SessionFileIO.EncodeLine(entry, JsonlCodecContext.Default.MessageEntry);
            stream.Write(line);
        }
    }

    private static AgentMessage CreateSeedMessage(string sessionId, int index)
    {
        DateTimeOffset createdAt = Epoch.AddSeconds(index);
        return (index & 1) == 0
            ? TestMessages.User(
                $"User turn {index}: inspect the JSONL paging cache and explain the hot path.",
                id: $"m{index}",
                sessionId: sessionId,
                createdAt: createdAt,
                agent: "code",
                model: "stub-1")
            : TestMessages.Assistant(
                $"Assistant reply {index}: " + new string('y', 256),
                id: $"m{index}",
                sessionId: sessionId,
                createdAt: createdAt,
                usage: new Usage(120, 40),
                model: "stub-1");
    }

    private static UserMessage CreateAppendMessage(string sessionId) =>
        TestMessages.User(
            "User turn after 5,000 messages: append and refresh the warm cache.",
            id: "m5000",
            sessionId: sessionId,
            createdAt: Epoch.AddSeconds(SeedMessageCount),
            agent: "code",
            model: "stub-1");

    private static void TryDeleteDirectory(string? directory)
    {
        if (string.IsNullOrEmpty(directory))
        {
            return;
        }

        try
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        catch
        {
            // Best-effort temp cleanup; a lingering directory must not fail a run.
        }
    }
}
