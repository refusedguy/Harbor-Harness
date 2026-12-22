using System.Collections.Generic;
using System.Text;
using Harbor.Tui.CellForge.Brand;

namespace Harbor.Tui.CellForge.Mascot;

/// <summary>
/// Chat-side adapter over the BCL-only brand engine: owns one reusable
/// <see cref="MascotEngine" />, syncs geometry/state without allocating, and
/// paints its half-block cells into the UI grid.
/// </summary>
internal sealed class MascotSurface
{
    private readonly MascotEngine _engine;

    public MascotSurface(MascotCandidateId candidate, MascotColorMode? colorMode = null, bool reducedMotion = false)
    {
        MascotColorMode mode = colorMode ?? MascotEnvironment.DetectColorMode();
        _engine = new MascotEngine(candidate, 28, 9, mode, reducedMotion);
    }

    public MascotEngine Engine => _engine;

    public Rect LastRect { get; private set; }

    public void Configure(
        MascotCandidateId candidate,
        int cols,
        int rows,
        MascotColorMode colorMode,
        bool reducedMotion)
    {
        if (_engine.Candidate != candidate)
        {
            _engine.Candidate = candidate;
        }

        if (_engine.ColorMode != colorMode)
        {
            _engine.ColorMode = colorMode;
        }

        if (_engine.ReducedMotion != reducedMotion)
        {
            _engine.SetReducedMotion(reducedMotion);
        }

        if (_engine.Cols != cols || _engine.Rows != rows)
        {
            _engine.Resize(cols, rows);
        }
    }

    public bool Tick(long nowMs, bool focused) => _engine.Tick(nowMs, focused);

    public bool HandleClick(int column, int row, long nowMs)
    {
        Rect rect = LastRect;
        if (rect.Width <= 0 || rect.Height <= 0 || !rect.Contains(column, row))
        {
            return false;
        }

        return _engine.HandleClick(column - rect.X, row - rect.Y, nowMs);
    }

    public void Paint(ScreenBuffer buffer, Rect rect)
    {
        if (rect.Width <= 0 || rect.Height <= 0)
        {
            LastRect = default;
            return;
        }

        int cols = _engine.Cols;
        int rows = _engine.Rows;
        if (cols <= 0 || rows <= 0)
        {
            LastRect = default;
            return;
        }

        int originX = rect.X + Math.Max(0, (rect.Width - cols) / 2);
        int originY = rect.Y + Math.Max(0, (rect.Height - rows) / 2);
        ReadOnlySpan<MascotCell> cells = _engine.Cells;
        for (int y = 0; y < rows; y++)
        {
            int screenY = originY + y;
            if (screenY < rect.Y || screenY >= rect.Bottom)
            {
                continue;
            }

            for (int x = 0; x < cols; x++)
            {
                int screenX = originX + x;
                if (screenX < rect.X || screenX >= rect.Right)
                {
                    continue;
                }

                MascotCell cell = cells[(y * cols) + x];
                var style = new CellStyle(
                    PackedColor.FromRaw(cell.Fg.Raw),
                    PackedColor.FromRaw(cell.Bg.Raw));
                buffer.SetRune(screenX, screenY, new Rune(cell.Rune), in style);
            }
        }

        LastRect = new Rect(
            originX,
            originY,
            Math.Min(cols, rect.Width),
            Math.Min(rows, rect.Height));
    }
}

