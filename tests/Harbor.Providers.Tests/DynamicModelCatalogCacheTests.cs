using System.Net;
using System.Text;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Models;
using Harbor.Providers.OpenAiCompatible;
using Harbor.TestKit;
using Microsoft.Extensions.Logging.Abstractions;
using TUnit.Assertions;

namespace Harbor.Providers.Tests;

/// <summary>
///     HC-21: the on-disk model catalogue sanitizes the provider-id filename,
///     writes atomically through a temp sibling, coalesces concurrent fetches
///     per provider, and caps the response size — while preserving the
///     injected-clock freshness seam.
/// </summary>
public class DynamicModelCatalogCacheTests
{
    private static HttpResponseMessage ModelsResponse(string modelId)
    {
        string json = $$"""{"data": [{"id": "{{modelId}}", "name": "{{modelId}}", "context_length": 8192}]}""";
        var response = new HttpResponseMessage(HttpStatusCode.OK);
        response.Content = new StringContent(json, Encoding.UTF8, "application/json");
        return response;
    }

    private static string ModelsJson(int count)
    {
        var builder = new StringBuilder(Math.Max(256, count * 64));
        builder.Append("{\"data\":[");
        for (int i = 0; i < count; i++)
        {
            if (i > 0) builder.Append(',');
            builder.Append("{\"id\":\"model-").Append(i)
                .Append("\",\"name\":\"Model ").Append(i)
                .Append("\",\"context_length\":8192}");
        }

        builder.Append("]}");
        return builder.ToString();
    }

    private static ProviderConfig Config(string id, int refreshHours = 24) => new()
    {
        Id = id,
        DisplayName = id,
        BaseUrl = "https://api.example.com",
        ModelsUrl = "https://api.example.com/v1/models",
        ModelsRefreshHours = refreshHours,
    };

    [Test]
    public async Task Constructor_DoesNotCreateTheCacheDirectoryUntilAFetchNeedsIt()
    {
        string cacheDir = Path.Combine(Path.GetTempPath(), $"harbor-catalog-lazy-{Guid.NewGuid():N}");
        try
        {
            using var http = new HttpClient(new StubHttpMessageHandler(_ => ModelsResponse("m1")));
            var catalog = new DynamicModelCatalog(http, cacheDir, NullLogger<DynamicModelCatalog>.Instance);

            await Assert.That(Directory.Exists(cacheDir)).IsFalse()
                .Because("constructing the catalog at startup must not touch the filesystem");

            Result<IReadOnlyList<ModelInfo>> result = await catalog.GetModelsAsync(Config("lazy"));

            await Assert.That(result).IsSuccessful();
            await Assert.That(Directory.Exists(cacheDir)).IsTrue();
        }
        finally
        {
            if (Directory.Exists(cacheDir)) Directory.Delete(cacheDir, true);
        }
    }

    [Test]
    public async Task GetModelsAsync_HardcodedModels_DoesNotReadOrParseCacheFile()
    {
        string cacheDir = Path.Combine(Path.GetTempPath(), $"harbor-catalog-lazy-{Guid.NewGuid():N}");
        Directory.CreateDirectory(cacheDir);
        string cachePath = Path.Combine(cacheDir, "hardcoded.json");
        await File.WriteAllTextAsync(cachePath, "{ not json");
        try
        {
            int calls = 0;
            using var http = new HttpClient(new StubHttpMessageHandler(_ =>
            {
                Interlocked.Increment(ref calls);
                return new HttpResponseMessage(HttpStatusCode.InternalServerError);
            }));
            var catalog = new DynamicModelCatalog(http, cacheDir, NullLogger<DynamicModelCatalog>.Instance);
            var config = new ProviderConfig
            {
                Id = "hardcoded",
                DisplayName = "Hardcoded",
                BaseUrl = "https://api.example.com",
                ModelsUrl = "https://api.example.com/v1/models",
                Models =
                [
                    new ModelInfo("m1", "hardcoded", "Model 1", 8192, 4096, false, false, true, Pricing.Unknown, "openai"),
                ],
            };

            Result<IReadOnlyList<ModelInfo>> result = await catalog.GetModelsAsync(config);

            await Assert.That(result).IsSuccessful();
            await Assert.That(result.Value.Count).IsEqualTo(1);
            await Assert.That(result.Value[0].Id).IsEqualTo("m1");
            await Assert.That(calls).IsEqualTo(0);
            await Assert.That(await File.ReadAllTextAsync(cachePath)).IsEqualTo("{ not json")
                .Because("a hardcoded catalog must not touch or parse the provider cache file");
        }
        finally
        {
            if (Directory.Exists(cacheDir)) Directory.Delete(cacheDir, true);
        }
    }

