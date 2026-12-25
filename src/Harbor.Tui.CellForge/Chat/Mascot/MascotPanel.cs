using System.Globalization;
using System.Text;
using Harbor.Tui.CellForge;
using Harbor.Tui.CellForge.Brand;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.Rendering;
using Harbor.Ui.Framework.Rendering.Widgets;
using Harbor.Ui.Framework.State;
// #436: GlowRegion is engine-typed; the accent/rect convert exactly below.
using EngineCells = Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Mascot;

public sealed class MascotPanel : Panel
{
    public const string DefaultId = "chat.mascot";

    private readonly MascotDirector _director;
    private readonly SpringFx _entranceSpring = new(0.0);
    private readonly PostFxPipeline _postFx = new();
    private readonly GlowEffect _glow = new();
    private readonly SpeechBubble _bubble = new();
    private readonly BakedFramePlayer _bakedPlayer = new();
    private MascotPack? _bakedPack;
    private MascotVisualState _bakedState;
    private bool _bakedStateSeeded;
    private MascotPack _pack = MascotPack.BuiltIn;
    private MascotSurface? _threeD;
    private string? _cacheSource;
    private float _cacheRatio;
    private string? _retrySource;
    private bool _retryReconnecting;
    private MascotVisualState? _signalState;
    private int _signalFramesLeft;
    private bool _entranceArmed;
    private string _lastQuipText = string.Empty;
    private long _boopUntilMs = long.MinValue;
    private int _boopTicks;

    /// <summary>Creates a panel-mode mascot bound to <paramref name="status"/>.</summary>
    /// <param name="id">Panel id.</param>
    /// <param name="status">Status payload this mascot reads the phase from.</param>
    /// <param name="minWidth">Solver minimum width.</param>
    /// <param name="minHeight">Solver minimum height.</param>
    /// <param name="priority">Collapse priority.</param>
    /// <param name="timeProvider">
    /// Clock for the mood latch (#1026). Production leaves the default
    /// (<see cref="TimeProvider.System"/>); tests inject a manual clock so a
    /// latch assertion is a function of declared time, not runner speed —
    /// the same seam <see cref="MascotDirector"/> exposes (#1007).
    /// </param>
    public MascotPanel(string id, StatusViewModel status, int minWidth = AmbientMascot.PanelMinWidth, int minHeight = AmbientMascot.PanelRows, int priority = 4, TimeProvider? timeProvider = null)
        : base(id, new Size(minWidth, minHeight), priority)
    {
        Vm = status;
        _director = new MascotDirector(timeProvider: timeProvider);
    }

    public StatusViewModel Vm { get; }

    /// <summary>Baked mascot pack painted by this panel; built-in keeps the legacy cat.</summary>
    public MascotPack Pack
    {
        get => _pack;
        set
        {
            _pack = value ?? MascotPack.BuiltIn;
            if (_pack.IsThreeD)
            {
                Candidate = _pack.ThreeDCandidate;
            }
            else if (!_pack.IsBuiltIn)
            {
                ConfigureBakedPack(_pack);
            }
        }
    }

    /// <summary>Built-in 3D candidate rendered when the pack selects the SDF engine.</summary>
    public MascotCandidateId Candidate { get; set; } = MascotCandidateEnv.Current;

    /// <summary>Selected art direction for the procedural mascot engine.</summary>
    public MascotArtStyle ArtStyle { get; set; } = MascotArtStyle.HarborMix;

    /// <summary>Deterministic visual-state pin for gallery/preview captures.</summary>
    internal MascotVisualState? StateOverride { get; set; }

    /// <summary>Host-reported reconnect state; drives the red radar/rim accent.</summary>
    public bool Reconnecting { get; set; }

    /// <summary>Active subagent count mapped to engine orbiters.</summary>
    public int ActiveSubagents { get; set; }

    /// <summary>Explicit active tool count; derived from the mood when zero.</summary>
    public int ActiveTools { get; set; }

    /// <summary>Deterministic color-capability override; null detects from the environment.</summary>
    internal MascotColorMode? ColorModeOverride { get; set; }