/// <summary>Allocation-free state mapping shared by the 3D panel, splash and footer.</summary>
internal static class MascotStateMap
{
    private static readonly Dictionary<string, MascotVisualState> StateNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["idle"] = MascotVisualState.Idle,
        ["thinking"] = MascotVisualState.Thinking,
        ["streaming"] = MascotVisualState.Thinking,
        ["working"] = MascotVisualState.Working,
        ["toolcall"] = MascotVisualState.Working,
        ["approval"] = MascotVisualState.Approval,
        ["awaiting"] = MascotVisualState.Approval,
        ["subagents"] = MascotVisualState.Subagents,
        ["reconnecting"] = MascotVisualState.Reconnecting,
        ["reconnect"] = MascotVisualState.Reconnecting,
        ["error"] = MascotVisualState.Error,
        ["success"] = MascotVisualState.Success,
        ["sleep"] = MascotVisualState.Sleep,
        ["sleeping"] = MascotVisualState.Sleep,
        ["boop"] = MascotVisualState.Boop,
    };

    private static readonly Dictionary<string, MascotColorMode> ColorModeNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["truecolor"] = MascotColorMode.TrueColor,
        ["rgb"] = MascotColorMode.TrueColor,
        ["24bit"] = MascotColorMode.TrueColor,
        ["ansi256"] = MascotColorMode.Ansi256,
        ["256"] = MascotColorMode.Ansi256,
        ["256color"] = MascotColorMode.Ansi256,
        ["ansi16"] = MascotColorMode.Ansi16,
        ["16"] = MascotColorMode.Ansi16,
        ["ascii"] = MascotColorMode.Ascii,
        ["mono"] = MascotColorMode.Ascii,
    };

    private static readonly Dictionary<MascotQuipEvent, MascotVisualState> QuipStates = new()
    {
        [MascotQuipEvent.Welcome] = MascotVisualState.Idle,
        [MascotQuipEvent.Idle] = MascotVisualState.Idle,
        [MascotQuipEvent.Thinking] = MascotVisualState.Thinking,
        [MascotQuipEvent.Working] = MascotVisualState.Working,
        [MascotQuipEvent.Approval] = MascotVisualState.Approval,
        [MascotQuipEvent.Permission] = MascotVisualState.Approval,
        [MascotQuipEvent.Subagents] = MascotVisualState.Subagents,
        [MascotQuipEvent.Reconnecting] = MascotVisualState.Reconnecting,
        [MascotQuipEvent.Restored] = MascotVisualState.Success,
        [MascotQuipEvent.Error] = MascotVisualState.Error,
        [MascotQuipEvent.Sleep] = MascotVisualState.Sleep,
        [MascotQuipEvent.Boop] = MascotVisualState.Boop,
        [MascotQuipEvent.CacheHit] = MascotVisualState.Success,
        [MascotQuipEvent.LongWait] = MascotVisualState.Working,
        [MascotQuipEvent.ContextHigh] = MascotVisualState.Working,
        [MascotQuipEvent.Undo] = MascotVisualState.Idle,
        [MascotQuipEvent.Abort] = MascotVisualState.Error,
        [MascotQuipEvent.Night] = MascotVisualState.Sleep,
    };

    private static readonly Dictionary<MascotQuipEvent, MascotVisualState> QuipOverlayStates = new()
    {
        [MascotQuipEvent.Reconnecting] = MascotVisualState.Reconnecting,
        [MascotQuipEvent.Approval] = MascotVisualState.Approval,
        [MascotQuipEvent.Permission] = MascotVisualState.Approval,
        [MascotQuipEvent.Subagents] = MascotVisualState.Subagents,
        [MascotQuipEvent.Error] = MascotVisualState.Error,
        [MascotQuipEvent.Abort] = MascotVisualState.Error,
        [MascotQuipEvent.CacheHit] = MascotVisualState.Success,
        [MascotQuipEvent.ContextHigh] = MascotVisualState.Working,
        [MascotQuipEvent.LongWait] = MascotVisualState.Working,
        [MascotQuipEvent.Restored] = MascotVisualState.Success,
    };

    private static readonly string[] VisualStateNames =
    [
        "idle",
        "thinking",
        "working",
        "approval",
        "subagents",
        "reconnecting",
        "error",
        "success",
        "sleep",
        "boop",
    ];

    public static MascotVisualState FromMood(
        MascotMood mood,
        StatusBarMode mode,
        bool reconnecting = false,
        MascotVisualState? forced = null)
    {
        if (forced is { } pinned)
        {
            return pinned;
        }

        if (reconnecting)
        {
            return MascotVisualState.Reconnecting;
        }

        if (mood == MascotMood.Error)
        {
            return MascotVisualState.Error;
        }

        if (mood == MascotMood.Awaiting)
        {
            return MascotVisualState.Approval;
        }

        if (mood == MascotMood.Sleeping)
        {
            return MascotVisualState.Sleep;
        }

        if (mood == MascotMood.Thinking)
        {
            return MascotVisualState.Thinking;
        }

        if (mood == MascotMood.ToolCall || mood == MascotMood.Working)
        {
            return MascotVisualState.Working;
        }

        if (mood == MascotMood.Success)
        {
            return MascotVisualState.Success;
        }

        if (mode == StatusBarMode.AwaitingApproval)
        {
            return MascotVisualState.Approval;
        }

        return mode is StatusBarMode.Running or StatusBarMode.Compacting
            ? MascotVisualState.Working
            : MascotVisualState.Idle;
    }

    public static MascotVisualState FromQuipEvent(MascotQuipEvent evt) =>
        QuipStates.TryGetValue(evt, out MascotVisualState state)
            ? state
            : MascotVisualState.Idle;

    public static MascotVisualState ApplyQuipOverlay(
        MascotVisualState state,
        MascotQuipEvent lastEvent,
        bool visible) =>
        visible && QuipOverlayStates.TryGetValue(lastEvent, out MascotVisualState mapped)
            ? mapped
            : state;

    public static MascotVisualState? FromReaction(MascotReaction reaction)
    {
        if (reaction == MascotReaction.ErrorBlink)
        {
            return MascotVisualState.Error;
        }

        if (reaction == MascotReaction.SuccessBounce)
        {
            return MascotVisualState.Success;
        }

        return reaction == MascotReaction.ApprovalWiggle ? MascotVisualState.Approval : null;
    }

    public static string StateName(MascotVisualState state)
    {
        int index = (int)state;
        return (uint)index < (uint)VisualStateNames.Length
            ? VisualStateNames[index]
            : "idle";
    }

    public static bool TryParse(string? raw, out MascotVisualState state)
    {
        if (!string.IsNullOrWhiteSpace(raw)
            && StateNames.TryGetValue(raw.Trim(), out state))
        {
            return true;
        }

        state = MascotVisualState.Idle;
        return false;
    }

    public static bool TryParseColorMode(string? raw, out MascotColorMode mode)
    {
        if (!string.IsNullOrWhiteSpace(raw)
            && ColorModeNames.TryGetValue(raw.Trim(), out mode))
        {
            return true;
        }

        mode = MascotColorMode.TrueColor;
        return false;
    }
}
