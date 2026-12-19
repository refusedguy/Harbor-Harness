using Harbor.Ipc.Server;
using Harbor.Ipc.Transport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Harbor.Ipc.Tests;

/// <summary>
///     Server lifecycle: a failed bind must reset running state so the same
///     instance can retry, while a completed start/stop is single-use.
/// </summary>
[NotInParallel("ipc")]
public class ServerLifecycleTests
{
    [Test]
    [Timeout(30_000)]
    public async Task FailedBind_ResetsRunning_AndSameInstanceCanRestart()
    {
        var sp = TestHost.Build();
        var lf = sp.GetRequiredService<ILoggerFactory>();
        string pipe = TestHost.UniquePipeName("harbor-ipc-restart");

        if (OperatingSystem.IsWindows())
        {
            // Windows named pipes allow several server instances for one name
            // (the transport asks for four) and the pipe accept loop starts
            // after BindAsync returns, so a second pipe listener does not fail
            // at StartAsync on Windows. Exercise the same failed-bind reset and
            // restart with the TCP transport's synchronous exclusive bind.
            var holderTransport = new TcpServerTransport(
                "127.0.0.1",
                0,
                lf.CreateLogger<TcpServerTransport>());
            await using var holder = new HarborIpcServer(sp, holderTransport, lf);
            await holder.StartAsync();
            int port = holderTransport.BoundPort!.Value;

            var contender = new HarborIpcServer(
                sp,
                new TcpServerTransport("127.0.0.1", port, lf.CreateLogger<TcpServerTransport>()),
                lf);
            await AssertFailedBindResetsRunningAndCanRestart(contender, () => holder.StopAsync());
            return;
        }

        await using var pipeHolder = new HarborIpcServer(sp, pipe, lf);
        await pipeHolder.StartAsync();

        var pipeContender = new HarborIpcServer(sp, pipe, lf);
        await AssertFailedBindResetsRunningAndCanRestart(pipeContender, () => pipeHolder.StopAsync());
    }

    private static async Task AssertFailedBindResetsRunningAndCanRestart(
        HarborIpcServer contender,
        Func<Task> releaseEndpoint)
    {
        try
        {
            Exception? failure = null;
            try
            {
                await contender.StartAsync();
            }
            catch (Exception ex)
            {
                failure = ex;
            }

            await Assert.That(failure).IsNotNull();
            await Assert.That(contender.IsRunning).IsFalse();

            await releaseEndpoint();
            await contender.StartAsync();
            await Assert.That(contender.IsRunning).IsTrue();
        }
        finally
        {
            await contender.StopAsync();
            await contender.DisposeAsync();
        }
    }

    [Test]
    [Timeout(30_000)]
    public async Task Restart_AfterSuccessfulStop_IsRejectedAsSingleUse()
    {
        var sp = TestHost.Build();
        string pipe = TestHost.UniquePipeName("harbor-ipc-single-use");
        var server = new HarborIpcServer(sp, pipe, sp.GetService<ILoggerFactory>());
        await server.StartAsync();
        await server.StopAsync();

        Exception? failure = null;
        try
        {
            await server.StartAsync();
        }
        catch (Exception ex)
        {
            failure = ex;
        }

        await Assert.That(failure).IsTypeOf<InvalidOperationException>();
        await Assert.That(server.IsRunning).IsFalse();
        await server.DisposeAsync();
    }
}