    [Test]
    public async Task GetModelsAsync_LargeCacheFile_IsParsedOnDemandAndNotRetainedByTheCatalog()
    {
        string cacheDir = Path.Combine(Path.GetTempPath(), $"harbor-catalog-lazy-{Guid.NewGuid():N}");
        string cachePath = Path.Combine(cacheDir, "lazy.json");
        var clock = new ManualTimeProvider(new DateTimeOffset(2035, 6, 1, 0, 0, 0, TimeSpan.Zero));
        try
        {
            Directory.CreateDirectory(cacheDir);
            await File.WriteAllTextAsync(cachePath, "{ not json yet");
            int calls = 0;
            using var http = new HttpClient(new StubHttpMessageHandler(_ =>
            {
                Interlocked.Increment(ref calls);
                return new HttpResponseMessage(HttpStatusCode.InternalServerError);
            }));
            var catalog = new DynamicModelCatalog(
                http, cacheDir, NullLogger<DynamicModelCatalog>.Instance, clock);

            await WriteCachedModels(cachePath, 600, clock);
            Result<IReadOnlyList<ModelInfo>> first = await catalog.GetModelsAsync(Config("lazy"));

            await Assert.That(first).IsSuccessful();
            await Assert.That(first.Value.Count).IsEqualTo(600);
            await Assert.That(first.Value[0].Id).IsEqualTo("model-0");
            await Assert.That(first.Value[599].Id).IsEqualTo("model-599");
            await Assert.That(calls).IsEqualTo(0);

            await WriteCachedModels(cachePath, 2, clock);
            Result<IReadOnlyList<ModelInfo>> second = await catalog.GetModelsAsync(Config("lazy"));

            await Assert.That(second).IsSuccessful();
            await Assert.That(second.Value.Count).IsEqualTo(2)
                .Because("the catalog parses the cache on demand and does not retain a parsed copy between calls");
            await Assert.That(calls).IsEqualTo(0);
        }
        finally
        {
            if (Directory.Exists(cacheDir)) Directory.Delete(cacheDir, true);
        }
    }

    private static async Task WriteCachedModels(string path, int count, TimeProvider clock)
    {
        await File.WriteAllTextAsync(path, ModelsJson(count));
        File.SetLastWriteTimeUtc(path, clock.GetUtcNow().UtcDateTime);
    }

    [Test]
    public async Task GetModelsAsync_SeparatorBearingProviderId_StaysInsideCacheDirectory()
    {
        string cacheDir = Path.Combine(Path.GetTempPath(), $"harbor-catalog-{Guid.NewGuid():N}");
        string escapedName = $"harbor-escape-{Guid.NewGuid():N}";
        string escapedPath = Path.GetFullPath(Path.Combine(cacheDir, "..", escapedName + ".json"));
        try
        {
            using var http = new HttpClient(new StubHttpMessageHandler(_ => ModelsResponse("m1")));
            var catalog = new DynamicModelCatalog(http, cacheDir, NullLogger<DynamicModelCatalog>.Instance);

            Result<IReadOnlyList<ModelInfo>> result = await catalog.GetModelsAsync(Config("../" + escapedName));

            await Assert.That(result).IsSuccessful();
            await Assert.That(File.Exists(escapedPath)).IsFalse()
                .Because("a provider id containing path separators must not escape the cache directory");
            string[] files = Directory.GetFiles(cacheDir);
            await Assert.That(files.Length).IsEqualTo(1);
            await Assert.That(Path.GetFullPath(Path.GetDirectoryName(files[0])!))
                .IsEqualTo(Path.GetFullPath(cacheDir));
        }
        finally
        {
            if (Directory.Exists(cacheDir)) Directory.Delete(cacheDir, true);
        }
    }