    /// <summary>Terminal window focus; unfocused windows pause the 3D engine.</summary>
    public bool WindowFocused { get; set; } = true;

    /// <summary>Transition handoff hold: keep the panel background but skip the sprite.</summary>
    public bool SuppressPaint { get; set; }

    /// <summary>Optional inline-image sink used when Kitty hi-res rendering is enabled.</summary>
    public IInlineImageSink? Images { get; set; }

    /// <summary>When true and <see cref="Images" /> is enabled, place the hi-res PNG; otherwise paint hybrid cells.</summary>
    public bool KittyMode { get; set; }

    /// <summary>Temporarily forces hybrid cell paint so the mascot fades with the transition blend.</summary>
    public bool SuppressKitty { get; set; }

    /// <summary>Alpha multiplier passed to the Kitty PNG during the workspace reveal.</summary>
    public float KittyOpacity { get; set; } = 1f;

    /// <summary>Last visual state painted by the 3D engine.</summary>
    public MascotVisualState VisualState { get; private set; }

    /// <summary>True when the selected pack renders with the procedural 3D engine.</summary>
    public bool IsThreeD => _pack.IsThreeD;

    /// <summary>True while the Deal With It glasses easter egg is active.</summary>
    public bool DealWithItActive => _threeD is not null && _threeD.Engine.IsDealWithItActive(ResolveNowMs());

    /// <summary>Local quip engine whose bubble is painted inside the panel rect.</summary>
    public MascotQuips Quips { get; set; } = MascotQuips.Disabled;

    /// <summary>Reserve the top rows for a 1-2 line speech bubble.</summary>
    public bool ShowQuipBubble { get; set; }

    /// <summary>Collapse with the sidebar below the compact breakpoint.</summary>
    public bool CollapseWithSidebar { get; set; }

    /// <inheritdoc />
    public override int CollapseBelowHeight => CollapseWithSidebar ? SideBarLayout.AutoShowMinHeight : 0;

    /// <summary>Monotonic wall-clock ms supplied by the host frame loop (-1 in tests).</summary>
    public long NowMs { get; set; } = -1;

    /// <summary>Last state name painted by the custom canvas or 3D engine.</summary>
    public string ActiveState { get; private set; } = "idle";

    /// <summary>Speech bubble rect from the last paint (empty when no bubble is shown).</summary>
    public Rect LastBubbleRect { get; private set; }

    /// <summary>Engine facade for tests and debug snapshots; null until 3D activates.</summary>
    internal MascotEngine? Engine => _threeD?.Engine;

    /// <summary>Screen rect of the last painted 3D frame (empty before first paint).</summary>
    internal Rect Mascot3DRect => _threeD?.LastRect ?? default;

    /// <summary>Triggers the boop spring/quip reaction (mouse click at the mascot center).</summary>
    public void Boop()
    {
        long now = ResolveNowMs();
        if (_pack.IsThreeD)
        {
            MascotEngine engine = EnsureThreeD();
            _ = engine.HandleClick(engine.Cols * 0.5f, engine.Rows * 0.5f, now);
        }

        ArmBoop();
    }

    /// <summary>Triggers a click boop at a screen cell; returns true when the mascot was hit.</summary>
    public bool BoopAt(int column, int row)
    {
        long now = ResolveNowMs();
        bool hit = false;
        if (_pack.IsThreeD)
        {
            hit = EnsureThreeDSurface().HandleClick(column, row, now);
        }

        ArmBoop();
        return hit;
    }

    /// <summary>Triggers the <c>/boop</c> command: boop burst plus Deal With It glasses.</summary>
    public void BoopCommand()
    {
        long now = ResolveNowMs();
        if (_pack.IsThreeD)
        {
            EnsureThreeD().BoopCommand(now);
        }

        ArmBoop();
    }

    /// <summary>True while a boop animation is still armed.</summary>
    public bool IsBoopActive => _boopTicks > 0 || (NowMs >= 0 && NowMs < _boopUntilMs);

    /// <summary>Projected snapshot shared with the status bar when present.</summary>
    internal UiState? ProjectedState { get; set; }

    private Func<StatusBarMode>? _modeProvider;

