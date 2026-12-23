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
    private WelcomeTransitionLayout _layout;
    private float _durationMs = DefaultDurationMs;
    private uint[] _softTop = [];
    private uint[] _softBottom = [];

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
        _layout = layout;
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
        SoftenBackground();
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
            RevealComposerCard(buffer, snapshot, p);
            RevealCardGhost(buffer, snapshot, p);
            RevealSidebar(buffer, snapshot, p);
            RevealStatus(buffer, snapshot, p);
            WideCellGuard.Repair(buffer, area);
        }

        if (_crossfade.Timer.Done)
        {
            Finish();
        }
    }

    private void RevealComposerCard(EngineCells.ScreenBuffer buffer, EngineCells.ScreenBuffer snapshot, float p)
    {
        Rect rect = _layout.WorkspaceComposer;
        if (rect.Width <= 0 || rect.Height <= 0)
        {
            return;
        }

        float reveal = Phase(p, 0.10f, 0.95f);
        float weight = 1f - reveal;
        if (weight <= 0f)
        {
            return;
        }

        EngineCells.Rect clipped = Clip(rect, buffer.Cols, buffer.Rows);
        for (int y = clipped.Y; y < clipped.Bottom; y++)
        {
            for (int x = clipped.X; x < clipped.Right; x++)
            {
                ref EngineCells.Cell dest = ref buffer.At(x, y);
                EngineCells.Cell from = SnapshotCell(snapshot, x, y);
                EngineCells.Cell to = dest;
                dest = MixCell(in from, in to, weight);
            }
        }
    }

    private void RevealCardGhost(EngineCells.ScreenBuffer buffer, EngineCells.ScreenBuffer snapshot, float p)
    {
        Rect source = _layout.WelcomeCard;
        Rect target = _layout.WorkspaceComposer;
        if (source.Width <= 0 || source.Height <= 0 || target.Width <= 0 || target.Height <= 0)
        {
            return;
        }

        float opacity = 1f - Phase(p, 0.12f, 0.82f);
        if (opacity <= 0f)
        {
            return;
        }

        float t = Phase(p, 0.12f, 0.82f);
        Rect dest = LerpRect(source, target, t);
        if (dest.Width <= 0 || dest.Height <= 0)
        {
            return;
        }

        EngineCells.Rect clipped = Clip(dest, buffer.Cols, buffer.Rows);
        for (int y = clipped.Y; y < clipped.Bottom; y++)
        {
            int sy = source.Y + Math.Clamp(((y - dest.Y) * source.Height) / Math.Max(1, dest.Height), 0, source.Height - 1);
            for (int x = clipped.X; x < clipped.Right; x++)
            {
                int sx = source.X + Math.Clamp(((x - dest.X) * source.Width) / Math.Max(1, dest.Width), 0, source.Width - 1);
                if (sx >= snapshot.Cols || sy >= snapshot.Rows)
                {
                    continue;
                }

                ref EngineCells.Cell destCell = ref buffer.At(x, y);
                EngineCells.Cell ghost = snapshot.Get(sx, sy);
                float amount = opacity * 0.85f;
                if (amount <= 0f)
                {
                    continue;
                }

                destCell = MixCell(in destCell, in ghost, amount);
            }
        }
    }

    private void RevealSidebar(EngineCells.ScreenBuffer buffer, EngineCells.ScreenBuffer snapshot, float p)
    {
        Rect rect = _layout.Sidebar;
        if (rect.Width <= 0 || rect.Height <= 0)
        {
            return;
        }

        float reveal = Phase(p, 0.15f, 0.95f);
        if (reveal >= 1f)
        {
            return;
        }

        int offset = (int)MathF.Round((1f - reveal) * rect.Width);
        SlideAndFade(buffer, snapshot, rect, offset, 0, reveal);
    }

    private void RevealStatus(EngineCells.ScreenBuffer buffer, EngineCells.ScreenBuffer snapshot, float p)
    {
        Rect rect = _layout.Status;
        if (rect.Width <= 0 || rect.Height <= 0)
        {
            return;
        }

        float reveal = Phase(p, 0.25f, 1f);
        if (reveal >= 1f)
        {
            return;
        }

        int offset = (int)MathF.Round((1f - reveal) * rect.Width);
        SlideAndFade(buffer, snapshot, rect, offset, 0, reveal);
    }

    private static void SlideAndFade(
        EngineCells.ScreenBuffer buffer,
        EngineCells.ScreenBuffer snapshot,
        Rect rect,
        int dx,
        int dy,
        float reveal)
    {
        EngineCells.Rect clipped = Clip(rect, buffer.Cols, buffer.Rows);
        if (clipped.Width <= 0 || clipped.Height <= 0)
        {
            return;
        }

        for (int y = clipped.Y; y < clipped.Bottom; y++)
        {
            for (int x = clipped.Right - 1; x >= clipped.X; x--)
            {
                int sx = x - dx;
                int sy = y - dy;
                ref EngineCells.Cell dest = ref buffer.At(x, y);
                EngineCells.Cell from = SnapshotCell(snapshot, x, y);
                if (sx < clipped.X || sx >= clipped.Right || sy < clipped.Y || sy >= clipped.Bottom)
                {
                    dest = from;
                    continue;
                }

                EngineCells.Cell shifted = buffer.Get(sx, sy);
                dest = MixCell(in from, in shifted, reveal);
            }
        }
    }

    private void BlendSnapshot(EngineCells.ScreenBuffer buffer, EngineCells.ScreenBuffer snapshot, EngineCells.Rect area, float p)
    {
        EngineCells.Rect clipped = Clip(area, buffer.Cols, buffer.Rows)
            .Intersect(new EngineCells.Rect(0, 0, snapshot.Cols, snapshot.Rows));
        if (clipped.Width <= 0 || clipped.Height <= 0)
        {
            return;
        }

        EngineCells.Rect mascot = _layout.HasMascot
            ? Clip(_layout.Mascot, buffer.Cols, buffer.Rows)
            : default;
        float mascotProgress = Phase(p, 0.45f, 0.90f);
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
                float local = mascot.Width > 0 && mascot.Height > 0 && x >= mascot.X && x < mascot.Right && y >= mascot.Y && y < mascot.Bottom
                    ? mascotProgress
                    : p;
                dest = MixCell(in snap, in dest, local);
            }
        }
    }

    private void SoftenBackground()
    {
        EngineCells.ScreenBuffer snapshot = _crossfade.Snapshot;
        int cols = snapshot.Cols;
        int rows = snapshot.Rows;
        int count = cols * rows;
        if (cols <= 0 || rows <= 0 || count <= 0)
        {
            return;
        }

        if (_softTop.Length < count)
        {
            _softTop = new uint[count];
            _softBottom = new uint[count];
        }

        uint bgRaw = ChatPalette.Bg.Value;
        for (int y = 0; y < rows; y++)
        {
            for (int x = 0; x < cols; x++)
            {
                int index = (y * cols) + x;
                EngineCells.Cell cell = snapshot.Get(x, y);
                if (!IsSceneCell(cell))
                {
                    _softTop[index] = uint.MaxValue;
                    _softBottom[index] = uint.MaxValue;
                    continue;
                }

                _softTop[index] = ResolveCellColor(cell.Fg, bgRaw);
                _softBottom[index] = cell.Rune == 0x2584
                    ? ResolveCellColor(cell.Fg, bgRaw)
                    : ResolveCellColor(cell.Bg, bgRaw);
                if (cell.Rune == 0x2584)
                {
                    _softTop[index] = ResolveCellColor(cell.Bg, bgRaw);
                }
            }
        }

        const int radius = 2;
        for (int y = 0; y < rows; y++)
        {
            for (int x = 0; x < cols; x++)
            {
                EngineCells.Cell cell = snapshot.Get(x, y);
                if (!IsSceneCell(cell))
                {
                    continue;
                }

                int sr = 0, sg = 0, sb = 0, br = 0, bg = 0, bb = 0, samples = 0;
                for (int ny = Math.Max(0, y - radius); ny <= Math.Min(rows - 1, y + radius); ny++)
                {
                    for (int nx = Math.Max(0, x - radius); nx <= Math.Min(cols - 1, x + radius); nx++)
                    {
                        int ni = (ny * cols) + nx;
                        uint top = _softTop[ni];
                        uint bottom = _softBottom[ni];
                        if (top == uint.MaxValue || bottom == uint.MaxValue)
                        {
                            continue;
                        }

                        var tc = EngineCells.PackedColor.FromRaw(top);
                        var bc = EngineCells.PackedColor.FromRaw(bottom);
                        if (!tc.IsRgb || !bc.IsRgb)
                        {
                            continue;
                        }

                        (byte tr, byte tg, byte tb) = tc.RgbChannels;
                        (byte brc, byte bgc, byte bbc) = bc.RgbChannels;
                        sr += tr;
                        sg += tg;
                        sb += tb;
                        br += brc;
                        bg += bgc;
                        bb += bbc;
                        samples++;
                    }
                }

                if (samples <= 0)
                {
                    continue;
                }

                uint topColor = EngineCells.PackedColor.Rgb((byte)(sr / samples), (byte)(sg / samples), (byte)(sb / samples)).Value;
                uint bottomColor = EngineCells.PackedColor.Rgb((byte)(br / samples), (byte)(bg / samples), (byte)(bb / samples)).Value;
                uint softenedTop = SoftenColor(topColor, bgRaw);
                uint softenedBottom = SoftenColor(bottomColor, bgRaw);
                snapshot.At(x, y) = EngineCells.Cell.FromRaw(0x2580, softenedTop, softenedBottom, 0, EngineCells.Cell.Narrow);
            }
        }
    }

    private static bool IsSceneCell(in EngineCells.Cell cell) =>
        cell.Rune is 0x2580 or 0x2584;

    private static uint ResolveCellColor(uint raw, uint fallbackRaw)
    {
        var color = EngineCells.PackedColor.FromRaw(raw);
        if (color.IsRgb)
        {
            (byte r, byte g, byte b) = color.RgbChannels;
            return EngineCells.PackedColor.Rgb(r, g, b).Value;
        }

        return fallbackRaw;
    }

    private static uint SoftenColor(uint raw, uint bgRaw)
    {
        var color = EngineCells.PackedColor.FromRaw(raw);
        var background = EngineCells.PackedColor.FromRaw(bgRaw);
        if (!color.IsRgb)
        {
            return raw;
        }

        (byte r, byte g, byte b) = color.RgbChannels;
        (byte br, byte bg, byte bb) = background.IsRgb ? background.RgbChannels : ((byte)0, (byte)0, (byte)0);
        byte outR = (byte)((((r * 0.70f) + (br * 0.30f)) * 0.76f) + 0.5f);
        byte outG = (byte)((((g * 0.70f) + (bg * 0.30f)) * 0.76f) + 0.5f);
        byte outB = (byte)((((b * 0.70f) + (bb * 0.30f)) * 0.76f) + 0.5f);
        return EngineCells.PackedColor.Rgb(outR, outG, outB).Value;
    }

    private static float Phase(float p, float start, float end)
    {
        if (end <= start)
        {
            return p >= end ? 1f : 0f;
        }

        return Math.Clamp((p - start) / (end - start), 0f, 1f);
    }

    private static Rect LerpRect(Rect from, Rect to, float t)
    {
        int x = (int)MathF.Round(from.X + ((to.X - from.X) * t));
        int y = (int)MathF.Round(from.Y + ((to.Y - from.Y) * t));
        int w = (int)MathF.Round(from.Width + ((to.Width - from.Width) * t));
        int h = (int)MathF.Round(from.Height + ((to.Height - from.Height) * t));
        return new Rect(x, y, Math.Max(1, w), Math.Max(1, h));
    }

    private static EngineCells.Cell SnapshotCell(EngineCells.ScreenBuffer snapshot, int x, int y) =>
        x >= 0 && y >= 0 && x < snapshot.Cols && y < snapshot.Rows
            ? snapshot.Get(x, y)
            : EngineCells.Cell.Blank;

    private static EngineCells.Rect Clip(Rect rect, int cols, int rows)
    {
        int left = Math.Max(0, rect.X);
        int top = Math.Max(0, rect.Y);
        int right = Math.Min(cols, rect.Right);
        int bottom = Math.Min(rows, rect.Bottom);
        return right > left && bottom > top
            ? new EngineCells.Rect(left, top, right - left, bottom - top)
            : default;
    }

    private static EngineCells.Cell MixCell(in EngineCells.Cell from, in EngineCells.Cell to, float local)
    {
        if (local <= 0f) return from;
        if (local >= 1f) return to;
        EngineCells.Cell source = local < 0.5f ? from : to;
        uint fg = BlendColor(from.Fg, to.Fg, local);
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

        (byte fr, byte fg, byte fb) = from.IsRgb ? from.RgbChannels : ((byte)0, (byte)0, (byte)0);
        (byte tr, byte tg, byte tb) = to.IsRgb ? to.RgbChannels : ((byte)255, (byte)255, (byte)255);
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
