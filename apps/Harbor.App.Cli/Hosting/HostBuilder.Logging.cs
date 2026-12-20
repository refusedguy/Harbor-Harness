using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Harbor.App.Cli.Logging;
using Harbor.Terminal.Abstractions;
using Harbor.Ui.Framework.Diagnostics;

namespace Harbor.App.Cli.Hosting;

internal static partial class HostBuilder
{
    private static void ConfigureLogging(HostApplicationBuilder builder, string[] args)
    {
        builder.Logging.ClearProviders();
        var logLevel = Program.ResolveLogLevel(args);

        bool interactiveTui = TuiMode.WillEnterInteractiveTui(args);

        var fileProvider = HarborLogManager.Current;
        if (fileProvider is not null)
            builder.Logging.AddProvider(fileProvider);

        if (interactiveTui)
        {
            var panel = DiagnosticsSink.Initialize();
            builder.Logging.AddProvider(new DiagnosticsPanelLoggerProvider(panel));
            builder.Services.AddSingleton<IDiagnosticsPanel>(panel);
        }
        else if (logLevel <= LogLevel.Information)
        {
            builder.Logging.AddSimpleConsole(o =>
            {
                o.SingleLine = true;
                o.TimestampFormat = "HH:mm:ss ";
            });
        }
        builder.Logging.SetMinimumLevel(logLevel);

        // HttpClient plumbing logs every request/response at Information
        // (System.Net.Http.HttpClient.provider:* alone was ~128 lines per
        // 10 minutes of daemon uptime). Keep that traffic at Debug: it shows
        // only when the operator already asked for Debug, while warnings and
        // errors from the same categories always pass. Mirrors the Serilog
        // exclusions in Harbor.Logging.LoggerSetup.
        var httpLogLevel = logLevel <= LogLevel.Debug ? LogLevel.Debug : LogLevel.Warning;
        builder.Logging.AddFilter("System.Net.Http", httpLogLevel);
        builder.Logging.AddFilter("Microsoft.Extensions.Http", httpLogLevel);
    }
}
