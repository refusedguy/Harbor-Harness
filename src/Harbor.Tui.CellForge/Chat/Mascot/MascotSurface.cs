using System.Collections.Generic;
using System.Text;
using Harbor.DesignSystem;
using Harbor.Tui.CellForge.Brand;
using Harbor.Ui.Framework.Projection;

namespace Harbor.Tui.CellForge.Mascot;

/// <summary>
/// Chat-side adapter over the BCL-only brand engine: owns one reusable
/// <see cref="MascotEngine" />, syncs geometry/state without allocating, and
/// paints its half-block cells into the UI grid.
/// </summary>
internal sealed class MascotSurface
{
    private readonly MascotEngine _engine;
    private MascotHiResRenderer? _hiRes;
    private IInlineImageSink? _images;
    private bool _kittyMode;
    private byte[]? _lastPng;
    private byte[]? _encodedPayload;
    private int _encodedCols;
    private int _encodedRows;
    private ulong _encodedHash;
    private byte _encodedOpacity = 15;
    private uint[]? _fadePixels;
    private float _kittyOpacity = 1f;
    private bool _wasKitty;
    private bool _suppressMicroTags;
    private bool _ditherBeam;

    public MascotSurface(
        MascotCandidateId candidate,
        MascotColorMode? colorMode = null,
        bool reducedMotion = false,
        IInlineImageSink? images = null,
        bool kittyMode = false,
        MascotArtStyle artStyle = MascotArtStyles.Default)
    {
        MascotColorMode mode = colorMode ?? MascotEnvironment.DetectColorMode();
        _engine = new MascotEngine(candidate, 28, 9, mode, reducedMotion, artStyle)
        {
            HideWater = true,
            SuppressParticles = true,
            OutlineRgb = ResolveOutlineRgb(),
        };
        _images = images;
        _kittyMode = kittyMode;
    }

    private static uint ResolveOutlineRgb()
    {
        HarborTheme theme = TerminalColorPalette.Current;
        if (Accessibility.RelativeLuminance(theme.Background) < 0.5)
        {
            return 0;
        }

        RgbColor text = theme.Text;
        return ((uint)text.R << 16) | ((uint)text.G << 8) | text.B;
    }

    public MascotEngine Engine => _engine;

    /// <summary>Art-direction profile propagated to the engine and both paint paths.</summary>
    public MascotArtStyle ArtStyle
    {
        get => _engine.ArtStyle;
        set => _engine.ArtStyle = value;
    }

    /// <summary>Optional inline-image sink for Kitty hi-res placements.</summary>
    public IInlineImageSink? Images
    {
        get => _images;
        set
        {
            if (!ReferenceEquals(_images, value))
            {
                _images = value;
                InvalidateKittyCache();
            }
        }
    }

    /// <summary>When true and the sink is enabled, paint the hi-res Kitty image instead of cells.</summary>
    public bool KittyMode
    {
        get => _kittyMode;
        set
        {
            if (_kittyMode != value)
            {
                _kittyMode = value;
                InvalidateKittyCache();
            }
        }
    }

    /// <summary>Convenience setter for the inline-image sink and Kitty mode together.</summary>
    public void SetInlineImages(IInlineImageSink? sink, bool kittyMode = false)
    {
        Images = sink;
        KittyMode = kittyMode;
    }

    /// <summary>Pins the rendered grid to the bottom of the paint rect (sidebar mode).</summary>
    public bool AnchorBottom { get; set; }

    /// <summary>Omit micro-tag overlays (dock placements keep the pocket area clean).</summary>
    public bool SuppressMicroTags
    {
        get => _suppressMicroTags;
        set
        {
            if (_suppressMicroTags == value)
            {
                return;
            }

            _suppressMicroTags = value;
            _engine.SuppressCellMicroTags = value;
        }
    }

    /// <summary>Pixel-dither translucent beam overlays in the dock's hi-res PNG.</summary>
    public bool DitherBeam
    {
        get => _ditherBeam;
        set
        {
            if (_ditherBeam == value)
            {
                return;
            }

            _ditherBeam = value;
            if (_hiRes is not null)
            {
                _hiRes.DitherBeam = value;
            }
        }
    }