    /// <summary>Reads the frame's status mode from the status bar's one snapshot.</summary>
    internal void SetModeProvider(Func<StatusBarMode> provider) => _modeProvider = provider;

    public long Tick { get; private set; }

    /// <summary>Deterministic test seam: when set, every paint reads this tick instead of advancing.</summary>
    internal long? FixedTick { get; set; }

    /// <summary>
    /// Animation debt for the frame-loop heartbeat (#170): a reaction is armed
    /// or the mood latch is live. The bridge polls this (same assembly).
    /// </summary>
    internal bool IsMascotAnimating
    {
        get
        {
            if (MotionPreference.ReducedMotion)
            {
                return false;
            }

            bool quip = ShowQuipBubble && Quips.IsVisible;
            if (_pack.IsThreeD)
            {
                if (!WindowFocused)
                {
                    return false;
                }

                if (_threeD is { Engine.Paused: true } surface
                    && !surface.Engine.IsDealWithItActive(ResolveNowMs()))
                {
                    return quip || _boopTicks > 0;
                }

                return true;
            }

            return _director.HasActiveAnimation || _boopTicks > 0 || quip;
        }
    }

    public override void Paint(ScreenBuffer buffer)
    {
        Tick = FixedTick ?? Tick + 1;

        bool reduced = MotionPreference.ReducedMotion;
        if (!_entranceArmed)
        {
            _entranceArmed = true;
            _entranceSpring.SnapTo(reduced ? 1.0 : 0.0);
            if (!reduced)
            {
                _entranceSpring.Retarget(1.0);
            }
        }

        if (Rect.Width <= 0 || Rect.Height <= 0)
        {
            return;
        }

        buffer.Fill(Rect, Cell.From(new System.Text.Rune(' '), new CellStyle(bg: ChatPalette.Panel)));
        if (SuppressPaint)
        {
            return;
        }

        double entrance = reduced ? 1.0 : _entranceSpring.Step();
        if (!reduced && entrance < 1.0)
        {
            PanelFx.BlendRegion(buffer, Rect, Math.Clamp(entrance, 0.0, 1.0));
        }

        StatusBarMode mode = _modeProvider is not null
            ? _modeProvider()
            : StatusPanel.ResolveMode(ProjectedState, Vm);
        if (_pack.IsThreeD)
        {
            PaintThreeD(buffer, mode, reduced, entrance);
            return;
        }

        if (!_pack.IsBuiltIn)
        {
            PaintCanvas(buffer, mode, reduced, entrance);
            return;
        }

        if (_boopTicks > 0)
        {
            _boopTicks--;
        }
        MascotMood mood;
        string ears, face, paws;
        var style = ChatPalette.Dim;
        if (reduced)
        {
            _ = Vm.ConsumeMascotSignal();
            mood = _director.Advance(Vm, mode, 0);
            int idx = AmbientMascot.FrameIndex(0, mood);
            face = AmbientMascot.Frame(0, mood);
            ears = AmbientMascot.PanelEars(mood)[idx];
            paws = AmbientMascot.PanelPaws(mood)[idx];
        }
        else
        {
            MascotReaction signal = Vm.ConsumeMascotSignal();
            if (signal != MascotReaction.None)
            {
                _director.Notify(signal, Tick);
            }

            mood = _director.Advance(Vm, mode, Tick);
            if (_director.TryReactionFrame(Tick, out MascotReaction active, out int ridx))
            {
                face = AmbientMascot.ReactionFramesOf(active)[ridx];
                ears = AmbientMascot.ReactionEars(active)[ridx];
                paws = AmbientMascot.ReactionPaws(active)[ridx];
                style = MascotDirector.ReactionStyle(active);
            }
            else
            {
                int idx = AmbientMascot.FrameIndex(Tick, mood);
                face = AmbientMascot.Frame(Tick, mood);
                ears = AmbientMascot.PanelEars(mood)[idx];
                paws = AmbientMascot.PanelPaws(mood)[idx];
            }
        }

        PanelChrome.PaintLeftRule(buffer, new Rect(Rect.X, Rect.Y, 1, Rect.Height));
        LastBubbleRect = default;
        int innerX = Rect.X + 1;
        int innerWidth = Math.Max(0, Rect.Width - 1);
        if (ShowQuipBubble && Rect.Height >= 6)
        {
            int bubbleRows = Math.Min(4, Math.Max(3, Rect.Height / 3));
            var bubbleRect = new Rect(innerX + 1, Rect.Y, Math.Max(0, innerWidth - 2), bubbleRows);
            PaintQuipBubble(buffer, bubbleRect);
        }

        int artWidth = AmbientMascot.Width(face);
        int artX = Rect.X + 1 + Math.Max(0, (innerWidth - artWidth) / 2);
        int artY = Math.Max(Rect.Y, Rect.Bottom - AmbientMascot.PanelRows);
        buffer.SetText(artX, artY, ears, style);
        buffer.SetText(artX, artY + 1, face, style);
        if (Rect.Height > 2)
        {
            buffer.SetText(artX, artY + 2, paws, style);
        }

        if (!reduced)
        {
            if (!_director.BlendReaction(buffer, Rect, Tick))
            {
                _ = _director.BlendMoodCrossfade(buffer, Rect, Tick);
            }
        }

        if (!reduced && entrance >= 1.0)
        {
            ApplyPostFx(buffer);
        }
    }

