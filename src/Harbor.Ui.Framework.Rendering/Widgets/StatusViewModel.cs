using System.Globalization;
using System.Threading;
using Harbor.Abstractions.Models;
using Harbor.Ui.Framework.Rendering;

namespace Harbor.Ui.Framework.Rendering.Widgets;

/// <summary>
/// Typed status payload (widgets §3.7, grok StatusLineContext): «нет данных ⇒
/// None, не ноль» — unknown token counts mean the context segment is absent,
/// never zero-filled. <see cref="BuildSegments"/> packs a reusable workspace
/// span; no string interpolation per frame.
/// </summary>
public sealed class StatusViewModel
{
    /// <summary>Model id — fixed-priority segment, survives truncation.</summary>
    public string Model { get; set; } = string.Empty;

    /// <summary>Cumulative cost text ("$0.0031") — rightmost, dies first.</summary>
    public string? Cost { get; set; }

    /// <summary>
    ///     Token cell text ("10.3k↑ 300↓") — second from the right. The input
    ///     side is the context the session OCCUPIES, the same figure the ctx
    ///     segment above it is drawn from; the output side is the session total,
    ///     because generated tokens are never re-read and so really do add up
    ///     (#651).
    /// </summary>
    public string? Tokens { get; set; }

    /// <summary>Prompt-cache hit-rate cell ("cache 42%") — right-aligned between tokens and cost; null when no cache activity.</summary>
    public string? Cache { get; private set; }

    /// <summary>Retry countdown line ("retry 2/3 in 4s") — a fixed-priority
    /// Warning segment while the host feeds it; null when no retry is pending.
    /// Set once per change (precomputed via <see cref="RetryCountdown.Line" />),
    /// never interpolated per frame.</summary>
    public string? Retry { get; set; }

    public StatusBarMode Mode { get; set; }

    /// <summary>Fine-grained agent phase (mascot-brand T1): disambiguates
    /// Running into thinking / tool-call and flags end-of-run outcomes for the
    /// mascot. <see cref="AgentPhase.Auto" /> derives from <see cref="Mode" /> alone.</summary>
    public AgentPhase Phase { get; set; }

    private int _mascotSignal;

    /// <summary>Arms a one-shot mascot reaction (mascot-brand T3). Thread-safe:
    /// events arrive on bus threads while the render thread consumes. Latest
    /// signal wins; the panel that renders the mascot owns the consume.</summary>
    public void SignalMascot(MascotReaction reaction) =>
        Interlocked.Exchange(ref _mascotSignal, (int)reaction);

    /// <summary>Render-thread consume — exactly one caller receives each
    /// armed reaction; everyone else sees <see cref="MascotReaction.None" />.</summary>
    public MascotReaction ConsumeMascotSignal() =>
        (MascotReaction)Interlocked.Exchange(ref _mascotSignal, 0);

    public int? ContextTokensUsed { get; private set; }

    public int ContextWindow { get; private set; }

    /// <summary>grok None-semantics: false when the provider reported nothing.</summary>
    public bool TryGetContextTokens(out int used)
    {
        used = ContextTokensUsed ?? 0;
        return ContextTokensUsed.HasValue && ContextWindow > 0;
    }

    /// <summary>
    ///     Canonical #75 "used" definition: accumulated input+output tokens
    ///     (see <see cref="ContextUsage" />). The percent/bar derived from it
    ///     matches the cumulative totals fed via <see cref="SetUsage" />.
    /// </summary>
    public void SetContext(int usedTokens, int windowTokens)
    {
        ContextTokensUsed = usedTokens;
        ContextWindow = windowTokens;
    }

    public void ClearContext() => ContextTokensUsed = null;