    /// <summary>Alpha multiplier for the Kitty PNG (used to fade the dock in after the welcome transition).</summary>
    public float KittyOpacity
    {
        get => _kittyOpacity;
        set => _kittyOpacity = Math.Clamp(value, 0f, 1f);
    }

    public Rect LastRect { get; private set; }

    public void Configure(
        MascotCandidateId candidate,
        int cols,
        int rows,
        MascotColorMode colorMode,
        bool reducedMotion,
        MascotArtStyle? artStyle = null)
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

        if (artStyle is { } style && _engine.ArtStyle != style)
        {
            _engine.ArtStyle = style;
        }

        _engine.OutlineRgb = ResolveOutlineRgb();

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
        int originY = AnchorBottom
            ? rect.Y + Math.Max(0, rect.Height - rows)
            : rect.Y + Math.Max(0, (rect.Height - rows) / 2);
        PackedColor parentBg = ProbeParentBackground(buffer, rect);
        if (TryPaintKitty(buffer, originX, originY, cols, rows, parentBg))
        {
            return;
        }

        _wasKitty = false;
        ReadOnlySpan<MascotCell> cells = _engine.Cells;
        for (int y = 0; y < rows; y++)
        {
            int screenY = originY + y;
            if (screenY < rect.Y || screenY >= rect.Bottom || screenY < 0 || screenY >= buffer.Rows)
            {
                continue;
            }

            for (int x = 0; x < cols; x++)
            {
                int screenX = originX + x;
                if (screenX < rect.X || screenX >= rect.Right || screenX < 0 || screenX >= buffer.Cols)
                {
                    continue;
                }

                Cell existing = buffer.Get(screenX, screenY);
                PackedColor existingBg = PackedColor.FromRaw(existing.Bg);
                if (existingBg.IsDefault)
                {
                    existingBg = parentBg;
                }

                MascotCell cell = cells[(y * cols) + x];
                if (cell.Rune == MascotCell.Space && cell.Fg.IsDefault && cell.Bg.IsDefault)
                {
                    var blank = new CellStyle(PackedColor.Default, existingBg);
                    buffer.SetRune(screenX, screenY, new Rune(' '), in blank);
                    continue;
                }

                PackedColor bg = cell.Bg.IsDefault ? existingBg : PackedColor.FromRaw(cell.Bg.Raw);
                var style = new CellStyle(PackedColor.FromRaw(cell.Fg.Raw), bg);
                buffer.SetRune(screenX, screenY, new Rune(cell.Rune), in style);
            }
        }

