using System.Text;
using Harbor.DesignSystem;
using Harbor.Tui.CellForge.Brand;
using Harbor.Tui.CellForge.Raster;
using Harbor.Tui.CellForge.Raster.Welcome;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Ui.App.Welcome;
using EngineCells = Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Welcome;

/// <summary>
/// One pure welcome stage frame: which scene, the frame clock, the motion
/// preference and the cell fallback dialect. T4b and T6 build this per frame
/// and pass it to <see cref="WelcomeStagePanel.PaintStage"/>; the panel owns
/// no session and no frame loop.
/// </summary>
public readonly record struct WelcomeStageFrame(
    WelcomeSceneId SceneId,
    long TimeMs,
    bool ReducedMotion,
    CellFallbackMode FallbackMode = CellFallbackMode.HalfBlock,
    bool TrueColor = true);

/// <summary>
/// Full-viewport welcome stage painter. Paint order is the
/// <see cref="WelcomeLayerStack"/> order: clean scene root through the raster
/// cell fallback, the single optional post-effect underneath the overlay,
/// then the logo and input card last. The card and text are never transformed
/// by effects, and the overlay rects stay inside the scene keep-out zones.
/// </summary>
/// <remarks>
/// T4b/T6 hooks: call <see cref="PaintStage"/> with the session paint buffer
/// and the full viewport rect while the timeline is empty; use
/// <see cref="GetOverlayExclusions"/> to tile or exclude Kitty scene bitmaps
/// (when <see cref="KittyAvailable"/> is set the host owns bitmap placement
/// and this panel still paints correct cells underneath); read
/// <see cref="LastLayout"/> for damage and hit rects. Reduced motion freezes
/// the scene clock and disables the post-effect.
/// </remarks>
public sealed class WelcomeStagePanel
{
    private readonly EngineCells.ScreenBuffer _sceneCells = new(1, 1);
    private EngineCells.Cell[] _rowBuffer = [];

    private bool _cacheValid;
    private WelcomeSceneId _cacheScene;
    private int _cacheWidth;
    private int _cacheHeight;
    private long _cacheTimeMs;
    private bool _cacheReduced;
    private CellFallbackMode _cacheMode;
    private bool _cacheTrueColor;
    private bool _cacheKitty;
    private byte _cacheLight;
    private byte _cacheWater;
    private byte _cacheParticles;
    private byte _cacheMascot;
    private byte _cachePostFx;

    /// <summary>Layer enable and intensity switches for this stage.</summary>
    public WelcomeLayerStack Layers { get; } = WelcomeLayerStack.DefaultFor(MotionPreference.ReducedMotion);

    /// <summary>Logo and input card overlay painter.</summary>
    public WelcomeInputCard InputCard { get; } = new();

    /// <summary>Scene painter registry (six approved scenes by default).</summary>
    public IWelcomeSceneRenderer SceneRenderer { get; set; } = new WelcomeSceneRenderer();

    /// <summary>Cell fallback used when no pixel protocol is available.</summary>
    public ICellFallbackRenderer CellFallback { get; set; } = new SceneCellAdapter();

    /// <summary>
    /// Set by the host when Kitty bitmap tiles are actually covering the stage
    /// this frame. When false (no protocol, or an overlay hides the bitmaps)
    /// the cell fallback is the visible surface and must re-render with the
    /// clock; when true the cells underneath are cached and T4b tiles them
    /// around <see cref="GetOverlayExclusions"/>.
    /// </summary>
    public bool KittyAvailable { get; set; }

    /// <summary>Scene used by the convenience <see cref="Paint"/> overload.</summary>
    public WelcomeSceneId SceneId { get; set; } = WelcomeSceneId.BeaconHeart;

    /// <summary>Clock for the convenience overload (milliseconds).</summary>
    public long NowMs { get; set; }

    /// <summary>Mascot art direction forwarded into each scene frame.</summary>
    public MascotArtStyle ArtStyle { get; set; } = MascotArtStyle.HarborMix;

