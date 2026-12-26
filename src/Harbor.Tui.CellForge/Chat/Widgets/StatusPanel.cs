using System.Buffers;
using System.Text;
using Harbor.Abstractions.Models;
using Harbor.Tui.CellForge;
using Harbor.Tui.CellForge.Brand;
using Harbor.Tui.CellForge.Generic;
using Harbor.Tui.CellForge.Generic.Widgets;
using Harbor.Tui.CellForge.Mascot;
using Harbor.Tui.CellForge.Panels;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Ui.Framework.Panels;
using Harbor.Ui.Framework.Projection;
using Harbor.Ui.Framework.State;

namespace Harbor.Tui.CellForge.Widgets;

/// <summary>
/// Status footer leaf: spinner glyph (mode-driven rhythm) + fitted
/// <see cref="StatusViewModel"/> segments on one row, with an ambient
/// <see cref="AmbientMascot"/> framed at the trailing edge on wide terminals
/// (sprint UI-V2 P6.1 — the mascot is ambient, so it never competes with
/// status segments on narrow rows).
/// CF-D-002: when <see cref="ProjectedState"/> is set, segments come from
/// <see cref="StatusProjectorPanel"/> over <see cref="UiState"/> (glyphs +
/// scroll from <c>StatusProjector</c>, numbers via <c>StatusMappers</c>)
/// instead of <see cref="StatusViewModel.BuildSegments"/>; geometry, spinner
/// rhythm mapping, truncation and mascot behavior are unchanged.
/// </summary>
public sealed class StatusPanel : Panel
{
    public const string DefaultId = "chat.status";

    private const int MascotGap = 2;

    /// <summary>Minimum row width for the mascot (frame + gap + usable segments) when chrome is on.</summary>
    public const int MascotMinWidth = 80;

    /// <summary>Legacy chrome-off width floor — keeps standalone goldens byte-identical.</summary>
    public const int MascotLegacyMinWidth = 100;

    /// <summary>Idle uptime (ms) before the mascot dozes off.</summary>
    public const int MascotSleepAfterMs = 60_000;

    /// <summary>
    /// HARBOR_MASCOT=off disables the ambient cat (accessibility, CI determinism);
    /// resolved once via <see cref="MascotModeEnv" />, never per-frame.
    /// </summary>
    private static bool MascotEnabled => MascotModeEnv.Current is not MascotMode.Off;

    /// <summary>
    /// The frame's single status-mode snapshot: the projected state wins when
    /// present, otherwise the view model. The status bar and mascot both read
    /// this value so they cannot disagree about Running/Idle.
    /// </summary>
    internal static StatusBarMode ResolveMode(UiState? projected, StatusViewModel vm) =>
        projected is not null ? StatusProjectorPanel.MapMode(projected.Chat.Status) : vm.Mode;

    /// <summary>
    /// Footer-cat gate — <see cref="ChatScreen.Build" /> clears it when the
    /// panel mode owns the cat or the mascot is off entirely.
    /// </summary>
    public bool FooterMascotEnabled { get; set; } = true;

    /// <summary>Transient shell action hint (rail icon hover/focus), empty in legacy chrome.</summary>
    public string ShellHint { get; set; } = string.Empty;

    /// <summary>Custom pack supplying footer glyphs; built-in keeps the cat frames.</summary>
    public MascotPack FooterPack { get; set; } = MascotPack.BuiltIn;

    private static readonly MascotColorMode FooterColorMode = MascotEnvironment.DetectColorMode();

    private readonly StatusSeg[] _compose = new StatusSeg[14];
    private readonly MascotDirector _director;
    private string? _footerRetrySource;
    private bool _footerRetryReconnecting;
    private MascotVisualState? _footerSignalState;
    private int _footerSignalFramesLeft;
    private byte _lastMode;
    private bool _modeSeen;
    private long _modeFlipMs = long.MinValue;
    private StatusBarMode _lastElapsedMode = StatusBarMode.Idle;
    private long _runStartedMs = long.MinValue;
    private string? _modelTruncSource;
    private int _modelTruncMaxCells = -1;
    private string? _modelTruncResult;
    private int _ctxPctCache = -1;
    private string? _ctxPctText;
    private long _elapsedTicksCache = long.MinValue;
    private string? _elapsedTextCache;

