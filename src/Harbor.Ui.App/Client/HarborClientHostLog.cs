using Microsoft.Extensions.Logging;

namespace Harbor.Ui.App.Client;

/// <summary>
///     LoggerMessage delegates for the Harbor client host. Messages never carry
///     event payloads, prompts, provider keys or interaction answers; only event
///     kinds, exception types and operation names are logged.
/// </summary>
internal static partial class HarborClientHostLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Error, Message = "Client event stream stopped")]
    public static partial void EventPumpStopped(ILogger logger, Exception ex);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "Client event subscriber failed")]
    public static partial void SubscriberFailed(ILogger logger, Exception ex);

    [LoggerMessage(EventId = 3, Level = LogLevel.Warning, Message = "History fetch failed for AgentStarted")]
    public static partial void HistoryFetchFailed(ILogger logger);

    [LoggerMessage(EventId = 4, Level = LogLevel.Warning, Message = "Unmapped HarborEvent kind {Kind}")]
    public static partial void UnmappedHarborEvent(ILogger logger, string kind);

    [LoggerMessage(EventId = 5, Level = LogLevel.Error, Message = "Prompt failed")]
    public static partial void PromptFailed(ILogger logger, Exception ex);

    [LoggerMessage(EventId = 6, Level = LogLevel.Error, Message = "Abort failed")]
    public static partial void AbortFailed(ILogger logger, Exception ex);

    [LoggerMessage(EventId = 7, Level = LogLevel.Warning, Message = "Steer failed")]
    public static partial void SteerFailed(ILogger logger, Exception ex);

    [LoggerMessage(EventId = 8, Level = LogLevel.Debug, Message = "Steer requested with no active session")]
    public static partial void SteerWithoutSession(ILogger logger);

    [LoggerMessage(EventId = 9, Level = LogLevel.Warning, Message = "Interaction presenter failed")]
    public static partial void InteractionPresenterFailed(ILogger logger, Exception ex);

    [LoggerMessage(EventId = 10, Level = LogLevel.Warning, Message = "Interaction reply failed")]
    public static partial void InteractionReplyFailed(ILogger logger, Exception ex);
}
