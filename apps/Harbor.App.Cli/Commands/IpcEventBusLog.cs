using Harbor.Ipc;
using Microsoft.Extensions.Logging;

namespace Harbor.App.Cli.Commands;

internal static partial class IpcEventBusLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "IPC event pump stopped")]
    public static partial void PumpStopped(ILogger logger, Exception ex);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "IPC event subscriber failed")]
    public static partial void SubscriberFailed(ILogger logger, Exception ex);

    [LoggerMessage(EventId = 3, Level = LogLevel.Warning, Message = "Could not fetch session history for attach replay: {Error}")]
    public static partial void HistoryFetchFailed(ILogger logger, string error);

    [LoggerMessage(EventId = 4, Level = LogLevel.Warning, Message = "Unmapped HarborEvent arrived over IPC attach: {Kind}")]
    public static partial void UnmappedEvent(ILogger logger, HarborEventKind kind);
}
