using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging.Console;
using Microsoft.Extensions.Options;
using Harbor.App.Cli.Logging;
using Harbor.Terminal.Abstractions;
using Harbor.Ui.Framework.Diagnostics;

namespace Harbor.App.Cli.Hosting;

internal static partial class HostBuilder
{
    private static ILoggerFactory ConfigureLogging(HostApplicationBuilder builder, string[] args)
    {
        var logLevel = Program.ResolveLogLevel(args);

        bool interactiveTui = TuiMode.WillEnterInteractiveTui(args);
        List<ILoggerProvider> providers = [];
        ConsoleLoggerProvider? consoleProvider = null;

        var fileProvider = HarborLogManager.Current;
        if (fileProvider is not null)
            providers.Add(fileProvider);

        if (interactiveTui)
        {
            var panel = DiagnosticsSink.Initialize();
            providers.Add(new DiagnosticsPanelLoggerProvider(panel));
            builder.Services.AddSingleton<IDiagnosticsPanel>(panel);
        }
        else if (logLevel <= LogLevel.Information)
        {
            consoleProvider = CreateSimpleConsoleProvider();
            providers.Add(consoleProvider);
        }

        var filterOptions = new LoggerFilterOptions { MinLevel = logLevel };

        // HttpClient plumbing logs every request/response at Information
        // (System.Net.Http.HttpClient.provider:* alone was ~128 lines per
        // 10 minutes of daemon uptime). Keep that traffic at Debug: it shows
        // only when the operator already asked for Debug, while warnings and
        // errors from the same categories always pass. Mirrors the Serilog
        // exclusions in Harbor.Logging.LoggerSetup.
        var httpLogLevel = logLevel <= LogLevel.Debug ? LogLevel.Debug : LogLevel.Warning;
        filterOptions.AddFilter("System.Net.Http", httpLogLevel);
        filterOptions.AddFilter("Microsoft.Extensions.Http", httpLogLevel);

        // LoggerFactory(providers) does not dispose its providers. Keep that
        // for the process-shared file provider, and dispose only the console
        // provider this host created so its queue drains before Dispose returns.
        var innerFactory = new LoggerFactory(providers, filterOptions);
        ILoggerFactory hostFactory = consoleProvider is null
            ? innerFactory
            : new DisposingHostLoggerFactory(innerFactory, consoleProvider);

        builder.Services.AddSingleton<ILoggerFactory>(_ => hostFactory);
        return hostFactory;
    }

    private static ConsoleLoggerProvider CreateSimpleConsoleProvider()
    {
        var loggerOptions = new ConsoleLoggerOptions
        {
            FormatterName = ConsoleFormatterNames.Simple,
        };
        return new ConsoleLoggerProvider(
            new StaticConsoleLoggerOptionsMonitor(loggerOptions),
            [new HostSimpleConsoleFormatter()]);
    }

    private sealed class HostSimpleConsoleFormatter() : ConsoleFormatter(ConsoleFormatterNames.Simple)
    {
        private const string TimestampFormat = "HH:mm:ss ";

        public override void Write<TState>(
            in LogEntry<TState> logEntry,
            IExternalScopeProvider? scopeProvider,
            TextWriter textWriter)
        {
            _ = scopeProvider;
            string? message = logEntry.Formatter(logEntry.State, logEntry.Exception);
            if (logEntry.Exception is null && message is null)
                return;

            textWriter.Write(DateTimeOffset.Now.ToString(TimestampFormat));
            WriteLevel(textWriter, logEntry.LogLevel);
            textWriter.Write(logEntry.Category);
            textWriter.Write('[');
            textWriter.Write(logEntry.EventId.Id);
            textWriter.Write("] ");

            if (!string.IsNullOrEmpty(message))
                textWriter.Write(message.ReplaceLineEndings(" "));
            if (logEntry.Exception is not null)
            {
                if (!string.IsNullOrEmpty(message))
                    textWriter.Write(' ');
                textWriter.Write(logEntry.Exception.ToString().ReplaceLineEndings(" "));
            }

            textWriter.Write(Environment.NewLine);
        }

        private static void WriteLevel(TextWriter writer, LogLevel level)
        {
            writer.Write(level switch
            {
                LogLevel.Trace => "trce: ",
                LogLevel.Debug => "dbug: ",
                LogLevel.Information => "info: ",
                LogLevel.Warning => "warn: ",
                LogLevel.Error => "fail: ",
                LogLevel.Critical => "crit: ",
                _ => "????: ",
            });
        }
    }

    private sealed class DisposingHostLoggerFactory(
        ILoggerFactory inner,
        ILoggerProvider ownedProvider) : ILoggerFactory
    {
        public ILogger CreateLogger(string categoryName) => inner.CreateLogger(categoryName);

        public void AddProvider(ILoggerProvider provider) => inner.AddProvider(provider);

        public void Dispose()
        {
            try
            {
                ownedProvider.Dispose();
            }
            finally
            {
                inner.Dispose();
            }
        }
    }

    private sealed class StaticConsoleLoggerOptionsMonitor(ConsoleLoggerOptions value)
        : IOptionsMonitor<ConsoleLoggerOptions>
    {
        public ConsoleLoggerOptions CurrentValue => value;

        public ConsoleLoggerOptions Get(string? name) => value;

        public IDisposable OnChange(Action<ConsoleLoggerOptions, string?> listener) => NoopDisposable.Instance;
    }

    private sealed class NoopDisposable : IDisposable
    {
        public static readonly NoopDisposable Instance = new();

        public void Dispose()
        {
        }
    }
}
