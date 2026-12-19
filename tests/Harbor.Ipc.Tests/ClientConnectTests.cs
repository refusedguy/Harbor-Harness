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
                HarborRequest? request = await WireCodec.ReadRequestAsync(stream, cancellationToken);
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
