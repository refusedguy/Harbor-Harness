using Microsoft.Extensions.Logging;

namespace Harbor.Tui.CellForge.Host;

/// <summary>
///     SG9: BCL <c>[LoggerMessage]</c> delegates for <see cref="CellForgeReplRunner" />.
///     Templates, levels and operands are 1-to-1 with the former <c>LogX</c> calls.
/// </summary>
internal static partial class CellForgeReplRunnerLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Error, Message = "Tab-strip effect failed")]
    public static partial void TabStripEffectFailed(ILogger logger, Exception ex);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "Could not load session history on start: {Error}")]
    public static partial void HistoryLoadFailed(ILogger logger, string error);

    [LoggerMessage(EventId = 3, Level = LogLevel.Warning, Message = "Session history load faulted on start")]
    public static partial void HistoryLoadFaulted(ILogger logger, Exception ex);

    [LoggerMessage(EventId = 4, Level = LogLevel.Error, Message = "Session picker open failed")]
    public static partial void SessionPickerOpenFailed(ILogger logger, Exception ex);

    [LoggerMessage(EventId = 5, Level = LogLevel.Warning, Message = "Loading an earlier history page failed")]
    public static partial void EarlierHistoryLoadFailed(ILogger logger, Exception ex);

    [LoggerMessage(EventId = 6, Level = LogLevel.Warning, Message = "Loading settings model choices failed")]
    public static partial void SettingsModelChoicesFailed(ILogger logger, Exception ex);

    [LoggerMessage(EventId = 7, Level = LogLevel.Error, Message = "Model picker selection failed")]
    public static partial void ModelPickerSwitchFailed(ILogger logger, Exception ex);

    [LoggerMessage(EventId = 8, Level = LogLevel.Warning, Message = "Model picker catalogue load failed")]
    public static partial void ModelPickerLoadFailed(ILogger logger, Exception ex);

    [LoggerMessage(EventId = 9, Level = LogLevel.Warning, Message = "Provider auth background task failed")]
    public static partial void ProviderAuthBackgroundFailed(ILogger logger, Exception ex);
}