    /// <summary>Creates a status footer bound to <paramref name="status"/>.</summary>
    /// <param name="id">Panel id.</param>
    /// <param name="status">Status payload this footer renders.</param>
    /// <param name="minWidth">Solver minimum width.</param>
    /// <param name="minHeight">Solver minimum height.</param>
    /// <param name="priority">Collapse priority.</param>
    /// <param name="timeProvider">
    /// Clock for the mood latch (#1026). Production leaves the default
    /// (<see cref="TimeProvider.System"/>); tests inject a manual clock so a
    /// latch assertion is a function of declared time, not runner speed —
    /// the same seam <see cref="MascotDirector"/> exposes (#1007).
    /// </param>
    public StatusPanel(string id, StatusViewModel status, int minWidth, int minHeight, int priority = int.MaxValue, TimeProvider? timeProvider = null)
        : base(id, new Size(minWidth, minHeight), priority)
    {
        Vm = status;
        _director = new MascotDirector(timeProvider: timeProvider);
    }

    public StatusViewModel Vm { get; }

    /// <summary>
    /// CF-D-002 projector feed: when set, the row projects
    /// <see cref="StatusProjectorPanel.BuildSegments"/> from this snapshot
    /// instead of <see cref="StatusViewModel.BuildSegments"/>. Null (default)
    /// keeps the legacy view-model path, so existing hosts are unaffected.
    /// Mascot mood/phase still derive from <see cref="Vm"/>; only the mode
    /// (spinner rhythm + flip crossfade) derives from the projected status.
    /// </summary>
    public UiState? ProjectedState { get; set; }

    /// <summary>
    /// Precomputed <see cref="RetryCountdown.Line"/> text for the projected
    /// path (set once per change via <see cref="SetProjectedRetry"/>, never
    /// interpolated per frame). Null when no retry is pending.
    /// </summary>
    public string? ProjectedRetry { get; set; }

    /// <summary>
    /// Optional run duration for the projected path, formatted via
    /// <c>StatusMappers.DurationToText</c> (sub-ms hides the segment).
    /// </summary>
    public TimeSpan? ProjectedElapsed { get; set; }

    /// <summary>
    /// Default-on skill-freshness pill source (#384). When set, the footer
    /// appends the aggregate <c>skills ●N changed</c> segment, re-derived only
    /// when the model's <see cref="SkillFreshnessModel.Revision" /> moves — so
    /// <c>/skills refresh</c> / <c>/skills update</c> update the pill in place
    /// and a clean snapshot costs the row zero cells. Null (default) on hosts
    /// that do not seed skills — the row is byte-identical to before.
    /// </summary>
    public SkillFreshnessModel? ProjectedSkills
    {
        get => _projectedSkills;
        set
        {
            if (!ReferenceEquals(_projectedSkills, value))
            {
                _projectedSkills = value;
                _skillsRevision = -1;
            }
        }
    }

    private SkillFreshnessModel? _projectedSkills;
    private SkillFreshnessSummary? _skillsSummary;
    private int _skillsRevision = -1;

    /// <summary>Feeds the projected retry slot from attempt counters.</summary>
    public void SetProjectedRetry(int attempt, int maxAttempts, int secondsRemaining) =>
        ProjectedRetry = RetryCountdown.Line(attempt, maxAttempts, secondsRemaining);

