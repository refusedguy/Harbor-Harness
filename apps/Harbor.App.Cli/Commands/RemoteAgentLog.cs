using Microsoft.Extensions.Logging;

namespace Harbor.App.Cli.Commands;

internal static partial class RemoteAgentLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Error, Message = "Remote prompt failed")]
    public static partial void PromptFailed(ILogger logger, Exception ex);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "Remote abort failed")]
    public static partial void AbortFailed(ILogger logger, Exception ex);

    [LoggerMessage(EventId = 3, Level = LogLevel.Debug, Message = "Steering is not supported over IPC attach; message ignored")]
    public static partial void SteerUnsupported(ILogger logger);
}
