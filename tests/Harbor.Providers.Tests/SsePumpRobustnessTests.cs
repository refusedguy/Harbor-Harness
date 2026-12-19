extern alias CompatWire;

using System.Net;
using System.Text;
using System.Threading.Channels;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Providers;
using Harbor.Providers.OpenAI;
using Harbor.TestKit;
using Microsoft.Extensions.Logging.Abstractions;
using TUnit.Assertions;
using CompatSsePump = CompatWire::Harbor.Providers.Internal.SsePump;

namespace Harbor.Providers.Tests;

/// <summary>
///     HC-15: the shared pump bounds untrusted upstream reads (error body and
///     one line) and disposes the request it was handed exactly once the
///     send/headers phase is over.
/// </summary>
public class SsePumpRobustnessTests
{
    private static OpenAILlmClient CreateClient(HttpMessageHandler handler) =>
        new(
            new HttpClient(handler),
            new OpenAIConfig(),
            new TestAuthResolver(),
            NullLogger<OpenAILlmClient>.Instance);

    [Test]
    [Timeout(30_000)]
    public async Task NonSuccess_OversizedErrorBody_IsReadBoundedAndReportedOnce()
    {
        var stream = new EndlessBytesStream((byte)'x');
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = new StreamContent(stream)
        });

        var events = await StreamCollector.CollectAsync(CreateClient(handler).StreamAsync(
            new LlmRequest("gpt-4o", [LlmUserMessage.Text("hello")], "", [])));

        ErrorEvent error = events.OfType<ErrorEvent>().Single();
        await Assert.That(error.StatusCode).IsEqualTo(400);
        await Assert.That(error.Message.Length).IsLessThan(2_000);
        await Assert.That(error.Exception).IsNotNull();
        await Assert.That(error.Exception!.Length).IsLessThan(1_000_000);
        await Assert.That(stream.BytesRead).IsLessThan(1_000_000)
            .Because("the error-body read must stop at the cap instead of buffering the whole page");
        await Assert.That(events.Count(e => e is FinishEvent)).IsEqualTo(0);
    }

    [Test]
    [Timeout(30_000)]
    public async Task EndlessLine_PastCap_EmitsOneTerminalErrorAndNoFinish()
    {
        var stream = new EndlessBytesStream((byte)'a');
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(stream)
        });

        var events = await StreamCollector.CollectAsync(CreateClient(handler).StreamAsync(
            new LlmRequest("gpt-4o", [LlmUserMessage.Text("hello")], "", [])));

        await Assert.That(events.Count(e => e is ErrorEvent)).IsEqualTo(1);
        await Assert.That(events.OfType<ErrorEvent>().Single().Message).Contains("line cap");
        await Assert.That(events.Count(e => e is FinishEvent)).IsEqualTo(0)
            .Because("an over-cap line is a terminal stream failure, not a graceful end");
    }

    [Test]
    public async Task Request_IsDisposedAfterSendAndHeadersPhase()
    {
        var content = new TrackingContent();
        var request = new HttpRequestMessage(HttpMethod.Post, "http://stub") { Content = content };
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("data: [DONE]\n\n", Encoding.UTF8, "text/event-stream")
        });
        using var http = new HttpClient(handler);
        Channel<LlmEvent> channel = Channel.CreateUnbounded<LlmEvent>();

        await CompatSsePump.RunSseAsync(
            channel.Writer,
            http,
            request,
            static (_, _) => Task.CompletedTask,
            "API",
            NullLogger.Instance,
            CancellationToken.None);

        await Assert.That(content.Disposed).IsTrue()
            .Because("the pump owns disposing the request after the send/headers phase");
    }

    private sealed class EndlessBytesStream(byte fill) : Stream
    {
        public long BytesRead { get; private set; }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            buffer.Span.Fill(fill);
            BytesRead += buffer.Length;
            return ValueTask.FromResult(buffer.Length);
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            buffer.AsSpan(offset, count).Fill(fill);
            BytesRead += count;
            return count;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class TrackingContent() : ByteArrayContent(Array.Empty<byte>())
    {
        public bool Disposed { get; private set; }

        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }
}