    /// <summary>
    ///     Formats usage numbers once per change, not per frame. #653: the cost
    ///     is the core's, copied from <c>SessionStatsEvent</c> — this widget
    ///     computes no cost. #651: <paramref name="inputTokens" /> is the
    ///     RESOLVED display figure (the occupied context, or the session total
    ///     when no request has been seen — see
    ///     <c>ContextUsage.DisplayedInputTokens</c>), not the paid total: the
    ///     sum of every request's full input is the bill, and printing it as
    ///     "how full am I" made the counter grow with the turn count.
    /// </summary>
    /// <param name="inputTokens">
    ///     Input tokens to display — the occupied context, or the session
    ///     cumulative total when no request has been observed in this process.
    /// </param>
    /// <param name="outputTokens">Cumulative output tokens.</param>
    /// <param name="costUsd">
    ///     Cumulative cost as the core priced it, or <see langword="null" /> when
    ///     the core could not price this session (a model with no published
    ///     rates). The cell then reads "—": a "$0.0000" there claims the session
    ///     was free, which is false for a paid provider and true for Ollama, and
    ///     nothing downstream can tell those apart. Same glyph as
    ///     <c>StatusBarText.UnknownCostCell</c> — spelled out rather than shared
    ///     because this assembly is a BCL-only leaf that must not reference
    ///     Harbor.Ui.Framework.State (that edge would be circular).
    /// </param>
    public void SetUsage(long inputTokens, long outputTokens, decimal? costUsd)
    {
        Tokens = FormatCount(inputTokens) + "↑ " + FormatCount(outputTokens) + "↓";
        Cost = costUsd is null
            ? "—"
            : "$" + costUsd.Value.ToString("0.####", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Formats the prompt-cache hit-rate cell once per change. Hidden when the
    /// session has recorded neither a cache read nor a cache write.
    /// </summary>
    public void SetCache(long paidInputTokens, long cacheReadTokens, long cacheWriteTokens)
    {
        long totalPrompt = paidInputTokens + cacheReadTokens + cacheWriteTokens;
        Cache = cacheReadTokens + cacheWriteTokens <= 0 || totalPrompt <= 0
            ? null
            : "cache " + ((cacheReadTokens * 100d / totalPrompt).ToString("0", CultureInfo.InvariantCulture)) + "%";
    }

    /// <summary>Token-only pull feed (host polling <c>ITokenTracker.GetStats()</c>):
    /// refreshes the token segment and PRESERVES any cost a richer source
    /// already reported — pull feeds must never erase event-pushed cost. A
    /// tracker only ever accumulates, so what arrives here is the paid total:
    /// on a running session the event feed owns this cell (#651).</summary>
    public void SetUsage(long inputTokens, long outputTokens)
    {
        Tokens = FormatCount(inputTokens) + "↑ " + FormatCount(outputTokens) + "↓";
    }

    /// <summary>Fills <paramref name="workspace"/> left-to-right; returns segment count.</summary>
    public int BuildSegments(Span<StatusSeg> workspace)
    {
        int n = 0;
        if (!string.IsNullOrEmpty(Model))
        {
            workspace[n++] = new StatusSeg(Model, StatusAccent.Accent, FixedPriority: true);
        }

        switch (Mode)
        {
            case StatusBarMode.AwaitingApproval:
                workspace[n++] = new StatusSeg("⏸ awaiting approval", StatusAccent.Warning, FixedPriority: true);
                break;
            case StatusBarMode.Compacting:
                workspace[n++] = new StatusSeg("compacting…", StatusAccent.Dim, FixedPriority: true);
                break;
        }

        if (!string.IsNullOrEmpty(Retry))
        {
            workspace[n++] = new StatusSeg(Retry!, StatusAccent.Warning, FixedPriority: true);
        }

        if (TryGetContextTokens(out var used))
        {
            double ratio = ContextUsage.RatioUsed(used, ContextWindow);
            var accent = ratio >= CtxDangerThreshold ? StatusAccent.Error
                : ratio >= CtxWarnThreshold ? StatusAccent.Warning
                : StatusAccent.Success;
            workspace[n++] = new StatusSeg(ContextBar(ratio), accent, FixedPriority: false);
        }

        if (!string.IsNullOrEmpty(Tokens))
        {
            workspace[n++] = new StatusSeg(Tokens!, StatusAccent.Dim, FixedPriority: false);
        }

        if (!string.IsNullOrEmpty(Cache))
        {
            workspace[n++] = new StatusSeg(Cache!, StatusAccent.Dim, FixedPriority: false);
        }

        if (!string.IsNullOrEmpty(Cost))
        {
            workspace[n++] = new StatusSeg(Cost!, StatusAccent.Dim, FixedPriority: false);
        }

        return n;
    }

    /// <summary>
    ///     Warn band (≥ 50%). Single-sourced from <see cref="ContextUsage.WarnThreshold" />;
    ///     the only surface that renders color bands is the CellForge bar — text
    ///     surfaces (status line, sidebar) show the raw percent with no bands.
    /// </summary>
    public const double CtxWarnThreshold = ContextUsage.WarnThreshold;
    /// <summary>
    ///     Danger band (≥ 85%). Single-sourced from <see cref="ContextUsage.DangerThreshold" />.
    /// </summary>
    public const double CtxDangerThreshold = ContextUsage.DangerThreshold;
    public const int CtxCells = 6;
    private const char Filled = '▰';
    private const char Empty = '▱';

    /// <summary>Precomputed bars — BuildSegments stays allocation-free.</summary>
    private static readonly string[] BarCache =
    [
        new string(Empty, CtxCells),
        new string(Filled, 1) + new string(Empty, CtxCells - 1),
        new string(Filled, 2) + new string(Empty, CtxCells - 2),
        new string(Filled, 3) + new string(Empty, CtxCells - 3),
        new string(Filled, 4) + new string(Empty, CtxCells - 4),
        new string(Filled, 5) + new string(Empty, CtxCells - 5),
        new string(Filled, CtxCells),
    ];

    internal static string ContextBar(double ratio)
    {
        int filled = (int)Math.Round(ratio * CtxCells, MidpointRounding.AwayFromZero);
        return BarCache[Math.Clamp(filled, 0, CtxCells)];
    }

    /// <summary>
    ///     The status widget's token figure. #788: the "0.# + k/M" shape now
    ///     lives in <see cref="TokenCell" />, which the message header calls
    ///     too. This wrapper stays because the two cell-composition lines
    ///     above name it; its output is byte-identical to before.
    /// </summary>
    internal static string FormatCount(long v) => TokenCell.ToCompact(v);
}

/// <summary>Blits fitted segments into a buffer row: accent colors, single-space gaps.</summary>
public static class StatusBarWidget
{
    public static CellStyle StyleOf(StatusAccent accent) => accent switch
    {
        StatusAccent.Dim => ChatPalette.Dim,
        StatusAccent.Accent => new CellStyle(ChatPalette.Accent, attrs: StyleAttr.Bold),
        StatusAccent.Success => new CellStyle(ChatPalette.Success),
        StatusAccent.Warning => new CellStyle(ChatPalette.Warning),
        StatusAccent.Error => new CellStyle(ChatPalette.Error),
        _ => CellStyle.Plain,
    };

    public static void Paint(ScreenBuffer buffer, Rect rect, ReadOnlySpan<StatusSeg> segs)
    {
        int x = rect.X;
        int end = rect.Right;
        for (int i = 0; i < segs.Length && x < end; i++)
        {
            if (i > 0)
            {
                buffer.SetText(x++, rect.Y, " ", CellStyle.Plain);
            }

            var style = StyleOf(segs[i].Accent);
            buffer.SetText(x, rect.Y, segs[i].Text.AsSpan(), style);
            x += SegWidth.Of(segs[i].Text);
        }
    }
}
