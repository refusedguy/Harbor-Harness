using System.Globalization;
using Harbor.Abstractions.Models;

namespace Harbor.Ui.Framework.State;

/// <summary>
///     The single formatting rule for the numeric status-bar cells
///     (<see cref="CostSnapshot" /> tokens + cost) — issue #488.
/// </summary>
/// <remarks>
///     <para>
///         Two surfaces render the same session numbers: the
///         <c>UiStatusBarModel</c> projection (Avalonia / Termina /
///         TerminalGui / SpectreTui) and the CellForge <c>StatusSeg</c> footer
///         row. They each formatted cost on their own — one emitted a bare,
///         unconditional four-decimal number, the other a <c>$</c>-prefixed value
///         hidden at zero — so one session rendered two different cost cells
///         depending on which host painted it (#457 shipped exactly that class
///         of bug). Both surfaces now read the cells built by
///         <c>StatusBarFacts</c> in the projection layer, which calls into this
///         type; nothing else may format these two values. A regression guard
///         counts the cost format string across the whole status path and fails
///         if it ever appears twice.
///     </para>
///     <para>
///         <b>Why this assembly:</b> <c>Harbor.Ui.Framework.State</c> is the
///         only project both the projection layer
///         (<c>Harbor.Ui.Framework.Projection</c>) and the view-model layer
///         (<c>StatusMappers</c>, which the XAML <c>CostToUsdConverter</c> /
///         <c>TokensToCompact</c> adapters wrap) already reference. Putting the
///         rule here keeps it a single implementation without adding a
///         <c>ProjectReference</c> the layer matrix in
///         <c>docs/ARCHITECTURE_LAYERS.md</c> §2 forbids.
///     </para>
/// </remarks>
public static class StatusBarText
{
    /// <summary>
    ///     Compact token count for a status cell ("1.2K" / "1.4M"); raw below a
    ///     thousand, "0" for zero/negative.
    /// </summary>
    public static string TokensToCompact(long tokens)
    {
        if (tokens <= 0) return "0";
        if (tokens < 1000) return tokens.ToString();
        if (tokens < 1_000_000) return $"{(tokens / 1000.0).ToString("F1", CultureInfo.InvariantCulture)}K";
        return $"{(tokens / 1_000_000.0).ToString("F1", CultureInfo.InvariantCulture)}M";
    }

    /// <summary>
    ///     The "<c>in↑ out↓</c>" cell, or <see langword="null" /> when the session
    ///     has moved no tokens (no data ⇒ no cell, never a bare "0↑ 0↓").
    /// </summary>
    public static string? TokensCell(long tokensIn, long tokensOut) =>
        tokensIn > 0 || tokensOut > 0
            ? TokensToCompact(tokensIn) + "↑ " + TokensToCompact(tokensOut) + "↓"
            : null;

    /// <summary>
    ///     Prompt-cache hit-rate cell ("cache 42%"), or <see langword="null" />
    ///     when the session has recorded no cache read/write activity.
    /// </summary>
    public static string? CacheCell(CostSnapshot cost)
    {
        if (cost.TokensCacheRead + cost.TokensCacheWrite <= 0 || cost.TotalPromptTokens <= 0)
        {
            return null;
        }

        return "cache " + (cost.CacheHitRate * 100d).ToString("0", CultureInfo.InvariantCulture) + "%";
    }

    /// <summary>
    ///     A USD cost as a fixed four-decimal string ("$0.0123"). Negative input
    ///     clamps to zero. The <c>$</c> is written literally rather than taken
    ///     from <c>"C4"</c> so the cell never renders a culture currency symbol
    ///     (<c>¤</c>) on a non-en-US host.
    ///     <para>
    ///         #682: the implementation moved down to <see cref="UsdCell" /> in
    ///         Harbor.Abstractions.Contracts, because two of this type's callers
    ///         are architecturally forbidden to reference this assembly at all
    ///         (<c>Harbor.Ui.Framework.Rendering</c> is a BCL-only leaf;
    ///         <c>TuiAbstractions_ReferencesOnlyAbstractions</c> bars
    ///         <c>Harbor.Terminal.Abstractions</c> from naming any Harbor
    ///         assembly but Harbor.Abstractions). A canon its own callers cannot
    ///         call is the first copy, not the canon. This member stays as the
    ///         projection layer's spelling of the same rule — the shape is now
    ///         written once, here and in the terminal status bar alike.
    ///     </para>
    /// </summary>
    public static string CostToUsd(decimal costUsd) => UsdCell.ToUsd(costUsd);

    /// <summary>
    ///     The cost cell, or <see langword="null" /> when nothing was spent —
    ///     grok None-semantics (#457): a zero/negative cost hides the cell rather
    ///     than painting a meaningless "$0.0000" next to a live transcript.
    /// </summary>
    /// <param name="costUsd">Cumulative cost, as the core priced it.</param>
    /// <param name="isCostUnpriced">
    ///     <see langword="true" /> when the core could not price the session
    ///     (<c>Pricing.Unknown</c> — a local Ollama, or a paid provider whose
    ///     catalogue entry carries no rates). Then the cell reads "—": "we track
    ///     cost, this model's price is unknown" is a fact, and a "$0.0000" or a
    ///     missing cell would both be read as "free" (#653).
    ///     <para>
    ///         The polarity is "unpriced", not "priced", so that the default
    ///         argument and <c>default(CostSnapshot)</c> agree — see
    ///         <see cref="CostSnapshot" />.
    ///     </para>
    /// </param>
    public static string? CostCell(decimal costUsd, bool isCostUnpriced = false)
    {
        if (isCostUnpriced)
        {
            return UnknownCostCell;
        }

        return costUsd > 0 ? CostToUsd(costUsd) : null;
    }

    /// <summary>
    ///     The cell shown when the model publishes no price. An em dash, not a
    ///     zero and not silence: it is the one glyph that cannot be misread as an
    ///     amount.
    /// </summary>
    public const string UnknownCostCell = UsdCell.Unpriced;
}
