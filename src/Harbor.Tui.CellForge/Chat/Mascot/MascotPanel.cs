using Harbor.Tui.CellForge;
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
    private readonly MascotCanvas _canvas = new();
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
    public MascotPack Pack { get; set; } = MascotPack.BuiltIn;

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

    /// <summary>Last state name painted by the custom canvas.</summary>
    public string ActiveState { get; private set; } = "idle";

    /// <summary>Speech bubble rect from the last paint (empty when no bubble is shown).</summary>
    public Rect LastBubbleRect { get; private set; }

    /// <summary>Triggers the boop spring/quip reaction.</summary>
    public void Boop()
    {
        _boopTicks = 6;
        if (NowMs >= 0)
        {
            _boopUntilMs = NowMs + 700;
        }

        _ = Quips.OnBoop();
        Vm.SignalMascot(MascotReaction.SuccessBounce);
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
    internal bool IsMascotAnimating =>
        !MotionPreference.ReducedMotion
        && (_director.HasActiveAnimation || _boopTicks > 0 || (ShowQuipBubble && Quips.IsVisible));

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

        buffer.Fill(Rect, Cell.From(new System.Text.Rune(' '), new CellStyle(bg: ChatPalette.Bg)));

        double entrance = reduced ? 1.0 : _entranceSpring.Step();
        if (!reduced && entrance < 1.0)
        {
            PanelFx.BlendRegion(buffer, Rect, Math.Clamp(entrance, 0.0, 1.0));
        }

        StatusBarMode mode = _modeProvider is not null
            ? _modeProvider()
            : StatusPanel.ResolveMode(ProjectedState, Vm);
        if (!Pack.IsBuiltIn)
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
        int innerWidth = Math.Max(0, Rect.Width - 1);
        int artWidth = AmbientMascot.Width(face);
        int artX = Rect.X + 1 + Math.Max(0, (innerWidth - artWidth) / 2);
        int artY = Rect.Y + Math.Max(0, (Rect.Height - AmbientMascot.PanelRows) / 2);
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

        MascotCanvasTrack? track = Pack.TrackFor(state) ?? Pack.TrackFor(MascotPackState.Idle);
        if (track is null || track.Frames.Length == 0)
        {
            return;
        }

        long frameMs = reduced ? 0 : (NowMs >= 0 ? NowMs : Tick * 80);
        _canvas.Background = PackedColor.Default;
        _canvas.Center = true;
        _canvas.Frame = track.FrameAt(frameMs);
        _canvas.Paint(buffer, new Rect(innerX, top, Math.Max(0, innerWidth), Math.Max(0, mascotHeight)));

        if (!reduced && entrance < 1.0)
        {
            PanelFx.BlendRegion(buffer, Rect, Math.Clamp(entrance, 0.0, 1.0));
        }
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