    private void PaintCanvas(ScreenBuffer buffer, StatusBarMode mode, bool reduced, double entrance)
    {
        MascotReaction signal = Vm.ConsumeMascotSignal();
        if (!reduced && signal != MascotReaction.None)
        {
            _director.Notify(signal, Tick);
        }

        MascotMood mood = reduced ? _director.Advance(Vm, mode, 0) : _director.Advance(Vm, mode, Tick);
        bool boop = _boopTicks > 0 || (NowMs >= 0 && NowMs < _boopUntilMs);
        if (_boopTicks > 0)
        {
            _boopTicks--;
        }

        MascotPackState state = boop
            ? MascotPackState.Boop
            : Quips.IsVisible && Quips.LastEvent == MascotQuipEvent.Subagents
                ? MascotPackState.Subagents
                : Quips.IsVisible && Quips.LastEvent == MascotQuipEvent.Reconnecting
                    ? MascotPackState.Reconnecting
                    : Quips.IsVisible && Quips.LastEvent == MascotQuipEvent.Approval
                        ? MascotPackState.Approval
                        : StateForMood(mood);
        ActiveState = MascotPackBaker.StateName(state);

        PanelChrome.PaintLeftRule(buffer, new Rect(Rect.X, Rect.Y, 1, Rect.Height));
        LastBubbleRect = default;
        int innerX = Rect.X + 1;
        int innerWidth = Math.Max(0, Rect.Width - 1);
        int top = Rect.Y;
        int mascotHeight = Rect.Height;

        if (ShowQuipBubble && Rect.Height >= 6)
        {
            int bubbleRows = Math.Min(4, Math.Max(3, Rect.Height / 2));
            var bubbleRect = new Rect(innerX + 1, top, Math.Max(0, innerWidth - 2), bubbleRows);
            string text = Quips.CurrentText;
            if (!string.Equals(text, _lastQuipText, StringComparison.Ordinal))
            {
                _lastQuipText = text;
                if (text.Length == 0)
                {
                    _bubble.Clear();
                }
                else
                {
                    _bubble.Set(text, bubbleRect.Width);
                }
            }

            if (_bubble.IsVisible)
            {
                _bubble.Paint(buffer, bubbleRect);
                LastBubbleRect = _bubble.LastRect;
            }

            top += bubbleRows;
            mascotHeight = Math.Max(0, Rect.Height - bubbleRows);
        }

        MascotPackState paintState = Pack.TrackFor(state) is null ? MascotPackState.Idle : state;
        MascotCanvasTrack? track = Pack.TrackFor(paintState);
        if (track is null || track.Frames.Length == 0)
        {
            return;
        }

        if (!ReferenceEquals(_bakedPack, Pack))
        {
            ConfigureBakedPack(Pack);
        }

        long frameMs = reduced ? 0 : (NowMs >= 0 ? NowMs : Tick * 80);
        MascotVisualState visual = VisualStateForPackState(paintState);
        if (!_bakedStateSeeded || _bakedState != visual)
        {
            _ = _bakedPlayer.Advance(0, visual);
            _bakedState = visual;
            _bakedStateSeeded = true;
        }

        _ = _bakedPlayer.Advance(frameMs, visual);
        ReadOnlySpan<MascotCell> frame = _bakedPlayer.CurrentFrame;
        int cols = _bakedPlayer.Cols;
        int rows = _bakedPlayer.Rows;
        if (!frame.IsEmpty && cols > 0 && rows > 0)
        {
            var area = new Rect(innerX, top, Math.Max(0, innerWidth), Math.Max(0, mascotHeight));
            if (area.Width > 0 && area.Height > 0)
            {
                int originX = area.X + Math.Max(0, (area.Width - cols) / 2);
                int originY = Math.Max(area.Y, area.Bottom - rows);
                for (int y = 0; y < rows; y++)
                {
                    int screenY = originY + y;
                    if (screenY < area.Y || screenY >= area.Bottom)
                    {
                        continue;
                    }

                    for (int x = 0; x < cols; x++)
                    {
                        int screenX = originX + x;
                        if (screenX < area.X || screenX >= area.Right)
                        {
                            continue;
                        }

                        MascotCell cell = frame[(y * cols) + x];
                        if (cell.Rune == 0 || cell.Rune == ' ')
                        {
                            continue;
                        }

                        var style = new CellStyle(PackedColor.FromRaw(cell.Fg.Raw));
                        buffer.SetRune(screenX, screenY, new Rune(cell.Rune), in style);
                    }
                }
            }
        }

        if (!reduced && entrance < 1.0)
        {
            PanelFx.BlendRegion(buffer, Rect, Math.Clamp(entrance, 0.0, 1.0));
        }
    }