    /// <summary>Layout from the last paint (default when nothing painted).</summary>
    public WelcomeOverlayLayout LastLayout { get; private set; }

    /// <summary>Mascot keep-out rectangle from the last paint, clipped to the stage area.</summary>
    public Rect LastMascotRect { get; private set; }

    /// <summary>Scene painted on the last frame.</summary>
    public WelcomeSceneId LastSceneId { get; private set; }

    /// <summary>True when the last paint produced a stage.</summary>
    public bool Visible { get; private set; }

    /// <summary>
    /// Computes the scene's mascot cell rectangle inside <paramref name="area"/>.
    /// Used by the shell layout contract to assert mascot ∩ panel = ∅ without painting.
    /// </summary>
    public Rect ComputeMascotRect(Rect area, WelcomeSceneId sceneId)
    {
        if (area.Width <= 0 || area.Height <= 0)
        {
            return default;
        }

        if (SceneRenderer.GetScene(sceneId) is not IWelcomeMascotProtection protection)
        {
            return default;
        }

        var cells = protection.GetMascotCellRect(area.Width, area.Height);
        var rect = new Rect(area.X + cells.X, area.Y + cells.Y, cells.Width, cells.Height);
        return rect.Intersect(area);
    }

    /// <summary>Paints the stage with the panel <see cref="SceneId"/> and <see cref="NowMs"/>.</summary>
    public void Paint(ScreenBuffer buffer, Rect area, ComposerController composer, in WelcomeInputProjection input) =>
        PaintStage(
            buffer,
            area,
            new WelcomeStageFrame(SceneId, NowMs, MotionPreference.ReducedMotion),
            composer,
            input);

    /// <summary>
    /// Pure stage paint: fills <paramref name="area"/> with the selected scene
    /// (or plain canvas when the scene root layer is off), applies the
    /// post-effect underlay, then paints the overlay last.
    /// </summary>
    public void PaintStage(
        ScreenBuffer buffer,
        Rect area,
        WelcomeStageFrame frame,
        ComposerController composer,
        in WelcomeInputProjection input)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        ArgumentNullException.ThrowIfNull(composer);
        Visible = false;
        LastLayout = default;
        LastMascotRect = default;
        LastSceneId = frame.SceneId;

        Rect clipped = area.Intersect(new Rect(0, 0, buffer.Cols, buffer.Rows));
        if (clipped.Width <= 0 || clipped.Height <= 0)
        {
            return;
        }

        LastMascotRect = ComputeMascotRect(clipped, frame.SceneId);

        bool reduced = frame.ReducedMotion || MotionPreference.ReducedMotion;
        long effectiveTime = reduced ? 0 : frame.TimeMs;
        WelcomeOverlayLayout layout = WelcomeInputCard.ComputeLayout(clipped, composer);
        LastLayout = layout;

        if (!Layers.IsEnabled(WelcomeLayerId.SceneRoot) || Layers.EffectiveIntensity(WelcomeLayerId.SceneRoot, reduced) <= 0f)
        {
            var canvasCell = Cell.From(new Rune(' '), new CellStyle(bg: ChatPalette.Bg));
            buffer.Fill(clipped, canvasCell);
            _cacheValid = false;
        }
        else
        {
            EnsureSceneCells(clipped, frame, reduced, effectiveTime, layout);
            CopySceneCells(buffer, clipped);
        }

        if (Layers.IsEnabled(WelcomeLayerId.Overlay)
            && Layers.EffectiveIntensity(WelcomeLayerId.Overlay, reduced) > 0f
            && layout.IsValid)
        {
            InputCard.Paint(buffer, clipped, composer, input);
        }

