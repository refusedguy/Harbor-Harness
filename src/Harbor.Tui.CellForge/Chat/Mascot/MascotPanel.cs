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
    private bool _entranceArmed;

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
    internal bool IsMascotAnimating => !MotionPreference.ReducedMotion && _director.HasActiveAnimation;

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
