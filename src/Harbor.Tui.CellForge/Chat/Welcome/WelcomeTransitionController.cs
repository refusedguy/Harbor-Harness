using Harbor.Tui.CellForge.Effects;
using Harbor.Tui.CellForge.Streaming;
using Harbor.Tui.CellForge.Widgets;
using EngineCells = Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Welcome;

/// <summary>
/// Rectangles the welcome-to-workspace reveal choreographs: the welcome logo
/// and card, the workspace composer card the card fades into, and the
/// workspace sidebar, status row and bottom mascot dock.
/// </summary>
public readonly record struct WelcomeTransitionLayout(
    Rect WelcomeLogo,
    Rect WelcomeCard,
    Rect WorkspaceComposer,
    Rect Sidebar,
    Rect Status,
    Rect Mascot)
{
    /// <summary>True when the workspace paints a docked mascot panel.</summary>
    public bool HasMascot => Mascot.Width > 0 && Mascot.Height > 0;

    /// <summary>Builds the layout from the solved workspace screen and welcome overlay.</summary>
    public static WelcomeTransitionLayout From(ChatScreen screen, WelcomeOverlayLayout welcome)
    {
        ArgumentNullException.ThrowIfNull(screen);
        return new WelcomeTransitionLayout(
            welcome.Logo,
            welcome.Card,
            screen.Composer.Rect,
            screen.Sidebar?.Rect ?? default,
            screen.Status.Rect,
            screen.Mascot?.Rect ?? default);
    }
}

/// <summary>
/// 600-900 ms soft reveal from the welcome stage into the workspace. The
/// welcome frame is captured once into the reusable <see cref="SnapshotCrossfade"/>
/// buffer; one pre-diff effect dissolves the scene to the workspace canvas,
/// fades/morphs the welcome card into the composer card, slides and fades the
/// sidebar and status in, and keeps the selected mascot visible in the sidebar
/// dock throughout. Reduced motion performs an immediate static swap with no
/// active effect. Resize cancels the reveal back to the plain workspace frame.
/// </summary>
public sealed class WelcomeTransitionController
{
    /// <summary>Shortest animated reveal in milliseconds.</summary>
    public const int MinDurationMs = 600;

    /// <summary>Longest animated reveal in milliseconds.</summary>
    public const int MaxDurationMs = 900;

    /// <summary>Default reveal duration in milliseconds.</summary>
    public const int DefaultDurationMs = 750;

    /// <summary>Reduced-motion transition duration: an immediate static swap.</summary>
    public const int ReducedMotionDurationMs = 0;


    private readonly SnapshotCrossfade _crossfade = new(DefaultDurationMs, Ease.SineInOut, Pattern.Dissolve, seed: 0x5745u);
    private readonly TransitionEffect _effect;
    private EffectBatch? _batch;
    private EffectKey _key;
    private bool _active;
    private float _durationMs = DefaultDurationMs;

    /// <summary>Creates an idle controller with its reusable snapshot buffer.</summary>
    public WelcomeTransitionController()
    {
        _effect = new TransitionEffect(this);
    }

    /// <summary>True while reveal frames are still being applied.</summary>
    public bool IsActive
    {
        get
        {
            if (_active && _effect.Done)
            {
                Finish();
            }

            return _active;
        }
    }

    /// <summary>True after a reveal ran to completion (false when cancelled before starting).</summary>
    public bool Completed { get; private set; }

    /// <summary>True when the last <see cref="Begin(ScreenSession, WelcomeTransitionLayout, bool, float?)"/> was reduced motion.</summary>
    public bool LastWasReducedMotion { get; private set; }

    /// <summary>Effective duration of the active or last reveal; 0 for reduced motion.</summary>
    public float DurationMs => _durationMs;

    /// <summary>Elapsed time of the active reveal in milliseconds.</summary>
    public float ElapsedMs => _crossfade.Timer.ElapsedMs;

    /// <summary>Raw progress of the active reveal in 0..1.</summary>
    public float Progress => _crossfade.Timer.Progress;