    private void PaintQuipBubble(ScreenBuffer buffer, Rect bubbleRect)
    {
        string text = Quips.CurrentText;
        if (!string.Equals(text, _lastQuipText, StringComparison.Ordinal))
        {
            _lastQuipText = text;
            if (text.Length == 0)
            {
                _bubble.Clear();
            }
            else
            {
                _bubble.Set(text, bubbleRect.Width);
            }
        }

        if (_bubble.IsVisible)
        {
            _bubble.Paint(buffer, bubbleRect);
            LastBubbleRect = _bubble.LastRect;
        }
    }

    private void ConfigureBakedPack(MascotPack pack)
    {
        if (pack.IsBuiltIn || pack.IsThreeD)
        {
            _bakedPack = pack;
            _bakedPlayer.Reset();
            _bakedStateSeeded = false;
            return;
        }

        if (ReferenceEquals(_bakedPack, pack))
        {
            return;
        }

        _bakedPack = pack;
        _bakedPlayer.Reset();
        _bakedStateSeeded = false;
        for (int i = 0; i < MascotBakeLimits.StateCount; i++)
        {
            var state = (MascotPackState)i;
            MascotVisualState visual = VisualStateForPackState(state);
            MascotCanvasTrack? track = pack.TrackFor(state);
            if (track is null || track.Frames.Length == 0)
            {
                _bakedPlayer.Register(visual, null);
                continue;
            }

            int cols = 0;
            int rows = 0;
            for (int f = 0; f < track.Frames.Length; f++)
            {
                MascotCanvasFrame frame = track.Frames[f];
                if (frame.Width > cols)
                {
                    cols = frame.Width;
                }

                if (frame.Height > rows)
                {
                    rows = frame.Height;
                }
            }

            if (cols <= 0
                || rows <= 0
                || cols > BakedFrameTable.MaxCols
                || rows > BakedFrameTable.MaxRows
                || track.Frames.Length > BakedFrameTable.MaxFrames)
            {
                _bakedPlayer.Register(visual, null);
                continue;
            }

            int cellsPerFrame = cols * rows;
            var cells = new MascotCell[track.Frames.Length * cellsPerFrame];
            Array.Fill(cells, MascotCell.Blank);
            for (int f = 0; f < track.Frames.Length; f++)
            {
                MascotCanvasFrame frame = track.Frames[f];
                int frameBase = f * cellsPerFrame;
                for (int y = 0; y < frame.Height && y < rows; y++)
                {
                    for (int x = 0; x < frame.Width && x < cols; x++)
                    {
                        MascotCanvasCell cell = frame.CellAt(x, y);
                        if (cell.Glyph.Value == 0 || cell.Glyph.Value == ' ')
                        {
                            continue;
                        }

                        PackedColor color = cell.Color;
                        MascotColor fg = color.IsRgb
                            ? MascotColor.Rgb(color.RgbChannels.R, color.RgbChannels.G, color.RgbChannels.B)
                            : color.IsDefault ? MascotColor.Default : MascotColor.Indexed(color.Index);
                        cells[frameBase + (y * cols) + x] = new MascotCell(cell.Glyph.Value, fg);
                    }
                }
            }

            BakedFrameTable table = BakedFrameTable.Create(
                cols,
                rows,
                Math.Clamp(track.Fps, 1, BakedFrameTable.MaxFps),
                BakedGlyphStyle.HalfBlock,
                cells);
            _bakedPlayer.Register(visual, table);
        }
    }

