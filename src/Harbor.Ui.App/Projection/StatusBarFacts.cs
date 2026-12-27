using Harbor.Abstractions.Models;
using Harbor.Ui.App.State;
namespace Harbor.Ui.App.Projection;

/// <summary>
///     The status bar's <b>cells</b>, projected from <see cref="HarborUiState" />
///     exactly once per snapshot — issue #488.
/// </summary>
/// <remarks>
///     <para>
///         Two renderers paint the status bar from the same
///         <see cref="HarborUiState" />: <see cref="StatusProjector" /> (the
///         <c>UiStatusBarModel</c> consumed by Avalonia / Termina /
///         TerminalGui / SpectreTui) and <c>StatusProjectorPanel</c> (the
///         CellForge <c>StatusSeg</c> footer row). They used to disagree: the
///         second one called the first, read four of the six segments back out
///         by their <c>(Align, Importance)</c> coordinates, then rebuilt tokens
///         and cost from the raw state — throwing the two cells it had just
///         allocated away, under a second formatting rule that contradicted the
///         first.
///     </para>
///     <para>
///         This record is the fix: one derivation, one set of strings. Both
///         surfaces read the same cells here, so they cannot drift — the parity
///         is enforced by <c>StatusBarFactsParityTests</c>. Cell sizes and
///         styles remain each renderer's business; only the text is shared.
///     </para>
/// </remarks>
/// <param name="Chrome">Left route cell ("provider/model"), or null when the session has neither.</param>
/// <param name="Status">Center status cell with its glyph ("▌ running").</param>
/// <param name="StatusStyle">Style for <paramref name="Status" />; renderers map it to their own accent.</param>
/// <param name="Agent">Right agent cell ("agent code"), or null when no agent is named.</param>
/// <param name="Tokens">
///     Right token cell ("10.3K↑ 300↓") — the session-cumulative input and
///     output totals, matching the sidebar 1:1, or null when neither moved.
///     Current context occupancy lives only in the ctx segment, never here.
/// </param>
/// <param name="Cache">Right prompt-cache cell ("cache 42%"), or null when the session has no cache activity.</param>
/// <param name="Cost">Right cost cell ("$0.0042"), or null when nothing was spent.</param>
/// <param name="Scroll">Right scroll cell ("live" / "scroll 50%"); always present.</param>
public readonly record struct StatusBarFacts(
    string? Chrome,
    string Status,
    UiSpanStyle StatusStyle,
    string? Agent,
    string? Tokens,
    string? Cache,
    string? Cost,
    string Scroll)
{
    /// <summary>Projects the status-bar cells from a UI snapshot.</summary>
    /// <param name="state">Projected UI snapshot (source of truth).</param>
    public static StatusBarFacts Of(HarborUiState state)
    {
        var cost = state.Chat.Cost;

        // No data ⇒ no cell: never a bare "/" separator, never a dangling
        // "provider/" or "/model". The projector used to emit the pair verbatim
        // and let the footer strip the empty half afterwards.
        string? chrome = string.IsNullOrEmpty(state.Chat.Provider) && string.IsNullOrEmpty(state.Chat.Model)
            ? null
            : string.IsNullOrEmpty(state.Chat.Provider)
                ? state.Chat.Model
                : string.IsNullOrEmpty(state.Chat.Model)
                    ? state.Chat.Provider
                    : state.Chat.Provider + "/" + state.Chat.Model;

        string status = state.Chat.Status;
        string glyph = status switch
        {
            "running" => "▌",
            "compacting" => "◐",
            "error" => "✗",
            _ => "○"
        };
        UiSpanStyle statusStyle = status switch
        {
            "running" => UiSpanStyle.Accent,
            "error" => UiSpanStyle.Danger,
            _ => UiSpanStyle.Default
        };

        int maxScroll = Math.Max(0, state.Ui.TotalLines - Math.Max(1, state.Ui.ViewportLines));

        return new StatusBarFacts(
            Chrome: chrome,
            Status: glyph + " " + status,
            StatusStyle: statusStyle,
            Agent: string.IsNullOrEmpty(state.Chat.AgentName) ? null : "agent " + state.Chat.AgentName,

            // Both sides are session-cumulative so the footer and sidebar read
            // the same totals 1:1. Context occupancy stays in the ctx segment.
            Tokens: StatusBarText.TokensCell(cost.TokensIn, cost.TokensOut),
            Cache: StatusBarText.CacheCell(cost),
            Cost: StatusBarText.CostCell(cost.CostUsd, cost.IsCostUnpriced),
            Scroll: maxScroll == 0 ? "live" : $"scroll {state.Ui.ScrollOffset * 100 / maxScroll}%");
    }
}

/// <summary>
///     Tail-truncation for the sidebar's <c>DIRECTORY</c> line: keeps the end of
///     the path (the leaf the reader needs) and prepends an ellipsis when the
///     full path does not fit.
/// </summary>
public static class SideBarDirectory
{
    /// <summary>Default cell budget for the sidebar directory line.</summary>
    public const int DefaultMaxCells = 36;

    /// <summary>
    ///     Returns <paramref name="path" /> unchanged when it fits, otherwise its
    ///     tail with a leading ellipsis. Null/blank input returns
    ///     <see langword="null" /> so the widget can skip the section.
    /// </summary>
    public static string? TailTruncate(string? path, int maxCells = DefaultMaxCells)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        if (maxCells <= 0)
        {
            return string.Empty;
        }

        if (path.Length <= maxCells)
        {
            return path;
        }

        if (maxCells == 1)
        {
            return "…";
        }

        int keep = maxCells - 1;
        string tail = path[^keep..];
        if (tail.Length > 1 && char.IsLowSurrogate(tail[0]))
        {
            tail = tail[1..];
        }

        return "…" + tail;
    }
}

/// <summary>
///     Session facts the sidebar projects: the directory (raw and tail-truncated
///     for display) plus the unified usage numbers. Input tokens are cumulative
///     so the sidebar matches the footer's <c>↑</c> cell 1:1; the current
///     context window is exposed only through <see cref="ContextPercent" />.
/// </summary>
public readonly record struct SideBarFacts(
    string? Directory,
    string? DirectoryDisplay,
    long TokensIn,
    long TokensOut,
    decimal CostUsd,
    long TokensCacheRead,
    long TokensCacheWrite,
    int MessageCount,
    long ContextTokens,
    int ContextWindow)
{
    /// <summary>Current context occupancy percent; never derived from the cumulative totals.</summary>
    public int ContextPercent => ContextUsage.PercentUsed(ContextTokens, ContextWindow);

    /// <summary>Builds the sidebar's session facts, tail-truncating the directory for display.</summary>
    public static SideBarFacts Of(
        string? directory,
        long tokensIn = 0,
        long tokensOut = 0,
        decimal costUsd = 0m,
        long tokensCacheRead = 0,
        long tokensCacheWrite = 0,
        int messageCount = 0,
        long contextTokens = 0,
        int contextWindow = 0,
        int directoryCells = SideBarDirectory.DefaultMaxCells) =>
        new(
            Directory: directory,
            DirectoryDisplay: SideBarDirectory.TailTruncate(directory, directoryCells),
            TokensIn: tokensIn,
            TokensOut: tokensOut,
            CostUsd: costUsd,
            TokensCacheRead: tokensCacheRead,
            TokensCacheWrite: tokensCacheWrite,
            MessageCount: messageCount,
            ContextTokens: contextTokens,
            ContextWindow: contextWindow);
}
