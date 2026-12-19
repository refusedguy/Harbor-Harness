using Harbor.Ipc.Server;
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
        string pipe = TestHost.UniquePipeName("harbor-ipc-restart");
        var lf = sp.GetService<ILoggerFactory>();

        await using var holder = new HarborIpcServer(sp, pipe, lf);
        await holder.StartAsync();

        var contender = new HarborIpcServer(sp, pipe, lf);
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

            await holder.StopAsync();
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