    private static readonly MascotVisualState[] PackVisualStates =
    [
        MascotVisualState.Idle,
        MascotVisualState.Thinking,
        MascotVisualState.Working,
        MascotVisualState.Approval,
        MascotVisualState.Subagents,
        MascotVisualState.Reconnecting,
        MascotVisualState.Error,
        MascotVisualState.Sleep,
        MascotVisualState.Boop,
    ];

    private static MascotVisualState VisualStateForPackState(MascotPackState state)
    {
        int index = (int)state;
        return (uint)index < (uint)PackVisualStates.Length
            ? PackVisualStates[index]
            : MascotVisualState.Idle;
    }

    private static MascotPackState StateForMood(MascotMood mood)
    {
        switch (mood)
        {
            case MascotMood.Idle: return MascotPackState.Idle;
            case MascotMood.Error: return MascotPackState.Error;
            case MascotMood.Awaiting: return MascotPackState.Approval;
            case MascotMood.Thinking: return MascotPackState.Thinking;
            case MascotMood.Working:
            case MascotMood.ToolCall:
            case MascotMood.Success:
                return MascotPackState.Working;
            case MascotMood.Sleeping: return MascotPackState.Sleep;
        }

        return MascotPackState.Idle;
    }

    private void ArmBoop()
    {
        _boopTicks = 6;
        if (NowMs >= 0)
        {
            _boopUntilMs = NowMs + 700;
        }

        _ = Quips.OnBoop();
        Vm.SignalMascot(MascotReaction.SuccessBounce);
    }

    private long ResolveNowMs() => NowMs >= 0 ? NowMs : Tick * MascotEngine.TickIntervalMs;

    private MascotEngine EnsureThreeD() => EnsureThreeDSurface().Engine;

    private MascotSurface EnsureThreeDSurface()
    {
        MascotColorMode colorMode = ColorModeOverride
            ?? _threeD?.Engine.ColorMode
            ?? MascotEnvironment.DetectColorMode();
        return EnsureThreeDSurface(Candidate, colorMode, MotionPreference.ReducedMotion);
    }

