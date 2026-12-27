using System.Globalization;
using Harbor.Abstractions.Events;

namespace Harbor.Ui.App.Client;

/// <summary>
///     Session-scoped cost-alert threshold (issue #3109). Holds the value the
///     <c>/cost-alert</c> command parses and compares it with the running spend
///     carried by <see cref="SessionStatsEvent" />. The client host owns one
///     monitor; the renderer only reads the warning string.
/// </summary>
public sealed class CostAlertMonitor
{
    private readonly Lock _gate = new();
    private CostAlertThreshold _threshold = CostAlertThreshold.Disabled;
    private bool _warned;

    /// <summary>The active threshold.</summary>
    public CostAlertThreshold Threshold
    {
        get
        {
            lock (_gate)
            {
                return _threshold;
            }
        }
    }

    /// <summary>
    ///     Parses the slash argument with <see cref="CostAlertThreshold.Parse" />,
    ///     stores the result and returns the line the REPL writes back. An
    ///     invalid argument leaves the current threshold untouched.
    /// </summary>
    public string Apply(string? argument)
    {
        CostAlertThreshold? parsed = CostAlertThreshold.Parse(argument);
        if (parsed is null)
        {
            return "Usage: /cost-alert <amount|off> — e.g. /cost-alert 1.50 or /cost-alert off.";
        }

        lock (_gate)
        {
            _threshold = parsed;
            _warned = false;
        }

        return parsed.IsEnabled
            ? $"✓ Cost alert set to {parsed}"
            : "✓ Cost alert disabled.";
    }

    /// <summary>
    ///     Compares a fresh spend snapshot with the stored threshold through
    ///     <see cref="CostAlertThreshold.IsExceeded" />. The warning fires once
    ///     per crossing; a snapshot back under the threshold re-arms it.
    /// </summary>
    public string? Observe(decimal spentUsd)
    {
        CostAlertThreshold threshold;
        lock (_gate)
        {
            threshold = _threshold;
            if (!threshold.IsExceeded(spentUsd))
            {
                _warned = false;
                return null;
            }

            if (_warned)
            {
                return null;
            }

            _warned = true;
        }

        string spend = spentUsd.ToString("0.00", CultureInfo.InvariantCulture);
        return $"⚠ Cost alert: session spend ${spend} exceeded {threshold}.";
    }

    /// <summary>
    ///     Compares a fresh stats snapshot with the threshold and writes the
    ///     warning into the chat timeline through <paramref name="writeLine" />.
    /// </summary>
    public void Notify(SessionStatsEvent stats, Action<string> writeLine)
    {
        ArgumentNullException.ThrowIfNull(stats);
        ArgumentNullException.ThrowIfNull(writeLine);
        string? warning = Observe(stats.Metadata.Cost);
        if (warning is not null)
        {
            writeLine(warning);
        }
    }
}
