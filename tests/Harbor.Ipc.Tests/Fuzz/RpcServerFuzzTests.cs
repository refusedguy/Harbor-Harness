using System.IO.Pipelines;
using System.Net.Sockets;
using Harbor.Ipc.Client;
using Harbor.Ipc.Protocol;
using Harbor.Ipc.Server;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Harbor.Ipc.Tests.Fuzz;

/// <summary>
///     Server-level fuzz: blast garbage frames (zero-length keep-alives and undecodable
///     payloads — the two classes the committed policy skips) at a real
///     <see cref="MessagePackRpcServer" /> connection, then prove the same connection is
///     still usable for a valid request/response round-trip and that a fresh client can
///     connect afterwards (server accept loop survived).
/// </summary>
public class RpcServerFuzzTests
{
    [Test]
    [Timeout(60_000)]
    public async Task GarbageFrames_SkippedByServer_ConnectionAndServerStayAlive(CancellationToken cancellationToken)
    {
        // Real-server fuzz is disabled by default: named-pipe tests deadlock under
        // TUnit parallel scheduling on Linux, and the project is excluded from the
        // solution for that reason (see Harbor.slnx comment). One env var keeps
        // the coverage reachable without destabilizing default runs.
        Skip.Unless(
            Environment.GetEnvironmentVariable("HARBOR_IPC_FUZZ") == "1",
            "Real-server fuzz disabled by default (named-pipe tests deadlock under TUnit "
            + "parallel scheduling on Linux; project excluded from solution). "
            + "Set HARBOR_IPC_FUZZ=1 to enable.");

        var sp = TestHost.Build();
        string pipe = TestHost.UniquePipeName("harbor-ipc-fuzz");
        await using var server = new HarborIpcServer(sp, pipe, sp.GetService<ILoggerFactory>());
        await server.StartAsync();

        // 1. Raw adversarial connection.
        await using (Stream raw = await ConnectRawAsync(pipe, cancellationToken))
        {
            byte[] garbagePayload = [0xC1, 0xDE, 0xAD, 0xBE, 0xEF]; // never-valid msgpack start
            for (int i = 0; i < 3; i++)
                await raw.WriteAsync(new byte[4], cancellationToken);          // zero-length frame

            for (int i = 0; i < 3; i++)
            {
                await raw.WriteAsync(ResilientFrameReaderProbe.LengthHeader((uint)garbagePayload.Length), cancellationToken);
                await raw.WriteAsync(garbagePayload, cancellationToken);       // undecodable frame
            }

            // 2. Same connection must still complete a valid request/response round-trip.
            var request = new ListToolsRequest();
            await WireCodec.WriteRequestAsync(raw, request, cancellationToken);
            PipeReader reader = PipeReader.Create(raw, new StreamPipeReaderOptions(leaveOpen: true));
            HarborResponse? response;
            try
            {
                response = await WireCodec.ReadResponseAsync(reader, cancellationToken)
                    .WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
            }
            finally
            {
                await reader.CompleteAsync();
            }

            var ok = response as OkResponse;
            await Assert.That(ok).IsNotNull();
            await Assert.That(ok!.RequestId).IsEqualTo(request.RequestId);

            // 3. Abrupt mid-frame disconnect must not poison the server.
            await raw.WriteAsync(ResilientFrameReaderProbe.LengthHeader(1000), cancellationToken);
        }

        // 4. A fresh well-behaved client proves the server/accept loop stayed alive.
        await using var client = new IpcHarborClient(
            pipe, sp.GetRequiredService<ILoggerFactory>().CreateLogger<IpcHarborClient>());
        await client.ConnectAsync();

        var create = await client.CreateSessionAsync("/tmp/fuzz", "code", "ollama", "qwen2.5-coder:7b")
            .WaitAsync(TimeSpan.FromSeconds(15), cancellationToken);
        await Assert.That(create.IsSuccess).IsTrue();

        await server.StopAsync();
    }

    /// <summary>Open a raw transport stream to the server endpoint (pipe name or .sock path).</summary>
    private static async Task<Stream> ConnectRawAsync(string pipeName, CancellationToken ct)
    {
        if (OperatingSystem.IsWindows())
        {
            var pipe = new System.IO.Pipes.NamedPipeClientStream(
                ".", pipeName, System.IO.Pipes.PipeDirection.InOut,
                System.IO.Pipes.PipeOptions.Asynchronous);
            await pipe.ConnectAsync(5000, ct);
            return pipe;
        }

        string socketPath = Path.Combine(Path.GetTempPath(), pipeName + ".sock");
        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        await socket.ConnectAsync(new UnixDomainSocketEndPoint(socketPath), ct)
            .AsTask().WaitAsync(TimeSpan.FromSeconds(5), ct);
        return new NetworkStream(socket, ownsSocket: true);
    }
}