        LastRect = new Rect(
            originX,
            originY,
            Math.Min(cols, rect.Width),
            Math.Min(rows, rect.Height));
    }

    private bool TryPaintKitty(
        ScreenBuffer buffer,
        int originX,
        int originY,
        int cols,
        int rows,
        PackedColor parentBg)
    {
        if (!_kittyMode || _images is not { Enabled: true } sink)
        {
            return false;
        }

        MascotHiResRenderer hiRes = _hiRes ??= new MascotHiResRenderer();
        hiRes.DitherBeam = _ditherBeam;
        bool frameChanged = hiRes.Render(_engine);
        if (frameChanged || _lastPng is null)
        {
            _lastPng = hiRes.EncodePng();
            _encodedPayload = null;
            _encodedHash = 0;
        }

        if (_lastPng is null)
        {
            return false;
        }

        Rect full = new(originX, originY, cols, rows);
        Rect clipped = sink.ClipToFrame(full);
        if (clipped.Width <= 0 || clipped.Height <= 0)
        {
            return false;
        }

        ulong frameHash = hiRes.FrameHash;
        byte opacityKey = (byte)MathF.Round(_kittyOpacity * 15f);
        byte[]? encoded = _encodedPayload;
        bool cacheValid = encoded is not null
            && _encodedCols == clipped.Width
            && _encodedRows == clipped.Height
            && _encodedHash == frameHash
            && _encodedOpacity == opacityKey;
        if (!cacheValid)
        {
            byte[]? png = opacityKey == 15 ? _lastPng : EncodeFadedPng(hiRes, opacityKey / 15f);
            if (png is null
                || !sink.TryEncode(
                    "mascot.png",
                    "image/png",
                    png,
                    clipped.Width,
                    clipped.Height,
                    out byte[]? payload)
                || payload is null
                || payload.Length == 0)
            {
                _encodedPayload = null;
                return false;
            }

            encoded = payload;
            _encodedPayload = payload;
            _encodedCols = clipped.Width;
            _encodedRows = clipped.Height;
            _encodedHash = frameHash;
            _encodedOpacity = opacityKey;
        }

        if (!_wasKitty)
        {
            ClearCellsPreservingBackground(buffer, full, parentBg);
        }

        sink.Place(clipped, encoded, 0);
        _wasKitty = true;
        LastRect = clipped;
        return true;
    }

    private byte[] EncodeFadedPng(MascotHiResRenderer hiRes, float opacity)
    {
        ReadOnlySpan<uint> source = hiRes.Pixels;
        if (_fadePixels is null || _fadePixels.Length < source.Length)
        {
            _fadePixels = new uint[source.Length];
        }

        for (int i = 0; i < source.Length; i++)
        {
            uint pixel = source[i];
            uint alpha = (pixel >> 24) & 0xFFu;
            uint scaled = (uint)((alpha * opacity) + 0.5f);
            _fadePixels[i] = (pixel & 0x00FF_FFFFu) | (scaled << 24);
        }

        return MascotPngEncoder.EncodeArgb(_fadePixels.AsSpan(0, source.Length), hiRes.Width, hiRes.Height);
    }

    private void InvalidateKittyCache()
    {
        _lastPng = null;
        _encodedPayload = null;
        _encodedCols = 0;
        _encodedRows = 0;
        _encodedHash = 0;
        _encodedOpacity = 15;
        _wasKitty = false;
    }

    private static void ClearCellsPreservingBackground(ScreenBuffer buffer, Rect rect, PackedColor parentBg)
    {
        for (int y = rect.Y; y < rect.Bottom; y++)
        {
            if (y < 0 || y >= buffer.Rows)
            {
                continue;
            }

            for (int x = rect.X; x < rect.Right; x++)
            {
                if (x < 0 || x >= buffer.Cols)
                {
                    continue;
                }

                Cell existing = buffer.Get(x, y);
                PackedColor bg = PackedColor.FromRaw(existing.Bg);
                if (bg.IsDefault)
                {
                    bg = parentBg;
                }

                var style = new CellStyle(bg: bg);
                buffer.SetRune(x, y, new Rune(' '), in style);
            }
        }
    }

    private static PackedColor ProbeParentBackground(ScreenBuffer buffer, Rect rect)
    {
        int left = rect.X;
        int top = rect.Y;
        int right = rect.X + rect.Width - 1;
        int bottom = rect.Y + rect.Height - 1;
        if (TryProbeCorner(buffer, left, top, out PackedColor bg)
            || TryProbeCorner(buffer, right, top, out bg)
            || TryProbeCorner(buffer, left, bottom, out bg)
            || TryProbeCorner(buffer, right, bottom, out bg))
        {
            return bg;
        }

        return PackedColor.Default;
    }

    private static bool TryProbeCorner(ScreenBuffer buffer, int x, int y, out PackedColor bg)
    {
        if ((uint)x >= (uint)buffer.Cols || (uint)y >= (uint)buffer.Rows)
        {
            bg = PackedColor.Default;
            return false;
        }

        Cell cell = buffer.Get(x, y);
        if (cell.Rune != ' ')
        {
            bg = PackedColor.Default;
            return false;
        }

        bg = PackedColor.FromRaw(cell.Bg);
        return true;
    }
}

