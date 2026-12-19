using System.IO.Pipelines;
using System.Net;
using System.Net.Sockets;
using Harbor.Ipc.Client;
using Harbor.Ipc.Protocol;
using Microsoft.Extensions.Logging.Abstractions;

namespace Harbor.Ipc.Tests;

/// <summary>
///     Client connect/refused-handshake semantics: IsConnected only after a
///     successful ConnectResponse, and a failed handshake resets state so a
///     retry can dial again.
/// </summary>
[NotInParallel("ipc")]
public class ClientConnectTests
{
    [Test]
    [Timeout(30_000)]
    public async Task SubscribeRejected_ThrowsInsteadOfSilentlyEnding(CancellationToken cancellationToken)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        Task serveTask = Task.Run(async () =>
        {
            using TcpClient accepted = await listener.AcceptTcpClientAsync(cancellationToken);
            await using NetworkStream stream = accepted.GetStream();
            PipeReader reader = PipeReader.Create(stream, new StreamPipeReaderOptions(leaveOpen: true));
            try
            {
                while (!cancellationToken.IsCancellationRequested)
                {
                    HarborRequest? request;
                    try
                    {
                        request = await WireCodec.ReadRequestAsync(reader, cancellationToken);
                    }
                    catch (Exception)
                    {
                        return;
                    }

                    if (request is null) return;
                    HarborResponse response = request is SubscribeToEventsRequest
                        ? new ErrorResponse { RequestId = request.RequestId, Message = "SUBSCRIBE_REFUSED" }
                        : new OkResponse { RequestId = request.RequestId };
                    await WireCodec.WriteResponseAsync(stream, response, cancellationToken);
                }
            }
            finally
            {
                await reader.CompleteAsync();
            }
        }, cancellationToken);

        try
        {
            await using var client = new IpcHarborClient(
                "127.0.0.1", port, NullLogger<IpcHarborClient>.Instance, psk: null);
            await client.ConnectAsync(cancellationToken);

            Exception? failure = null;
            try
            {
                await foreach (var _ in client.SubscribeToEventsAsync(cancellationToken))
                {
                    // Rejected: no event should be yielded.
                }
            }
            catch (InvalidOperationException ex)
            {
                failure = ex;
            }

            await Assert.That(failure).IsNotNull();
            await Assert.That(failure!.Message).Contains("SUBSCRIBE_REFUSED");
        }
        finally
        {
            listener.Stop();
            try { await serveTask.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken); }
            catch (Exception) { /* listener stop ends the accept loop on failure */ }
        }
    }

    [Test]
    [Timeout(30_000)]
    public async Task RefusedHandshake_LeavesNotConnected_AndRetryReconnects(CancellationToken cancellationToken)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var releaseSecond = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        Task serveTask = Task.Run(async () =>
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                using TcpClient accepted = await listener.AcceptTcpClientAsync(cancellationToken);
                using NetworkStream stream = accepted.GetStream();
                PipeReader reader = PipeReader.Create(stream, new StreamPipeReaderOptions(leaveOpen: true));
                HarborRequest? request;
                try
                {
                    request = await WireCodec.ReadRequestAsync(reader, cancellationToken);
                }
                finally
                {
                    await reader.CompleteAsync();
                }

                HarborResponse response = attempt == 0
                    ? new ErrorResponse { RequestId = request!.RequestId, Message = "HANDSHAKE_REFUSED" }
                    : new OkResponse { RequestId = request!.RequestId };
                await WireCodec.WriteResponseAsync(stream, response, cancellationToken);
                if (attempt == 1)
                {
                    await releaseSecond.Task.WaitAsync(cancellationToken);
                }
            }
        }, cancellationToken);

        await using var client = new IpcHarborClient(
            "127.0.0.1", port, NullLogger<IpcHarborClient>.Instance, psk: null);
        try
        {
            Exception? failure = null;
            try
            {
                await client.ConnectAsync(cancellationToken);
            }
            catch (Exception ex)
            {
                failure = ex;
            }

            await Assert.That(failure).IsTypeOf<IOException>();
            await Assert.That(failure!.Message).Contains("HANDSHAKE_REFUSED");
            await Assert.That(client.IsConnected).IsFalse();

            await client.ConnectAsync(cancellationToken);
            await Assert.That(client.IsConnected).IsTrue();
        }
        finally
        {
            releaseSecond.TrySetResult();
            await serveTask.WaitAsync(TimeSpan.FromSeconds(5));
            listener.Stop();
        }
    }
}
