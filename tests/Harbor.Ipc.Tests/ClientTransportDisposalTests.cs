using System.Net;
using System.Net.Sockets;
using System.Reflection;
using Harbor.Ipc.Client;
using Harbor.Ipc.Server;
using Harbor.Ipc.Transport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Harbor.Ipc.Tests;

/// <summary>
///     Client transport resource ownership: failed pipe connects dispose their
///     candidate socket, and reconnecting over a broken stream disposes the
///     replaced stream before installing the new one.
/// </summary>
[NotInParallel("ipc")]
public class ClientTransportDisposalTests
{
    [Test]
    [Timeout(30_000)]
    public async Task PipeTransport_FailedConnect_DoesNotLeakFileDescriptors()
    {
        if (OperatingSystem.IsWindows() || !Directory.Exists("/proc/self/fd"))
            return;

        string pipe = TestHost.UniquePipeName("harbor-ipc-fd-leak");
        int before = Directory.GetFiles("/proc/self/fd").Length;
        for (int i = 0; i < 64; i++)
        {
            var transport = new ClientPipeTransport(pipe, NullLogger.Instance);
            try
            {
                await transport.ConnectAsync();
            }
            catch (Exception)
            {
                // Expected: no listener on this unique endpoint.
            }
            await transport.DisposeAsync();
        }

        int after = Directory.GetFiles("/proc/self/fd").Length;
        await Assert.That(after).IsLessThanOrEqualTo(before + 4);
    }

    [Test]
    [Timeout(30_000)]
    public async Task PipeTransport_ReconnectOverBrokenStream_DisposesReplacedStream(CancellationToken cancellationToken)
    {
        var sp = TestHost.Build();
        string pipe = TestHost.UniquePipeName("harbor-ipc-reconnect-stream");
        await using var server = new HarborIpcServer(sp, pipe, sp.GetService<ILoggerFactory>());
        await server.StartAsync(cancellationToken);
        try
        {
            var transport = new ClientPipeTransport(pipe, NullLogger.Instance);
            var broken = new BrokenTrackingStream();
            SetPrivateStream(transport, broken);

            Stream stream = await transport.ConnectAsync(cancellationToken);
            try
            {
                await Assert.That(ReferenceEquals(stream, broken)).IsFalse();
                await Assert.That(broken.DisposeCount).IsEqualTo(1);
            }
            finally
            {
                await stream.DisposeAsync();
                await transport.DisposeAsync();
            }
        }
        finally
        {
            await server.StopAsync();
        }
    }

    [Test]
    [Timeout(30_000)]
    public async Task TcpTransport_ReconnectOverBrokenStream_DisposesReplacedStream(CancellationToken cancellationToken)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        Task<TcpClient> acceptTask = listener.AcceptTcpClientAsync(cancellationToken).AsTask();
        try
        {
            var transport = new TcpClientTransport("127.0.0.1", port, NullLogger.Instance);
            var broken = new BrokenTrackingStream();
            SetPrivateStream(transport, broken);

            Stream stream = await transport.ConnectAsync(cancellationToken);
            using TcpClient accepted = await acceptTask.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);
            try
            {
                await Assert.That(ReferenceEquals(stream, broken)).IsFalse();
                await Assert.That(broken.DisposeCount).IsEqualTo(1);
            }
            finally
            {
                await stream.DisposeAsync();
                await transport.DisposeAsync();
            }
        }
        finally
        {
            listener.Stop();
        }
    }

    private static void SetPrivateStream(object transport, Stream stream)
    {
        FieldInfo field = transport.GetType()
            .GetField("_stream", BindingFlags.Instance | BindingFlags.NonPublic)!;
        field.SetValue(transport, stream);
    }

    private sealed class BrokenTrackingStream : Stream
    {
        private int _disposeCount;

        public int DisposeCount => Volatile.Read(ref _disposeCount);
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => 0;
        public override long Position { get => 0; set { } }

        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            Interlocked.Increment(ref _disposeCount);
            base.Dispose(disposing);
        }
    }
}
