using System.Runtime.InteropServices;
using Harbor.Abstractions.Env;
using Harbor.Abstractions.Filesystem;
using Harbor.App.Cli.Hosting;
using Harbor.Ipc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Harbor.App.Cli.Commands;

/// <summary>
///     Headless daemon mode (<c>harbor --headless</c>, also used by
///     <c>harbor daemon start</c>): run the full agent host (EventBus,
///     tools, providers, storage) plus the IPC server — no UI, no REPL,
///     no console interaction — and block until SIGINT/SIGTERM. Remote
///     clients connect over IPC; the spawning parent typically redirects
///     stdin/stdout. Extracted from <c>Program</c> (#176), 1:1 behavior.
/// </summary>
internal static class HeadlessVerb
{
    internal static async Task<int> RunAsync(ILogger logger, string[] args)
    {
        HeadlessVerbLog.StartingHeadless(logger);

        // A headless host without a transport serves nobody: default to
        // ipc-server unless the operator pinned another mode explicitly.
        if (string.IsNullOrEmpty(HarborEnv.Get(HarborEnv.Mode)))
        {
            Environment.SetEnvironmentVariable(HarborEnv.Mode, "ipc-server");
        }

        using var host = HostBuilder.Build(args);
        var server = host.Services.GetService<IHarborServer>();
        if (server is null)
        {
            HeadlessVerbLog.HeadlessRequiresIpcServer(logger, HarborEnv.Get(HarborEnv.Mode));
            Console.Error.WriteLine("daemon: IPC server unavailable — cannot run headless.");
            return 1;
        }

        await CliInfrastructure.StartIpcAsync(host.Services, logger).ConfigureAwait(false);
        string harborHome = HarborPaths.GetHarborHome();
        _ = DaemonPidFile.TryWrite(harborHome);
        // #2676 item 133: an operator running several daemons needs to see which
        // one this is. The id is set by --runner-id in Program.Main; without the
        // flag the line is byte-identical to before.
        string? runnerId = Environment.GetEnvironmentVariable(RunnerArgs.RunnerIdVariable);
        Console.WriteLine($"harbor daemon listening on '{server.Endpoint}'" +
            (string.IsNullOrEmpty(runnerId) ? string.Empty : $" runner='{runnerId}'"));
        CliInfrastructure.PrintPairingBlock(host.Services, logger);
        HeadlessVerbLog.DaemonReady(logger, server.Endpoint);
        StartupProbe.ReportOnce();

        using var shutdownCts = new CancellationTokenSource();

        // Ctrl+C (SIGINT): cancel the wait but stay alive long enough for the
        // graceful IPC stop + host dispose below.
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            shutdownCts.Cancel();
        };

        // SIGTERM (`kill`, `harbor daemon stop`). Registration is best-effort:
        // without it the process still exits on SIGTERM, just ungracefully.
        try
        {
            using PosixSignalRegistration sigterm = PosixSignalRegistration.Create(
                PosixSignal.SIGTERM, context =>
                {
                    // Prevent the runtime's default SIGTERM termination so the
                    // graceful IPC stop and host dispose below actually run.
                    context.Cancel = true;
                    shutdownCts.Cancel();
                });
            await WaitForShutdownAsync(shutdownCts.Token).ConfigureAwait(false);
        }
        catch (PlatformNotSupportedException ex)
        {
            HeadlessVerbLog.PosixSignalUnavailable(logger, ex);
            await WaitForShutdownAsync(shutdownCts.Token).ConfigureAwait(false);
        }

        HeadlessVerbLog.ShutdownRequested(logger);
        try
        {
            await CliInfrastructure.StopIpcAsync(host.Services, logger).ConfigureAwait(false);
        }
        finally
        {
            DaemonPidFile.TryDeleteOwned(harborHome);
        }
        return 0;
    }

    /// <summary>
    ///     Park the caller until the shutdown token fires. An infinite delay
    ///     arms no timer — the await completes only via cancellation.
    /// </summary>
    internal static async Task WaitForShutdownAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Expected shutdown path — the token is cancelled by SIGINT/SIGTERM.
        }
    }
}

/// <summary>
///     SG6: BCL <c>[LoggerMessage]</c> delegates for <see cref="HeadlessVerb" />.
///     Templates, levels and operands are 1-to-1 with the former <c>LogX</c> calls.
/// </summary>
internal static partial class HeadlessVerbLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Starting headless daemon mode")]
    public static partial void StartingHeadless(ILogger logger);

    [LoggerMessage(EventId = 2, Level = LogLevel.Error, Message = "Headless mode requires an IPC server, but no IHarborServer is registered (HARBOR_MODE={Mode})")]
    public static partial void HeadlessRequiresIpcServer(ILogger logger, string? mode);

    [LoggerMessage(EventId = 3, Level = LogLevel.Information, Message = "Daemon ready on {Endpoint} — waiting for clients or shutdown signal")]
    public static partial void DaemonReady(ILogger logger, string endpoint);

    [LoggerMessage(EventId = 4, Level = LogLevel.Warning, Message = "POSIX signal handling unavailable — falling back to SIGINT only")]
    public static partial void PosixSignalUnavailable(ILogger logger, Exception ex);

    [LoggerMessage(EventId = 5, Level = LogLevel.Information, Message = "Shutdown requested — stopping IPC server")]
    public static partial void ShutdownRequested(ILogger logger);
}
