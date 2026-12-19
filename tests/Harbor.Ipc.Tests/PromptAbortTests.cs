using CSharpFunctionalExtensions;
using Harbor.Abstractions.Agents;
using Harbor.Ipc.Protocol;
using Harbor.Ipc.Server;
using Harbor.Ipc.Transport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Harbor.Ipc.Tests;

/// <summary>
///     Abort-in-flight prompt semantics over a real IPC socket: the prompt
///     completion must still be written under the connection token after the
///     run token is cancelled, so the awaiting client receives the echoed
///     error response instead of hanging.
/// </summary>
[NotInParallel("ipc")]
public class PromptAbortTests
{
    [Test]
    [Timeout(60_000)]
    public async Task Abort_DuringPrompt_CompletesPromptWithEchoedError(CancellationToken cancellationToken)
    {
        var sp = TestHost.Build();
        var stub = (StubAgent)sp.GetRequiredService<IAgent>();
        var promptStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        stub.PromptBehavior = async ct =>
        {
            promptStarted.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct).ConfigureAwait(false);
            return Result.Success();
        };

        string pipe = TestHost.UniquePipeName("harbor-ipc-abort");
        await using var server = new HarborIpcServer(sp, pipe, sp.GetService<ILoggerFactory>());
        await server.StartAsync(cancellationToken);
        try
        {
            var lf = sp.GetRequiredService<ILoggerFactory>();
            var transport = new ClientPipeTransport(pipe, lf.CreateLogger<ClientPipeTransport>());
            var client = new MessagePackRpcClient(transport, lf.CreateLogger<MessagePackRpcClient>());
            try
            {
                await client.ConnectAsync(cancellationToken);

                var promptRequest = new SendPromptRequest("long-running prompt");
                Task<HarborResponse> promptTask = client.SendAsync(promptRequest, cancellationToken);
                await promptStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);

                HarborResponse abortResponse = await client
                    .SendAsync(new AbortAgentRequest(), cancellationToken)
                    .WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);
                await Assert.That(abortResponse).IsTypeOf<OkResponse>();

                HarborResponse response = await promptTask.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);
                await Assert.That(response).IsTypeOf<ErrorResponse>();
                await Assert.That(response.RequestId).IsEqualTo(promptRequest.RequestId);
            }
            finally
            {
                await client.DisposeAsync();
                await transport.DisposeAsync();
            }
        }
        finally
        {
            await server.StopAsync();
        }
    }
}