    /// <summary>Ease-in-out progress of the active reveal in 0..1.</summary>
    public float EasedProgress => _crossfade.Timer.Alpha;

    /// <summary>Reusable crossfade whose snapshot buffer survives transitions.</summary>
    internal SnapshotCrossfade Crossfade => _crossfade;

    /// <summary>Reusable snapshot buffer (same instance across transitions).</summary>
    internal EngineCells.ScreenBuffer Snapshot => _crossfade.Snapshot;

    /// <summary>Clamps a requested reveal duration into the 600-900 ms window.</summary>
    public static float ClampDuration(float requestedMs) =>
        Math.Clamp(requestedMs, MinDurationMs, MaxDurationMs);

    /// <summary>
    /// Starts a reveal from the last painted welcome frame held in
    /// <see cref="ScreenSession.Back"/> into the workspace frame already
    /// painted into the session.
    /// </summary>
    public bool Begin(
        ScreenSession session,
        WelcomeTransitionLayout layout,
        bool reducedMotion,
        float? durationMs = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        return Begin(session, session.Back, layout, reducedMotion, durationMs);
    }

    /// <summary>
    /// Starts a reveal from an explicit welcome snapshot buffer. Reduced
    /// motion cancels any active reveal and completes immediately without
    /// registering an effect; otherwise the snapshot is copied into the
    /// reusable buffer and one effect is added to <see cref="ScreenSession.PreDiffEffects"/>.
    /// </summary>
    public bool Begin(
        ScreenSession session,
        EngineCells.ScreenBuffer welcomeSnapshotSource,
        WelcomeTransitionLayout layout,
        bool reducedMotion,
        float? durationMs = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(welcomeSnapshotSource);
        Cancel(session);

        LastWasReducedMotion = reducedMotion;
        _durationMs = reducedMotion ? ReducedMotionDurationMs : ClampDuration(durationMs ?? DefaultDurationMs);
        _crossfade.Timer.Ease = Ease.SineInOut;
        _crossfade.Timer.Reset(_durationMs);
        _effect.Reset();
        if (reducedMotion)
        {
            _active = false;
            Completed = true;
            return false;
        }

        _crossfade.Capture(welcomeSnapshotSource);
        Completed = false;
        _active = true;
        _batch = session.PreDiffEffects;
        _key = _batch.Add(_effect);
        return true;
    }

    /// <summary>Cancels an active reveal (for example on resize) and removes its effect.</summary>
    public void Cancel(ScreenSession? session = null)
    {
        if (_key.IsValid)
        {
            EffectBatch? batch = _batch ?? session?.PreDiffEffects;
            batch?.Remove(_key);
        }

        _batch = null;
        _key = default;
        _active = false;
        Completed = false;
        _effect.Reset();
    }

    private void Finish()
    {
        _active = false;
        _batch = null;
        _key = default;
        Completed = true;
    }

    private void ProcessFrame(float deltaMs, EngineCells.ScreenBuffer buffer, EngineCells.Rect area)
    {
        if (!_active)
        {
            return;
        }

        _crossfade.Timer.Process(deltaMs);
        float p = _crossfade.Timer.Alpha;
        EngineCells.ScreenBuffer snapshot = _crossfade.Snapshot;
        BlendSnapshot(buffer, snapshot, area, p);
        if (p < 1f)
        {
            WideCellGuard.Repair(buffer, area);
        }

        if (_crossfade.Timer.Done)
        {
            Finish();
        }
    }

