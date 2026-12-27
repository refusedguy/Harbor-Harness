using Microsoft.Extensions.Logging;

namespace Harbor.App.Cli.Commands;

internal static partial class ReconnectingHarborClientLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "IPC reconnect failed; retrying")]
    public static partial void ReconnectFailed(ILogger logger, Exception ex);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "IPC event stream lost; reconnecting")]
    public static partial void EventStreamLost(ILogger logger, Exception ex);

    [LoggerMessage(EventId = 3, Level = LogLevel.Warning, Message = "IPC request failed on a dropped connection; reconnecting and retrying once")]
    public static partial void RequestRetry(ILogger logger, Exception ex);
}