        Visible = true;
    }

    /// <summary>
    /// Overlay rectangles (logo, card, model line, hints) for the given stage
    /// area, for Kitty tiling exclusions and damage tracking in T4b/T6.
    /// </summary>
    public IReadOnlyList<Rect> GetOverlayExclusions(Rect area, ComposerController? composer = null)
    {
        WelcomeOverlayLayout layout = WelcomeInputCard.ComputeLayout(area, composer);
        if (!layout.IsValid)
        {
            return [];
        }

        return [layout.Logo, layout.Card, layout.ModelLine, layout.Hints];
    }

    /// <summary>Invalidates the cached scene cells (scene, size or layer change).</summary>
    public void InvalidateSceneCache() => _cacheValid = false;

    private void EnsureSceneCells(Rect clipped, WelcomeStageFrame frame, bool reduced, long effectiveTime, WelcomeOverlayLayout layout)
    {
        WelcomeLayerIntensities intensities = Layers.ToSceneIntensities(reduced);
        byte light = Quantize(intensities.Light);
        byte water = Quantize(intensities.Water);
        byte particles = Quantize(intensities.Particles);
        byte mascot = Quantize(intensities.Mascot);
        byte postFx = Quantize(intensities.PostFx);

        if (_cacheValid
            && _cacheScene == frame.SceneId
            && _cacheWidth == clipped.Width
            && _cacheHeight == clipped.Height
            && _cacheKitty == KittyAvailable
            && (KittyAvailable || _cacheTimeMs == effectiveTime)
            && _cacheReduced == reduced
            && _cacheMode == frame.FallbackMode
            && _cacheTrueColor == frame.TrueColor
            && _cacheLight == light
            && _cacheWater == water
            && _cacheParticles == particles
            && _cacheMascot == mascot
            && _cachePostFx == postFx)
        {
            return;
        }

        if (_sceneCells.Cols != clipped.Width || _sceneCells.Rows != clipped.Height)
        {
            _sceneCells.Resize(clipped.Width, clipped.Height);
        }

        HarborTheme theme = TerminalColorPalette.Current;
        var sceneInk = new Harbor.Tui.CellForge.Capabilities.RgbColor(theme.Text.R, theme.Text.G, theme.Text.B);
        var scenePaper = new Harbor.Tui.CellForge.Capabilities.RgbColor(theme.Background.R, theme.Background.G, theme.Background.B);
        var sceneAccent = new Harbor.Tui.CellForge.Capabilities.RgbColor(theme.Accent.R, theme.Accent.G, theme.Accent.B);
        var sceneFrame = new WelcomeSceneFrame(
            effectiveTime,
            reduced,
            sceneInk,
            scenePaper,
            sceneAccent,
            clipped.Width,
            clipped.Height,
            WelcomeSceneIds.MascotFor(frame.SceneId),
            MascotVisualState.Idle,
            ArtStyle,
            intensities);
        var options = new CellFallbackOptions(frame.FallbackMode, frame.TrueColor, reduced, 1f);
        CellFallback.RenderScene(
            SceneRenderer,
            frame.SceneId,
            sceneFrame,
            _sceneCells,
            new EngineCells.Rect(0, 0, clipped.Width, clipped.Height),
            options);

        if (postFx > 0 && !reduced)
        {
            ApplyPostFx(clipped, layout, intensities.PostFx, effectiveTime);
        }

        _cacheValid = true;
        _cacheScene = frame.SceneId;
        _cacheWidth = clipped.Width;
        _cacheHeight = clipped.Height;
        _cacheTimeMs = effectiveTime;
        _cacheReduced = reduced;
        _cacheMode = frame.FallbackMode;
        _cacheTrueColor = frame.TrueColor;
        _cacheKitty = KittyAvailable;
        _cacheLight = light;
        _cacheWater = water;
        _cacheParticles = particles;
        _cacheMascot = mascot;
        _cachePostFx = postFx;
    }

    private void CopySceneCells(ScreenBuffer buffer, Rect clipped)
    {
        for (int y = 0; y < clipped.Height; y++)
        {
            int destY = clipped.Y + y;
            for (int x = 0; x < clipped.Width; x++)
            {
                EngineCells.Cell cell = _sceneCells.Get(x, y);
                buffer.At(clipped.X + x, destY) = Cell.FromRaw(cell.Rune, cell.Fg, cell.Bg, cell.Flags, cell.Width);
            }
        }
    }

    /// <summary>
    /// The one optional post-effect: deterministic per-row horizontal shear
    /// plus a sparse tear flicker. Runs on cached scene cells before the
    /// overlay paints, and skips every overlay rectangle, so card and text
    /// cells can never be transformed.
    /// </summary>
    private void ApplyPostFx(Rect clipped, WelcomeOverlayLayout layout, float intensity, long timeMs)
    {
        if (_rowBuffer.Length < clipped.Width)
        {
            _rowBuffer = new EngineCells.Cell[clipped.Width];
        }

        Rect mascot = default;
        if (SceneRenderer.GetScene(LastSceneId) is IWelcomeMascotProtection protection)
        {
            Harbor.Tui.CellForge.Rendering.Rect cells = protection.GetMascotCellRect(clipped.Width, clipped.Height);
            mascot = new Rect(cells.X, cells.Y, cells.Width, cells.Height);
        }

        int maxShift = Math.Max(1, (int)(3f * Math.Clamp(intensity, 0f, 1f) + 0.5f));
        if (mascot.Width > 0 && mascot.Height > 0)
        {
            int left = Math.Max(0, mascot.X - maxShift);
            int right = Math.Min(clipped.Width, mascot.Right + maxShift);
            mascot = new Rect(left, mascot.Y, Math.Max(0, right - left), mascot.Height);
        }

        long bucket = timeMs / 90;
        for (int y = 0; y < clipped.Height; y++)
        {
            uint hash = Mix((uint)y, (uint)bucket, 0x51u);
            bool displaced = (hash & 0x7u) == 0u;
            int shift = displaced ? (int)(hash % (uint)((maxShift * 2) + 1)) - maxShift : 0;
            bool tearRow = displaced && (hash & 0x1Fu) == 0u && intensity > 0.4f;
            if (shift == 0 && !tearRow)
            {
                continue;
            }

            for (int x = 0; x < clipped.Width; x++)
            {
                _rowBuffer[x] = _sceneCells.Get(x, y);
            }

            for (int x = 0; x < clipped.Width; x++)
            {
                if (IsOverlayCell(layout, clipped, x, y)
                    || (mascot.Width > 0 && mascot.Height > 0 && Contains(mascot, x, y)))
                {
                    continue;
                }

                int srcX = Math.Clamp(x - shift, 0, clipped.Width - 1);
                EngineCells.Cell src = _rowBuffer[srcX];
                if (tearRow && (Mix((uint)x, (uint)y, (uint)bucket) & 0x7u) == 0u)
                {
                    src = EngineCells.Cell.FromRaw(' ', 0, src.Bg, 0, EngineCells.Cell.Narrow);
                }

                _sceneCells.At(x, y) = src;
            }
        }
    }

    private static bool IsOverlayCell(WelcomeOverlayLayout layout, Rect clipped, int x, int y)
    {
        int absX = clipped.X + x;
        int absY = clipped.Y + y;
        return Contains(layout.Stack, absX, absY)
            || Contains(layout.Logo, absX, absY)
            || Contains(layout.Card, absX, absY)
            || Contains(layout.ModelLine, absX, absY)
            || Contains(layout.Hints, absX, absY);
    }

    private static bool Contains(Rect rect, int x, int y) =>
        rect.Width > 0 && rect.Height > 0 && x >= rect.X && x < rect.Right && y >= rect.Y && y < rect.Bottom;

    private static byte Quantize(float value) => (byte)Math.Round(Math.Clamp(value, 0f, 1f) * 255f);

    private static uint Mix(uint x, uint y, uint z)
    {
        uint h = (x * 374761393u) + (y * 668265263u) + (z * 2246822519u);
        h ^= h >> 13;
        h *= 1274126177u;
        h ^= h >> 16;
        return h;
    }
}