    private void PaintThreeD(ScreenBuffer buffer, StatusBarMode mode, bool reduced, double entrance)
    {
        MascotReaction signal = Vm.ConsumeMascotSignal();
        if (signal != MascotReaction.None)
        {
            _director.Notify(signal, Tick);
            _signalState = MascotStateMap.FromReaction(signal);
            _signalFramesLeft = MascotDirector.ReactionFrames;
        }

        MascotMood mood = reduced ? _director.Advance(Vm, mode, 0) : _director.Advance(Vm, mode, Tick);
        bool boop = _boopTicks > 0 || (NowMs >= 0 && NowMs < _boopUntilMs);
        if (_boopTicks > 0)
        {
            _boopTicks--;
        }

        int subagents = ActiveSubagents;
        if (Quips.IsVisible && Quips.LastEvent == MascotQuipEvent.Subagents && Quips.LastCount > subagents)
        {
            subagents = Quips.LastCount;
        }

        bool reconnecting = Reconnecting || SyncRetryReconnecting();
        MascotVisualState state = MascotStateMap.FromMood(mood, mode, reconnecting, StateOverride);
        if (StateOverride is null)
        {
            if (boop)
            {
                state = MascotVisualState.Boop;
            }
            else
            {
                state = MascotStateMap.ApplyQuipOverlay(state, Quips.LastEvent, Quips.IsVisible);
                if (_signalState is { } reactionState && _signalFramesLeft > 0)
                {
                    state = reactionState;
                    _signalFramesLeft--;
                    if (_signalFramesLeft == 0)
                    {
                        _signalState = null;
                    }
                }
                else if (subagents > 0
                    && state is (MascotVisualState.Idle
                        or MascotVisualState.Thinking
                        or MascotVisualState.Working
                        or MascotVisualState.Success))
                {
                    state = MascotVisualState.Subagents;
                }
            }
        }

        VisualState = state;
        ActiveState = MascotStateMap.StateName(state);

        PanelChrome.PaintLeftRule(buffer, new Rect(Rect.X, Rect.Y, 1, Rect.Height));
        LastBubbleRect = default;
        int innerX = Rect.X + 1;
        int innerWidth = Math.Max(0, Rect.Width - 1);
        int top = Rect.Y;
        int mascotHeight = Rect.Height;

        if (ShowQuipBubble && Rect.Height >= 6)
        {
            int bubbleRows = Math.Clamp(Rect.Height / 3, 3, 4);
            var bubbleRect = new Rect(innerX + 1, top, Math.Max(0, innerWidth - 2), bubbleRows);
            if (Quips.IsVisible)
            {
                PaintThreeDQuipBubble(buffer, bubbleRect);
            }
            else
            {
                _lastQuipText = string.Empty;
                _bubble.Clear();
            }

            top += bubbleRows;
            mascotHeight = Math.Max(0, Rect.Height - bubbleRows);
        }

        int artHeight = mascotHeight >= 6 ? mascotHeight - 1 : mascotHeight;
        if (innerWidth <= 0 || artHeight <= 0)
        {
            return;
        }

        int maxCols = Math.Clamp(innerWidth, 8, 56);
        int maxRows = Math.Clamp(artHeight, 4, 32);
        int rows = Math.Clamp(Math.Min(maxRows, (maxCols / 4) + 2), 4, 32);
        int cols = Math.Min(maxCols, Math.Max(8, 4 * (rows - 2)));

        MascotColorMode colorMode = ColorModeOverride ?? _threeD?.Engine.ColorMode ?? MascotEnvironment.DetectColorMode();
        MascotSurface surface = EnsureThreeDSurface(Candidate, colorMode, reduced);
        surface.Images = Images;
        surface.KittyMode = KittyMode && !SuppressKitty;
        surface.KittyOpacity = KittyOpacity;
        surface.SuppressMicroTags = true;
        surface.DitherBeam = true;
        surface.AnchorBottom = true;
        MascotEngine engine = surface.Engine;
        engine.ArtStyle = ArtStyle;
        engine.SetCustomModel(Pack.SdfModel);
        engine.State = state;
        engine.SetActiveSubagents(subagents);
        engine.SetActiveTools(ActiveTools > 0 ? ActiveTools : mood == MascotMood.ToolCall ? 1 : 0);
        SyncCacheRatio(engine);
        surface.Configure(Candidate, cols, rows, colorMode, reduced);
        _ = surface.Tick(ResolveNowMs(), WindowFocused);
        // Leave the panel's last row clear so the dock sprite stays fully
        // inside the viewport instead of touching the bottom edge.
        surface.Paint(buffer, new Rect(innerX, top, innerWidth, artHeight));
    }

    private MascotSurface EnsureThreeDSurface(MascotCandidateId candidate, MascotColorMode colorMode, bool reduced)
    {
        if (_threeD is null)
        {
            _threeD = new MascotSurface(candidate, colorMode, reduced);
        }

        _threeD.Engine.ArtStyle = ArtStyle;
        return _threeD;
    }

