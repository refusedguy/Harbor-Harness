using Harbor.Abstractions.Extensions;
using Harbor.Ui.App.Client;

using Harbor.Tui.CellForge.Host;

namespace Harbor.Tui.CellForge.Host.Commands;

/// <summary>
///     <c>/cost-alert &lt;amount|off&gt;</c> (issue #3109). Parses the argument
///     through the shared <see cref="CostAlertMonitor" /> and reports the new
///     threshold in the chat timeline. The frame loop then warns when a
///     <c>SessionStatsEvent</c> pushes spend past it.
/// </summary>
internal sealed class CostAlertCommand(CostAlertMonitor monitor) : ITuiCommand
{

    public Task ExecuteAsync(TuiCommandContext ctx, CancellationToken ct)
    {
        Ensure.NotNull(ctx);
        var host = ctx.Host;
        host.Bridge.AppendSystemLine(monitor.Apply(ExtractArgument(ctx.RawInput)));
        host.WakeUp();
        return Task.CompletedTask;
    }

    /// <summary>The argument of the typed slash line, or null for a bare commit.</summary>
    private static string? ExtractArgument(string? rawInput)
    {
        if (string.IsNullOrWhiteSpace(rawInput) || rawInput[0] != '/')
        {
            return null;
        }

        int space = rawInput.IndexOf(' ');
        return space < 0 ? null : rawInput[(space + 1)..].Trim();
    }
}
