using FrameworkStatusMappers = Harbor.Ui.Framework.Converters.StatusMappers;

namespace Harbor.Tui.CellForge.Widgets;

/// <summary>
/// Final outcome of a tool execution. <see cref="DiffText"/> carries a unified
/// diff when the producing tool supplied one — the feed upgrades to a
/// <c>DiffBlock</c>-style body in that case; otherwise output lines show.
/// </summary>
public sealed class ToolResultBody
{
    public ToolResultBody(
        string output,
        bool isError,
        TimeSpan duration,
        string? diffText = null,
        string? diffHeader = null)
    {
        Output = output ?? string.Empty;
        IsError = isError;
        Duration = duration;
        DiffText = diffText;
        DiffHeader = diffHeader ?? string.Empty;
    }

    public string Output { get; }
    public bool IsError { get; }
    public TimeSpan Duration { get; }
    public string? DiffText { get; }

    /// <summary>Non-diff summary lines painted above <see cref="DiffText" /> (e.g. "Edited …").</summary>
    public string DiffHeader { get; }

    /// <summary>
    /// Back-compat shim over <see cref="FrameworkStatusMappers.DurationToText"/>.
    /// Kept (not deleted, CF-E-012) because
    /// <c>ChatBlockTests.FormatDuration_HumanBuckets</c> pins the legacy
    /// <c>"&lt;1ms"</c> bucket for sub-millisecond durations, while
    /// <c>DurationToText</c> returns <see cref="string.Empty"/> there
    /// (instantaneous calls hide the duration column). Internal paint paths
    /// call <c>DurationToText</c> directly.
    /// </summary>
    public static string FormatDuration(TimeSpan d) =>
        FrameworkStatusMappers.DurationToText(d) is { Length: > 0 } text ? text : "<1ms";
}