    private bool SyncRetryReconnecting()
    {
        string? retry = Vm.Retry;
        if (string.IsNullOrEmpty(retry))
        {
            _retrySource = null;
            _retryReconnecting = false;
            return false;
        }

        if (!ReferenceEquals(retry, _retrySource) && !string.Equals(retry, _retrySource, StringComparison.Ordinal))
        {
            _retrySource = retry;
            _retryReconnecting = retry.Contains("reconnecting", StringComparison.OrdinalIgnoreCase);
        }

        return _retryReconnecting;
    }

    private void SyncCacheRatio(MascotEngine engine)
    {
        string? cache = Vm.Cache;
        if (!string.Equals(cache, _cacheSource, StringComparison.Ordinal))
        {
            _cacheSource = cache;
            _cacheRatio = ParseCacheRatio(cache);
        }

        engine.SetCacheHitRatio(_cacheRatio);
    }

    private static float ParseCacheRatio(string? cache)
    {
        if (string.IsNullOrEmpty(cache))
        {
            return 0f;
        }

        int percent = cache.IndexOf('%');
        if (percent <= 0)
        {
            return 0f;
        }

        int space = cache.LastIndexOf(' ', percent);
        int start = space >= 0 ? space + 1 : 0;
        if (percent <= start)
        {
            return 0f;
        }

        return int.TryParse(
            cache.AsSpan(start, percent - start),
            NumberStyles.None,
            CultureInfo.InvariantCulture,
            out int value)
            ? Math.Clamp(value / 100f, 0f, 1f)
            : 0f;
    }

    private void PaintThreeDQuipBubble(ScreenBuffer buffer, Rect bubbleRect)
    {
        string text = Quips.CurrentText;
        if (!string.Equals(text, _lastQuipText, StringComparison.Ordinal))
        {
            _lastQuipText = text;
            if (text.Length == 0)
            {
                _bubble.Clear();
            }
            else
            {
                _bubble.Set(text, bubbleRect.Width);
            }
        }

        if (_bubble.IsVisible)
        {
            _bubble.Paint(buffer, bubbleRect);
            LastBubbleRect = _bubble.LastRect;
        }
    }

    private void ApplyPostFx(ScreenBuffer buffer)
    {
        _postFx.Clear();
        if (_director.TryReactionFrame(Tick, out MascotReaction active, out _))
        {
            var accent = active switch
            {
                MascotReaction.ErrorBlink => ChatPalette.Error,
                MascotReaction.SuccessBounce => ChatPalette.Success,
                _ => ChatPalette.Warning,
            };
            _glow.Update(new GlowRegion(
                new EngineCells.Rect(Rect.X, Rect.Y, Rect.Width, Rect.Height),
                EngineCells.PackedColor.FromRaw(accent.Value),
                GlowEffect.PeakStrength));
            _postFx.Set(0, _glow);
        }

        if (_postFx.Count == 0)
        {
            return;
        }

        for (int y = Rect.Y; y < Rect.Bottom; y++)
        {
            for (int x = Rect.X; x < Rect.Right; x++)
            {
                var cell = buffer.Get(x, y);
                if (cell.Width == Cell.WSkip)
                {
                    continue;
                }

                // #436: the post pipeline is engine-typed while the painted
                // grid is Rendering-typed. Both cell structs share the 16-byte
                // layout, so the crossing is an exact field round-trip — and it
                // only runs on reaction frames (Count == 0 returns above).
                var echo = EngineCells.Cell.FromRaw(cell.Rune, cell.Fg, cell.Bg, cell.Flags, cell.Width);
                var transformed = _postFx.Transform(x, y, in echo);
                if (transformed.Fg != cell.Fg || transformed.Bg != cell.Bg)
                {
                    var style = transformed.Style;
                    buffer.SetStyleAt(
                        x,
                        y,
                        new CellStyle(
                            PackedColor.FromRaw(style.Fg.Value),
                            PackedColor.FromRaw(style.Bg.Value),
                            (StyleAttr)style.Attrs));
                }
            }
        }
    }
}