    private UiState? _projectedCacheState;
    private string? _projectedCacheRetry;
    private TimeSpan? _projectedCacheElapsed;
    private SkillFreshnessSummary? _projectedCacheSkills;
    private int _projectedCacheContextUsed;
    private int _projectedCacheContextWindow;
    private readonly StatusSeg[] _projectedCache = new StatusSeg[StatusProjectorPanel.MaxSegments];
    private int _projectedCacheCount;

    /// <summary>
    /// Aggregate freshness pill for the current model revision — recomputed
    /// only on a revision bump, never per frame (the footer is the hottest
    /// paint path; ENG5/ENG12 keep it allocation-free on steady frames).
    /// </summary>
    private SkillFreshnessSummary? SkillsSummary()
    {
        var model = _projectedSkills;
        if (model is null)
        {
            return null;
        }

        int revision = model.Revision;
        if (revision != _skillsRevision)
        {
            _skillsSummary = SkillFreshnessAggregate.Of(model.GetEntries());
            _skillsRevision = revision;
        }

        return _skillsSummary;
    }

    /// <summary>
    /// Cached projection: <see cref="UiState"/> snapshots are immutable, so a
    /// steady frame reuses the last row (zero-alloc); only the spinner slot
    /// above it is tick-dependent. Invalidated on snapshot/retry/elapsed/skills
    /// change.
    /// </summary>
    private int ProjectProjected(
        UiState state, Span<StatusSeg> target, TimeSpan? elapsedOverride = null, int contextUsed = 0, int contextWindow = 0)
    {
        string? retry = ProjectedRetry;
        TimeSpan? elapsed = elapsedOverride ?? ProjectedElapsed;
        var skills = SkillsSummary();
        if (!ReferenceEquals(_projectedCacheState, state)
            || _projectedCacheRetry != retry
            || _projectedCacheElapsed != elapsed
            || !ReferenceEquals(_projectedCacheSkills, skills)
            || _projectedCacheContextUsed != contextUsed
            || _projectedCacheContextWindow != contextWindow)
        {
            _projectedCacheCount = StatusProjectorPanel.BuildSegments(
                state, _projectedCache, retry, elapsed, skills, contextUsed, contextWindow);
            _projectedCacheState = state;
            _projectedCacheRetry = retry;
            _projectedCacheElapsed = elapsed;
            _projectedCacheSkills = skills;
            _projectedCacheContextUsed = contextUsed;
            _projectedCacheContextWindow = contextWindow;
        }

        _projectedCache.AsSpan(0, _projectedCacheCount).CopyTo(target);
        return _projectedCacheCount;
    }

    /// <summary>Frame tick source — incremented once per paint by the pipeline.</summary>
    public long Tick { get; private set; }

    /// <summary>Deterministic test seam: when set, every paint reads this tick instead of advancing.</summary>
    internal long? FixedTick { get; set; }

    /// <summary>
    /// ENG5 background animation clock (issue #276): when set, paints read the
    /// clock's wall-clock tick (~10 Hz) instead of incrementing per paint, so
    /// the spinner/reactions animate on steady time rather than frame count.
    /// Null (default) keeps the legacy per-paint increment — existing hosts
    /// and snapshots paint byte-identically. The interactive host attaches it;
    /// see CellForgeModule ownership notes.
    /// </summary>
    public Harbor.Ui.Framework.Rendering.AnimationClock? AnimationClock { get; set; }

    /// <summary>
    /// Animation debt for the frame-loop heartbeat (#170): a reaction is armed
    /// or the mood latch is live. The bridge polls this (same assembly).
    /// A footer that never paints stays quiet — its director never arms.
    /// </summary>
    internal bool IsMascotAnimating =>
        WindowFocused && !MotionPreference.ReducedMotion && _director.HasActiveAnimation;

    /// <summary>Monotonic wall-clock ms supplied by the host frame loop (-1 in tests).</summary>
    public long NowMs { get; set; } = -1;

    /// <summary>Terminal window focus — idle micro-motion parks while unfocused.</summary>
    public bool WindowFocused { get; set; } = true;