/// <summary>Allocation-free state mapping shared by the 3D panel, splash and footer.</summary>
internal static class MascotStateMap
{
    private static readonly Dictionary<string, MascotVisualState> StateNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["idle"] = MascotVisualState.Idle,
        ["thinking"] = MascotVisualState.Thinking,
        ["streaming"] = MascotVisualState.Streaming,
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
        ["usertyping"] = MascotVisualState.UserTyping,
        ["user-typing"] = MascotVisualState.UserTyping,
        ["typing"] = MascotVisualState.UserTyping,
        ["stream"] = MascotVisualState.Streaming,
        ["toolread"] = MascotVisualState.ToolRead,
        ["tool-read"] = MascotVisualState.ToolRead,
        ["read"] = MascotVisualState.ToolRead,
        ["tooledit"] = MascotVisualState.ToolEdit,
        ["tool-edit"] = MascotVisualState.ToolEdit,
        ["edit"] = MascotVisualState.ToolEdit,
        ["toolbash"] = MascotVisualState.ToolBash,
        ["tool-bash"] = MascotVisualState.ToolBash,
        ["bash"] = MascotVisualState.ToolBash,
        ["cachejackpot"] = MascotVisualState.CacheJackpot,
        ["cache-jackpot"] = MascotVisualState.CacheJackpot,
        ["cache"] = MascotVisualState.CacheJackpot,
        ["highcontext"] = MascotVisualState.HighContext,
        ["high-context"] = MascotVisualState.HighContext,
        ["context"] = MascotVisualState.HighContext,
        ["compacting"] = MascotVisualState.Compacting,
        ["compact"] = MascotVisualState.Compacting,
        ["restored"] = MascotVisualState.Restored,
        ["undo"] = MascotVisualState.Undo,
        ["abort"] = MascotVisualState.Abort,
        ["aborted"] = MascotVisualState.Abort,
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
        [MascotQuipEvent.Restored] = MascotVisualState.Restored,
        [MascotQuipEvent.Error] = MascotVisualState.Error,
        [MascotQuipEvent.Sleep] = MascotVisualState.Sleep,
        [MascotQuipEvent.Boop] = MascotVisualState.Boop,
        [MascotQuipEvent.CacheHit] = MascotVisualState.CacheJackpot,
        [MascotQuipEvent.LongWait] = MascotVisualState.Working,
        [MascotQuipEvent.ContextHigh] = MascotVisualState.HighContext,
        [MascotQuipEvent.Undo] = MascotVisualState.Undo,
        [MascotQuipEvent.Abort] = MascotVisualState.Abort,
        [MascotQuipEvent.Night] = MascotVisualState.Sleep,
    };

    private static readonly Dictionary<MascotQuipEvent, MascotVisualState> QuipOverlayStates = new()
    {
        [MascotQuipEvent.Reconnecting] = MascotVisualState.Reconnecting,
        [MascotQuipEvent.Approval] = MascotVisualState.Approval,
        [MascotQuipEvent.Permission] = MascotVisualState.Approval,
        [MascotQuipEvent.Subagents] = MascotVisualState.Subagents,
        [MascotQuipEvent.Error] = MascotVisualState.Error,
        [MascotQuipEvent.Abort] = MascotVisualState.Abort,
        [MascotQuipEvent.CacheHit] = MascotVisualState.CacheJackpot,
        [MascotQuipEvent.ContextHigh] = MascotVisualState.HighContext,
        [MascotQuipEvent.LongWait] = MascotVisualState.Working,
        [MascotQuipEvent.Restored] = MascotVisualState.Restored,
        [MascotQuipEvent.Undo] = MascotVisualState.Undo,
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
        "usertyping",
        "streaming",
        "toolread",
        "tooledit",
        "toolbash",
        "cachejackpot",
        "highcontext",
        "compacting",
        "restored",
        "undo",
        "abort",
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

        if (mode == StatusBarMode.Compacting)
        {
            return MascotVisualState.Compacting;
        }

        return mode == StatusBarMode.Running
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