    private void BlendSnapshot(EngineCells.ScreenBuffer buffer, EngineCells.ScreenBuffer snapshot, EngineCells.Rect area, float p)
    {
        EngineCells.Rect clipped = area.Intersect(new EngineCells.Rect(0, 0, snapshot.Cols, snapshot.Rows));
        if (clipped.Width <= 0 || clipped.Height <= 0)
        {
            return;
        }

        uint bgRaw = ChatPalette.Bg.Value;
        EngineCells.Cell blank = EngineCells.Cell.FromRaw(' ', bgRaw, bgRaw, 0, EngineCells.Cell.Narrow);
        // Overlap the welcome fade-out (0–55%) with the workspace reveal
        // (25–100%) so the canvas never sits empty between them.
        float welcomeFade = Phase(p, 0f, 0.55f);
        float workspaceFade = Phase(p, 0.25f, 1f);
        for (int y = clipped.Y; y < clipped.Bottom; y++)
        {
            for (int x = clipped.X; x < clipped.Right; x++)
            {
                ref EngineCells.Cell dest = ref buffer.At(x, y);
                if (dest.Width == EngineCells.Cell.WSkip)
                {
                    continue;
                }

                EngineCells.Cell snap = SnapshotCell(snapshot, x, y);
                EngineCells.Cell result = MixCell(in snap, in blank, welcomeFade);
                if (workspaceFade > 0f)
                {
                    EngineCells.Cell workspaceCell = dest;
                    result = MixCell(in result, in workspaceCell, workspaceFade);
                }

                dest = result;
            }
        }
    }

    private static float Phase(float p, float start, float end)
    {
        if (end <= start)
        {
            return p >= end ? 1f : 0f;
        }

        return Math.Clamp((p - start) / (end - start), 0f, 1f);
    }

    private static EngineCells.Cell SnapshotCell(EngineCells.ScreenBuffer snapshot, int x, int y) =>
        x >= 0 && y >= 0 && x < snapshot.Cols && y < snapshot.Rows
            ? snapshot.Get(x, y)
            : EngineCells.Cell.Blank;

    private static EngineCells.Cell MixCell(in EngineCells.Cell from, in EngineCells.Cell to, float local)
    {
        if (local <= 0f) return from;
        if (local >= 1f) return to;
        EngineCells.Cell source = local < 0.5f ? from : to;
        bool fromBlank = from.Rune == 0x20;
        bool toBlank = to.Rune == 0x20;
        uint fromFg = fromBlank ? from.Bg : from.Fg;
        uint toFg = toBlank ? to.Bg : to.Fg;
        uint fg = BlendColor(fromFg, toFg, local);
        uint bg = BlendColor(from.Bg, to.Bg, local);
        return EngineCells.Cell.FromRaw(source.Rune, fg, bg, source.Flags, source.Width);
    }

    private static uint BlendColor(uint fromRaw, uint toRaw, float t)
    {
        var from = EngineCells.PackedColor.FromRaw(fromRaw);
        var to = EngineCells.PackedColor.FromRaw(toRaw);
        if (t <= 0f) return fromRaw;
        if (t >= 1f) return toRaw;
        if (!from.IsRgb && !to.IsRgb)
        {
            return t >= 0.5f ? toRaw : fromRaw;
        }

        if (!from.IsRgb)
        {
            return toRaw;
        }

        if (!to.IsRgb)
        {
            return fromRaw;
        }

        (byte fr, byte fg, byte fb) = from.RgbChannels;
        (byte tr, byte tg, byte tb) = to.RgbChannels;
        byte r = (byte)MathF.Round(fr + ((tr - fr) * t));
        byte g = (byte)MathF.Round(fg + ((tg - fg) * t));
        byte b = (byte)MathF.Round(fb + ((tb - fb) * t));
        return EngineCells.PackedColor.Rgb(r, g, b).Value;
    }

    private sealed class TransitionEffect : Effect
    {
        private readonly WelcomeTransitionController _owner;

        public TransitionEffect(WelcomeTransitionController owner)
            : base(default)
        {
            _owner = owner;
        }

        public override bool Done => _owner._crossfade.Timer.Done;

        public override void Process(float deltaMs, EngineCells.ScreenBuffer buffer, EngineCells.Rect area) =>
            _owner.ProcessFrame(deltaMs, buffer, area);

        public override void Reset() => _owner._crossfade.Timer.Reset(_owner._durationMs);
    }
}