    /// <summary>Heartbeat debt from the status-accent mode crossfade.</summary>
    public bool IsAnimating => WindowFocused && !MotionPreference.ReducedMotion && _modeFlipMs != long.MinValue;

    /// <summary>
    /// True when a visible, focused footer mascot is idle and owes its rare
    /// slow-clock blink. The host arms a slow timer for this instead of keeping
    /// fast frames alive.
    /// </summary>
    public bool WantsIdleMicroMotion
    {
        get
        {
            if (!MascotEnabled || !FooterMascotEnabled || !ShowChrome || !WindowFocused || MotionPreference.ReducedMotion || Rect.Width < MascotMinWidth)
            {
                return false;
            }

            StatusBarMode mode = ResolveMode(ProjectedState, Vm);
            return mode == StatusBarMode.Idle && !_director.HasActiveAnimation;
        }
    }

    /// <summary>
    /// Milliseconds until the next slow-clock mascot frame boundary (blink
    /// start or end). Keeps the idle timer asleep between rare blinks.
    /// </summary>
    public int IdleMicroMotionDelayMs
    {
        get
        {
            if (NowMs < 0)
            {
                return 500;
            }

            const int slotMs = 500;
            long inSlot = NowMs % slotMs;
            long slot = (NowMs / slotMs) & 7;
            long slotsUntil = slot == 0 ? 1 : 8 - slot;
            return (int)Math.Clamp(slotsUntil * slotMs - inSlot, 1, 4 * slotMs);
        }
    }

    /// <summary>
    /// Panel chrome (input⇄status zone separation): when true, the row sits on
    /// the theme Panel surface so the footer reads as its own zone against the
    /// default-background feed. False by default — legacy paint is
    /// byte-identical (goldens). The interactive host enables it; see CellForgeModule.
    /// </summary>
    public bool ShowChrome { get; set; }

    /// <summary>
    /// The status chrome is background-only (single-row footer), so the
    /// content is the whole rect — stated explicitly so a future frame that
    /// reserves cells must update this contract, not its callers.
    /// </summary>
    public override Rect ContentRect => Rect;