    [Test]
    public async Task GetModelsAsync_FetchDiesMidBody_LeavesPreviousCacheIntact()
    {
        string cacheDir = Path.Combine(Path.GetTempPath(), $"harbor-catalog-{Guid.NewGuid():N}");
        int calls = 0;
        var handler = new StubHttpMessageHandler(_ =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                return ModelsResponse("m1");
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(new PartialThenThrowStream(Encoding.UTF8.GetBytes("""{"data":[{"id":"torn""")))
            };
        });

        try
        {
            using var http = new HttpClient(handler);
            var catalog = new DynamicModelCatalog(http, cacheDir, NullLogger<DynamicModelCatalog>.Instance);
            ProviderConfig config = Config("atomic", refreshHours: 0);

            Result<IReadOnlyList<ModelInfo>> first = await catalog.GetModelsAsync(config);
            await Assert.That(first).IsSuccessful();
            await Assert.That(first.Value[0].Id).IsEqualTo("m1");

            string cacheFile = Path.Combine(cacheDir, "atomic.json");
            string before = await File.ReadAllTextAsync(cacheFile);

            Result<IReadOnlyList<ModelInfo>> second = await catalog.GetModelsAsync(config);

            await Assert.That(second).IsSuccessful();
            await Assert.That(second.Value[0].Id).IsEqualTo("m1");
            await Assert.That(await File.ReadAllTextAsync(cacheFile)).IsEqualTo(before)
                .Because("a mid-write fetch failure must leave the previous cache file intact");
            await Assert.That(Directory.GetFiles(cacheDir, "*.tmp")).IsEmpty();

            // The stale cache fallback still parses from the same file and is
            // still governed by the injected clock seam.
            await Assert.That(calls).IsEqualTo(2);
        }
        finally
        {
            if (Directory.Exists(cacheDir)) Directory.Delete(cacheDir, true);
        }
    }

    [Test]
    public async Task GetModelsAsync_ConcurrentCalls_CoalesceIntoSingleFetch()
    {
        string cacheDir = Path.Combine(Path.GetTempPath(), $"harbor-catalog-{Guid.NewGuid():N}");
        var handler = new GatedHandler(ModelsResponse("m1"));
        using var http = new HttpClient(handler);
        var catalog = new DynamicModelCatalog(http, cacheDir, NullLogger<DynamicModelCatalog>.Instance);
        ProviderConfig config = Config("singleflight");

        Task<Result<IReadOnlyList<ModelInfo>>>[] tasks =
            [.. Enumerable.Range(0, 8).Select(_ => catalog.GetModelsAsync(config))];

        await handler.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(100);
        handler.Release();
        Result<IReadOnlyList<ModelInfo>>[] results = await Task.WhenAll(tasks);

        await Assert.That(handler.Calls).IsEqualTo(1)
            .Because("concurrent fetches for one provider must coalesce onto one in-flight request");
        foreach (Result<IReadOnlyList<ModelInfo>> result in results)
        {
            await Assert.That(result).IsSuccessful();
            await Assert.That(result.Value[0].Id).IsEqualTo("m1");
        }
    }

    [Test]
    [Timeout(30_000)]
    public async Task GetModelsAsync_OversizedResponse_FailsAtByteCap()
    {
        string cacheDir = Path.Combine(Path.GetTempPath(), $"harbor-catalog-{Guid.NewGuid():N}");
        var stream = new EndlessStream();
        try
        {
            using var http = new HttpClient(new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(stream)
            }));
            var catalog = new DynamicModelCatalog(http, cacheDir, NullLogger<DynamicModelCatalog>.Instance);

            Result<IReadOnlyList<ModelInfo>> result = await catalog.GetModelsAsync(Config("huge", refreshHours: 0));

            await Assert.That(result).IsFailed();
            await Assert.That(stream.BytesRead).IsLessThan(16 * 1024 * 1024)
                .Because("the response must stop at the byte cap instead of being read unbounded");
        }
        finally
        {
            if (Directory.Exists(cacheDir)) Directory.Delete(cacheDir, true);
        }
    }

    private sealed class GatedHandler(HttpResponseMessage response) : HttpMessageHandler
    {
        private readonly TaskCompletionSource<bool> _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<bool> _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _calls;

        public TaskCompletionSource<bool> Entered => _entered;

        public int Calls => Volatile.Read(ref _calls);

        public void Release() => _release.TrySetResult(true);

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
            _entered.TrySetResult(true);
            await _release.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            return response;
        }
    }

    private sealed class PartialThenThrowStream(byte[] prefix) : Stream
    {
        private int _offset;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_offset >= prefix.Length)
            {
                throw new IOException("connection reset mid-body");
            }

            int count = Math.Min(buffer.Length, prefix.Length - _offset);
            prefix.AsSpan(_offset, count).CopyTo(buffer.Span);
            _offset += count;
            return ValueTask.FromResult(count);
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_offset >= prefix.Length)
            {
                throw new IOException("connection reset mid-body");
            }

            int n = Math.Min(count, prefix.Length - _offset);
            prefix.AsSpan(_offset, n).CopyTo(buffer.AsSpan(offset, n));
            _offset += n;
            return n;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class EndlessStream : Stream
    {
        private long _bytesRead;

        public long BytesRead => Volatile.Read(ref _bytesRead);

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            buffer.Span.Fill((byte)'x');
            Interlocked.Add(ref _bytesRead, buffer.Length);
            return ValueTask.FromResult(buffer.Length);
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            buffer.AsSpan(offset, count).Fill((byte)'x');
            Interlocked.Add(ref _bytesRead, count);
            return count;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
