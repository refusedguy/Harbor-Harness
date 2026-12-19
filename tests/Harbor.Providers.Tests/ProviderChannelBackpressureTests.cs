extern alias CompatWire;

using System.Net;
using System.Text;
using System.Threading.Channels;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Providers;
using Harbor.Providers.Anthropic;
using Harbor.Providers.Internal;
using Harbor.Providers.Ollama;
using Harbor.Providers.OpenAI;
using Harbor.TestKit;
using Microsoft.Extensions.Logging.Abstractions;
using TUnit.Assertions;
using CompatSsePump = CompatWire::Harbor.Providers.Internal.SsePump;

namespace Harbor.Providers.Tests;

/// <summary>
///     HC-16: the native clients use the same bounded-64 Wait channel as the
///     generic adapter, so an abandoned enumeration parks the pump instead of
///     buffering the whole remaining response; cancellation still emits no
///     terminal event.
/// </summary>
public class ProviderChannelBackpressureTests
{
    private delegate IAsyncEnumerable<LlmEvent> StreamFactory(HttpMessageHandler handler, CancellationToken ct);

    [Test]
    [Timeout(30_000)]
    public async Task NativeClients_AbandonedEnumeration_ParksInsteadOfDrainingWholeBody()
    {
        await AssertAbandonedStreamParksAsync(BuildOpenAiBody(4000), StreamOpenAi);
        await AssertAbandonedStreamParksAsync(BuildAnthropicBody(4000), StreamAnthropic);
        await AssertAbandonedStreamParksAsync(BuildOllamaBody(4000), StreamOllama);
    }

    [Test]
    [Timeout(30_000)]
    public async Task CancelledStream_EmitsNoFinishOrErrorEvent()
    {
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(
                "data: one\n\ndata: two\n\ndata: three\n\n",
                Encoding.UTF8,
                "text/event-stream")
        });
        using var http = new HttpClient(handler);
        var request = new HttpRequestMessage(HttpMethod.Post, "http://stub");
        using var cts = new CancellationTokenSource();
        Channel<LlmEvent> channel = Channel.CreateBounded<LlmEvent>(new BoundedChannelOptions(64)
        {
            SingleReader = true,
            SingleWriter = true,
            FullMode = BoundedChannelFullMode.Wait
        });

        int calls = 0;
        await CompatSsePump.RunSseAsync(
            channel.Writer,
            http,
            request,
            async (data, token) =>
            {
                calls++;
                await channel.Writer.WriteAsync(new TextDeltaEvent("0", data), token).ConfigureAwait(false);
                if (calls == 1)
                {
                    cts.Cancel();
                }
            },
            "API",
            NullLogger.Instance,
            cts.Token);
        channel.Writer.TryComplete();

        var events = new List<LlmEvent>();
        while (await channel.Reader.WaitToReadAsync().ConfigureAwait(false))
        {
            while (channel.Reader.TryRead(out LlmEvent evt))
            {
                events.Add(evt);
            }
        }

        await Assert.That(events.Count(e => e is TextDeltaEvent)).IsGreaterThanOrEqualTo(1);
        await Assert.That(events.Count(e => e is FinishEvent)).IsEqualTo(0);
        await Assert.That(events.Count(e => e is ErrorEvent)).IsEqualTo(0);
    }

    private static async Task AssertAbandonedStreamParksAsync(byte[] body, StreamFactory streamFactory)
    {
        var source = new CountingStream(body);
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(source)
        });
        using var cts = new CancellationTokenSource();
        try
        {
            await using (var enumerator = streamFactory(handler, cts.Token).GetAsyncEnumerator(cts.Token))
            {
                await Assert.That(await enumerator.MoveNextAsync()).IsTrue();
                await Task.Delay(300);
                await Assert.That(source.BytesRead).IsLessThan(body.Length / 4)
                    .Because("the bounded-64 channel must park the pump instead of buffering the rest of the stream");
            }
        }
        finally
        {
            cts.Cancel();
            await Task.Delay(50);
        }
    }

    private static IAsyncEnumerable<LlmEvent> StreamOpenAi(HttpMessageHandler handler, CancellationToken ct)
    {
        var client = new OpenAILlmClient(
            new HttpClient(handler),
            new OpenAIConfig(),
            new TestAuthResolver(),
            NullLogger<OpenAILlmClient>.Instance);
        return client.StreamAsync(Request("gpt-4o"), ct);
    }

    private static IAsyncEnumerable<LlmEvent> StreamAnthropic(HttpMessageHandler handler, CancellationToken ct)
    {
        var client = new AnthropicLlmClient(
            new HttpClient(handler),
            new AnthropicConfig(),
            new TestAuthResolver(),
            new ConfiguredModelCatalog(Array.Empty<ModelInfo>()),
            NullLogger<AnthropicLlmClient>.Instance);
        return client.StreamAsync(Request("claude-x"), ct);
    }

    private static IAsyncEnumerable<LlmEvent> StreamOllama(HttpMessageHandler handler, CancellationToken ct)
    {
        var client = new OllamaLlmClient(
            new HttpClient(handler),
            new OllamaConfig(),
            NullLogger<OllamaLlmClient>.Instance);
        return client.StreamAsync(Request("llama3"), ct);
    }

    private static LlmRequest Request(string model) =>
        new(model, [LlmUserMessage.Text("hello")], "", []);

    private static byte[] BuildOpenAiBody(int lines)
    {
        const string line = "data: {\"choices\":[{\"delta\":{\"content\":\"x\"}}]}\n\n";
        return Encoding.UTF8.GetBytes(Repeat(line, lines));
    }

    private static byte[] BuildAnthropicBody(int lines)
    {
        const string line = "data: {\"type\":\"content_block_delta\",\"index\":0,\"delta\":{\"type\":\"text_delta\",\"text\":\"x\"}}\n\n";
        return Encoding.UTF8.GetBytes(Repeat(line, lines));
    }

    private static byte[] BuildOllamaBody(int lines)
    {
        const string line = "{\"message\":{\"content\":\"x\"},\"done\":false}\n";
        return Encoding.UTF8.GetBytes(Repeat(line, lines));
    }

    private static string Repeat(string line, int count)
    {
        var builder = new StringBuilder(line.Length * count);
        for (int i = 0; i < count; i++)
        {
            builder.Append(line);
        }

        return builder.ToString();
    }

    private sealed class CountingStream(byte[] body) : Stream
    {
        private int _position;

        public int BytesRead => Volatile.Read(ref _position);

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => body.Length;
        public override long Position { get => _position; set => throw new NotSupportedException(); }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int remaining = body.Length - Volatile.Read(ref _position);
            if (remaining <= 0)
            {
                return ValueTask.FromResult(0);
            }

            int chunk = Math.Min(Math.Min(buffer.Length, remaining), 256);
            body.AsSpan(_position, chunk).CopyTo(buffer.Span);
            Interlocked.Add(ref _position, chunk);
            return ValueTask.FromResult(chunk);
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            int remaining = body.Length - Volatile.Read(ref _position);
            if (remaining <= 0)
            {
                return 0;
            }

            int chunk = Math.Min(Math.Min(count, remaining), 256);
            body.AsSpan(_position, chunk).CopyTo(buffer.AsSpan(offset, chunk));
            Interlocked.Add(ref _position, chunk);
            return chunk;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