    public override void Paint(ScreenBuffer buffer)
    {
        // ENG5: a background AnimationClock (when attached) owns the tick, so
        // animation timing survives skipped frames; otherwise legacy per-paint.
        Tick = FixedTick ?? AnimationClock?.Tick ?? Tick + 1;
        if (Rect.Width <= 2 || Rect.Height <= 0)
        {
            return;
        }

        // Clear the whole rect (every row) before painting: a status panel
        // taller than one row must not leave stale caller/panel cells under
        // the single status line.
        buffer.Fill(Rect, CanvasCell());
        if (ShowChrome)
        {
            PanelChrome.FillPanelBackground(buffer, Rect);
        }

        // Smooth state transition: on a mode flip (running ⇄ approval-wait ⇄
        // compaction …) crossfade the whole row in over the HDS micro fade.
        // CF-D-002: the projected path derives the mode from UiState.Chat.Status.
        bool reduced = MotionPreference.ReducedMotion;
        UiState? projected = ProjectedState;
        StatusBarMode effectiveMode = ResolveMode(projected, Vm);
        byte mode = (byte)effectiveMode;
        if (!_modeSeen)
        {
            _lastMode = mode;
            _modeSeen = true;
        }
        else if (mode != _lastMode)
        {
            _lastMode = mode;
            _modeFlipMs = reduced || !WindowFocused
                ? long.MinValue
                : PanelFx.ResolveNowMs(NowMs, Tick);
        }

        TimeSpan? elapsed = ProjectedElapsed;
        if (effectiveMode is StatusBarMode.Running or StatusBarMode.Compacting or StatusBarMode.AwaitingApproval)
        {
            if (NowMs >= 0)
            {
                if (_lastElapsedMode == StatusBarMode.Idle || _runStartedMs == long.MinValue)
                {
                    _runStartedMs = NowMs;
                }

                long elapsedSeconds = Math.Max(0, (NowMs - _runStartedMs) / 1000);
                elapsed ??= TimeSpan.FromSeconds(elapsedSeconds);
            }
        }
        else
        {
            _runStartedMs = long.MinValue;
        }

        _lastElapsedMode = effectiveMode;

        int contextUsed = 0;
        int contextWindow = 0;
        if (Vm.TryGetContextTokens(out int usedTokens) && Vm.ContextWindow > 0)
        {
            contextUsed = usedTokens;
            contextWindow = Vm.ContextWindow;
        }

        int n;
        if (projected is not null)
        {
            n = ProjectProjected(projected, _compose.AsSpan(1), elapsed, contextUsed, contextWindow);
        }
        else
        {
            n = Vm.BuildSegments(_compose.AsSpan(1));
            if (n > 0 && Vm.Mode is StatusBarMode.Running or StatusBarMode.Idle)
            {
                for (int i = n; i >= 2; i--)
                {
                    _compose[i + 1] = _compose[i];
                }

                _compose[2] = new StatusSeg(
                    Vm.Mode == StatusBarMode.Running ? "running" : "idle",
                    Vm.Mode == StatusBarMode.Running ? StatusAccent.Accent : StatusAccent.Dim,
                    FixedPriority: true);
                n++;
            }

            if (elapsed.HasValue)
            {
                long ticks = elapsed.Value.Ticks;
                string elapsedText;
                if (_elapsedTicksCache != ticks)
                {
                    elapsedText = StatusProjectorPanel.FormatElapsed(elapsed.Value);
                    _elapsedTicksCache = ticks;
                    _elapsedTextCache = elapsedText;
                }
                else
                {
                    elapsedText = _elapsedTextCache ?? string.Empty;
                }

                if (!string.IsNullOrEmpty(elapsedText) && n < _compose.Length - 2)
                {
                    _compose[1 + n] = new StatusSeg(elapsedText, StatusAccent.Dim, FixedPriority: false);
                    n++;
                }
            }

            if (contextWindow > 0 && n < _compose.Length - 2)
            {
                int pct = ContextUsage.PercentUsed(contextUsed, contextWindow);
                if (_ctxPctCache != pct || _ctxPctText is null)
                {
                    _ctxPctText = "ctx " + pct.ToString(System.Globalization.CultureInfo.InvariantCulture) + "%";
                    _ctxPctCache = pct;
                }

                _compose[1 + n] = new StatusSeg(_ctxPctText, StatusAccent.Dim, FixedPriority: false);
                n++;
            }
        }

        int total = n + 1;

        SpinnerRhythm? rhythm = StatusProjectorPanel.MapRhythm(effectiveMode);

        if (rhythm is null)
        {
            ShiftLeft(n); // drop the reserved slot
            total = n;
        }
        else
        {
            long spinTick = reduced ? 0 : Tick;
            _compose[0] = new StatusSeg(SpinnerStrip.FrameString(spinTick, rhythm.Value), StatusAccent.Accent, FixedPriority: true);
        }

        bool footerMascot = MascotEnabled && FooterMascotEnabled
            && Rect.Width >= (ShowChrome ? MascotMinWidth : MascotLegacyMinWidth);
        string? mascot = null;
        var mascotStyle = ChatPalette.Dim;
        if (footerMascot)
        {
            // Footer mode: the footer owns the one-shot event signal.
            MascotReaction signal = Vm.ConsumeMascotSignal();
            if (FooterPack.IsThreeD)
            {
                if (!reduced && signal != MascotReaction.None)
                {
                    _director.Notify(signal, Tick);
                    _footerSignalState = MascotStateMap.FromReaction(signal);
                    _footerSignalFramesLeft = MascotDirector.ReactionFrames;
                }

                MascotMood mood = reduced
                    ? _director.Advance(Vm, effectiveMode, 0)
                    : _director.Advance(Vm, effectiveMode, Tick);
                bool reconnecting = SyncFooterRetryReconnecting();
                MascotVisualState state = MascotStateMap.FromMood(mood, effectiveMode, reconnecting);
                if (_footerSignalState is { } reactionState && _footerSignalFramesLeft > 0)
                {
                    state = reactionState;
                    _footerSignalFramesLeft--;
                    if (_footerSignalFramesLeft == 0)
                    {
                        _footerSignalState = null;
                    }
                }

                mascot = FooterColorMode == MascotColorMode.Ascii
                    ? MascotCandidates.FooterAsciiGlyph(FooterPack.ThreeDCandidate, state)
                    : MascotCandidates.FooterGlyph(FooterPack.ThreeDCandidate, state);
                mascotStyle = state switch
                {
                    MascotVisualState.Error or MascotVisualState.Reconnecting => new CellStyle(ChatPalette.Error),
                    MascotVisualState.Approval => new CellStyle(ChatPalette.Warning),
                    MascotVisualState.Success => new CellStyle(ChatPalette.Success),
                    _ => ChatPalette.Dim,
                };
            }
            else if (!FooterPack.IsBuiltIn)
            {
                long glyphMs = reduced ? 0 : (NowMs >= 0 ? NowMs : Tick * 80);
                mascot = FooterPack.FooterGlyphAt(glyphMs);
            }
            else if (reduced)
            {
                MascotMood mood = _director.Advance(Vm, effectiveMode, 0);
                mascot = AmbientMascot.Frame(0, mood);
            }
            else
            {
                if (signal != MascotReaction.None)
                {
                    _director.Notify(signal, Tick);
                }

                MascotMood mood = _director.Advance(Vm, effectiveMode, Tick);
                if (_director.TryReactionFrame(Tick, out MascotReaction active, out int ridx))
                {
                    mascot = AmbientMascot.ReactionFramesOf(active)[ridx];
                    mascotStyle = MascotDirector.ReactionStyle(active);
                }
                else if (NowMs >= 0 && ShowChrome && mood == MascotMood.Idle)
                {
                    mascot = AmbientMascot.IdleMicroFrame(NowMs);
                }
                else
                {
                    mascot = AmbientMascot.Frame(Tick, mood);
                }
            }
        }

        string shellHintText = string.Empty;
        bool showShellHint = false;
        if (ShellHint.Length > 0 && Rect.Width >= 28)
        {
            shellHintText = PanelChrome.FitOverlayText(ShellHint, Math.Max(1, Rect.Width / 3));
            int hintCells = UnicodeWidth.Width(shellHintText) + 2;
            if (hintCells < Rect.Width - 8)
            {
                showShellHint = true;
                mascot = null;
            }
        }

        Span<StatusSeg> span = _compose;
        int hintReserve = showShellHint ? UnicodeWidth.Width(shellHintText) + 2 : 0;
        int budget = Rect.Width - 1 - hintReserve - (mascot is null ? 0 : AmbientMascot.Width(mascot) + MascotGap);
        TruncateModelSegment(span[..total], rhythm is null ? 0 : 1, budget);
        int kept = StatusBarLayout.Fit(span[..total], budget);
        StatusBarWidget.Paint(buffer, new Rect(Rect.X, Rect.Y, Rect.Width, 1), span[..kept]);

        if (mascot is not null)
        {
            buffer.SetText(Rect.Right - mascot.Length, Rect.Y, mascot, mascotStyle);
        }

        if (showShellHint)
        {
            buffer.SetText(Rect.Right - hintReserve + 1, Rect.Y, shellHintText, ChatPalette.Dim);
        }

        if (ShowChrome)
        {
            // Every painted cell — segment gaps and mascot included — shares the
            // status chrome surface, so no default-background seams appear.
            var panelBg = PanelChrome.PanelBackground;
            for (int x = Rect.X; x < Rect.Right; x++)
            {
                Cell cell = buffer.Get(x, Rect.Y);
                if (cell.Width == Cell.WSkip)
                {
                    continue;
                }

                buffer.SetStyleAt(x, Rect.Y, new CellStyle(cell.Style.Fg, panelBg, cell.Style.Attrs));
            }
        }

        long flip = _modeFlipMs;
        bool rowCrossfading = false;
        if (flip != long.MinValue)
        {
            if (reduced || !WindowFocused)
            {
                _modeFlipMs = long.MinValue;
            }
            else
            {
                long nowMs = PanelFx.ResolveNowMs(NowMs, Tick);
                if (nowMs > flip)
                {
                    double ramp = PanelFx.AccentRampMs(flip, nowMs);
                    if (ramp >= 1.0)
                    {
                        _modeFlipMs = long.MinValue;
                    }
                    else
                    {
                        PanelFx.BlendRegion(buffer, new Rect(Rect.X, Rect.Y, Rect.Width, 1), ramp);
                        rowCrossfading = true;
                    }
                }
            }
        }

        // Mascot-region crossfades (mascot-brand T1/T3) — skipped while the
        // whole-row mode crossfade already covers them; the reaction overlay
        // wins over the mood crossfade while it owns the cells.
        if (!rowCrossfading && mascot is not null && !reduced)
        {
            var mascotRect = new Rect(Rect.Right - mascot.Length, Rect.Y, mascot.Length, 1);
            if (!_director.BlendReaction(buffer, mascotRect, Tick))
            {
                _ = _director.BlendMoodCrossfade(buffer, mascotRect, Tick);
            }
        }
    }

    private bool SyncFooterRetryReconnecting()
    {
        string? retry = Vm.Retry;
        if (string.IsNullOrEmpty(retry))
        {
            _footerRetrySource = null;
            _footerRetryReconnecting = false;
            return false;
        }

        if (!string.Equals(retry, _footerRetrySource, StringComparison.Ordinal))
        {
            _footerRetrySource = retry;
            _footerRetryReconnecting = retry.Contains("reconnecting", StringComparison.OrdinalIgnoreCase);
        }

        return _footerRetryReconnecting;
    }

    private void TruncateModelSegment(Span<StatusSeg> segments, int modelIndex, int budget)
    {
        if ((uint)modelIndex >= (uint)segments.Length || budget <= 0)
        {
            return;
        }

        string model = segments[modelIndex].Text;
        if (string.IsNullOrEmpty(model))
        {
            return;
        }

        int modelWidth = UnicodeWidth.Width(model.AsSpan());
        if (modelWidth <= 1)
        {
            return;
        }

        int total = StatusBarLayout.TotalWidth(segments);
        if (total <= budget)
        {
            return;
        }

        int maxModel = Math.Max(1, budget - (total - modelWidth));
        if (maxModel >= modelWidth)
        {
            return;
        }

        string cut;
        if (_modelTruncMaxCells != maxModel || !string.Equals(_modelTruncSource, model, StringComparison.Ordinal))
        {
            cut = UnicodeTruncation.Truncate(model, maxModel, UnicodeTruncation.Ellipsis);
            _modelTruncSource = model;
            _modelTruncMaxCells = maxModel;
            _modelTruncResult = cut;
        }
        else
        {
            cut = _modelTruncResult ?? string.Empty;
        }

        if (cut.Length > 0)
        {
            segments[modelIndex] = new StatusSeg(cut, segments[modelIndex].Accent, segments[modelIndex].FixedPriority);
        }
    }

    private void ShiftLeft(int count)
    {
        for (int i = 0; i < count; i++)
        {
            _compose[i] = _compose[i + 1];
        }
    }

    private static Cell CanvasCell() =>
        Cell.From(new Rune(' '), new CellStyle(bg: ChatPalette.Bg));
}
