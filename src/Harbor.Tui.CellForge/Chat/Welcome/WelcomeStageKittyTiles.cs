using Harbor.DesignSystem;
using Harbor.Tui.CellForge.Brand;
using Harbor.Tui.CellForge.Raster;
using Harbor.Tui.CellForge.Raster.Welcome;
using Harbor.Ui.Framework.Rendering;
using Harbor.Ui.Framework.Rendering.Widgets;

namespace Harbor.Tui.CellForge.Welcome;

/// <summary>
/// Places the welcome scene as Kitty bitmap tiles around the exact painted
/// overlay rects (logo wordmark, card, model line, hints) so cell-painted
/// overlay content is never under a Skip mask and the artwork shows through
/// every gap between them. Tile PNGs are cached by scene
/// clock bucket and content hash; when the stage stops painting, placements
/// vanish and the inline-image layer deletes the ids and repaints the cells.
/// </summary>
public sealed class WelcomeStageKittyTiles
{
    private const int MaxTiles = 16;
    /// <summary>Kitty scene refresh bucket in milliseconds (~30 Hz).</summary>
    public const int RefreshBucketMs = 33;

    private readonly Canvas _sceneCanvas = new(1, 1);
    private readonly Rect[] _tileRects = new Rect[MaxTiles];
    private readonly byte[]?[] _payloads = new byte[]?[MaxTiles];
    private readonly Rect[] _payloadRects = new Rect[MaxTiles];
    private readonly ulong[] _payloadHashes = new ulong[MaxTiles];
    private readonly ulong[] _payloadCanvasHashes = new ulong[MaxTiles];
    private uint[] _tilePixels = [];
    private byte[] _pngScratch = [];

    private bool _sceneValid;
    private WelcomeSceneId _sceneId;
    private int _sceneCols;
    private int _sceneRows;
    private long _timeBucket;
    private bool _sceneReduced;
    private MascotArtStyle _sceneStyle;
    private uint _sceneInk;
    private uint _scenePaper;
    private uint _sceneAccent;
    private ulong _canvasHash;
    private byte _sceneLight;
    private byte _sceneWater;
    private byte _sceneParticles;
    private byte _sceneMascot;
    private byte _scenePostFx;
    private uint[] _postFxRow = [];

    /// <summary>Number of tiles placed on the last painted frame.</summary>
    public int TileCount { get; private set; }

    /// <summary>True when the last Paint call placed Kitty tiles.</summary>
    public bool LastFramePlaced { get; private set; }

    /// <summary>Tiles PNG-encoded on the last Paint call (test instrumentation).</summary>
    internal int EncodedTileCount { get; private set; }

    /// <summary>Tiles whose cached payload was reused unchanged on the last Paint call (test instrumentation).</summary>
    internal int ReusedTileCount { get; private set; }

    /// <summary>Drops cached placements and scene state on handoff or cancel.</summary>
    public void Reset()
    {
        TileCount = 0;
        LastFramePlaced = false;
        EncodedTileCount = 0;
        ReusedTileCount = 0;
        _sceneValid = false;
        _canvasHash = 0;
        for (int i = 0; i < MaxTiles; i++)
        {
            _tileRects[i] = default;
            _payloads[i] = null;
            _payloadRects[i] = default;
            _payloadHashes[i] = 0;
            _payloadCanvasHashes[i] = 0;
        }
    }

    /// <summary>
    /// Places cached scene tiles for the current welcome frame, or clears the
    /// placement set when Kitty is unavailable, disabled or no scene is painted.
    /// </summary>
    public void Paint(
        IInlineImageSink? images,
        WelcomeStagePanel stage,
        in WelcomeStageFrame frame,
        Rect area,
        bool kittyEnabled)
    {
        ArgumentNullException.ThrowIfNull(stage);
        TileCount = 0;
        LastFramePlaced = false;
        EncodedTileCount = 0;
        ReusedTileCount = 0;
        if (!kittyEnabled
            || images is not { Enabled: true }
            || !stage.Visible
            || !stage.Layers.IsEnabled(WelcomeLayerId.SceneRoot)
            || !stage.LastLayout.IsValid)
        {
            return;
        }

        int tileCount = BuildTiles(stage, area);
        if (tileCount <= 0)
        {
            return;
        }

        bool reduced = frame.ReducedMotion;
        long bucket = reduced ? 0 : (Math.Max(0, frame.TimeMs) / RefreshBucketMs) * RefreshBucketMs;
        HarborTheme theme = TerminalColorPalette.Current;
        var intensities = stage.Layers.ToSceneIntensities(reduced);
        if (!EnsureScene(stage, frame, area, reduced, bucket, theme, intensities))
        {
            return;
        }

        int scaleX = SceneScaleX(area);
        int scaleY = SceneScaleY(area);
        for (int i = 0; i < tileCount; i++)
        {
            Rect placement = images.ClipToFrame(_tileRects[i]);
            if (placement.Width <= 0 || placement.Height <= 0)
            {
                continue;
            }

            byte[]? payload = _payloads[i];
            if (payload is null
                || _payloadRects[i] != placement
                || _payloadCanvasHashes[i] != _canvasHash)
            {
                payload = ResolveTilePayload(i, area, placement, scaleX, scaleY, images);
                _payloadRects[i] = placement;
                _payloadCanvasHashes[i] = payload is null ? 0 : _canvasHash;
            }
            else
            {
                ReusedTileCount++;
            }

            if (payload is null)
            {
                continue;
            }

            images.Place(placement, payload, 0);
            TileCount++;
        }

        LastFramePlaced = TileCount > 0;
    }

    private int BuildTiles(WelcomeStagePanel stage, Rect area)
    {
        Rect clipped = area;
        if (clipped.Width <= 0 || clipped.Height <= 0)
        {
            return 0;
        }

        Span<Rect> exclusions = stackalloc Rect[4];
        int exclusionCount = 0;
        AddExclusion(ref exclusionCount, exclusions, stage.InputCard.LastLogoPaint, clipped);
        AddExclusion(ref exclusionCount, exclusions, stage.LastLayout.Card, clipped);
        AddExclusion(ref exclusionCount, exclusions, stage.InputCard.LastModelPaint, clipped);
        AddExclusion(ref exclusionCount, exclusions, stage.InputCard.LastHintsPaint, clipped);
        if (exclusionCount == 0)
        {
            _tileRects[0] = clipped;
            return 1;
        }

        Span<int> cuts = stackalloc int[10];
        int cutCount = 0;
        cuts[cutCount++] = clipped.Y;
        cuts[cutCount++] = clipped.Bottom;
        for (int i = 0; i < exclusionCount; i++)
        {
            Rect ex = exclusions[i];
            if (ex.Y > clipped.Y && ex.Y < clipped.Bottom)
            {
                cuts[cutCount++] = ex.Y;
            }

            if (ex.Bottom > clipped.Y && ex.Bottom < clipped.Bottom)
            {
                cuts[cutCount++] = ex.Bottom;
            }
        }

        SortUnique(cuts, ref cutCount);
        Span<int> starts = stackalloc int[4];
        Span<int> ends = stackalloc int[4];
        int count = 0;
        for (int band = 0; band < cutCount - 1 && count < MaxTiles; band++)
        {
            int y0 = cuts[band];
            int y1 = cuts[band + 1];
            if (y1 <= y0)
            {
                continue;
            }

            int intervalCount = 0;
            for (int i = 0; i < exclusionCount; i++)
            {
                Rect ex = exclusions[i];
                if (ex.Y < y1 && ex.Bottom > y0)
                {
                    starts[intervalCount] = Math.Max(clipped.X, ex.X);
                    ends[intervalCount] = Math.Min(clipped.Right, ex.Right);
                    intervalCount++;
                }
            }

            for (int i = 1; i < intervalCount; i++)
            {
                int keyStart = starts[i];
                int keyEnd = ends[i];
                int j = i - 1;
                while (j >= 0 && starts[j] > keyStart)
                {
                    starts[j + 1] = starts[j];
                    ends[j + 1] = ends[j];
                    j--;
                }

                starts[j + 1] = keyStart;
                ends[j + 1] = keyEnd;
            }

            int cursor = clipped.X;
            for (int i = 0; i < intervalCount && count < MaxTiles; i++)
            {
                if (starts[i] > cursor)
                {
                    _tileRects[count++] = new Rect(cursor, y0, starts[i] - cursor, y1 - y0);
                }

                if (ends[i] > cursor)
                {
                    cursor = ends[i];
                }
            }

            if (cursor < clipped.Right && count < MaxTiles)
            {
                _tileRects[count++] = new Rect(cursor, y0, clipped.Right - cursor, y1 - y0);
            }
        }

        if (count == 0)
        {
            _tileRects[0] = clipped;
            return 1;
        }

        return count;
    }

    private static void AddExclusion(ref int count, Span<Rect> target, Rect rect, Rect area)
    {
        if (rect.Width <= 0 || rect.Height <= 0 || count >= target.Length)
        {
            return;
        }

        Rect clipped = rect.Intersect(area);
        if (clipped.Width > 0 && clipped.Height > 0)
        {
            target[count++] = clipped;
        }
    }

    private static void SortUnique(Span<int> values, ref int count)
    {
        for (int i = 1; i < count; i++)
        {
            int key = values[i];
            int j = i - 1;
            while (j >= 0 && values[j] > key)
            {
                values[j + 1] = values[j];
                j--;
            }

            values[j + 1] = key;
        }

        if (count <= 1)
        {
            return;
        }

        int unique = 1;
        for (int i = 1; i < count; i++)
        {
            if (values[i] != values[unique - 1])
            {
                values[unique++] = values[i];
            }
        }

        count = unique;
    }

    private bool EnsureScene(
        WelcomeStagePanel stage,
        in WelcomeStageFrame frame,
        Rect area,
        bool reduced,
        long bucket,
        HarborTheme theme,
        WelcomeLayerIntensities intensities)
    {
        byte light = Quantize(intensities.Light);
        byte water = Quantize(intensities.Water);
        byte particles = Quantize(intensities.Particles);
        byte mascot = Quantize(intensities.Mascot);
        byte postFx = Quantize(intensities.PostFx);
        uint ink = Project(theme.Text);
        uint paper = Project(theme.Background);
        uint accent = Project(theme.Accent);
        if (_sceneValid
            && _sceneId == frame.SceneId
            && _sceneCols == area.Width
            && _sceneRows == area.Height
            && _timeBucket == bucket
            && _sceneReduced == reduced
            && _sceneStyle == stage.ArtStyle
            && _sceneLight == light
            && _sceneWater == water
            && _sceneParticles == particles
            && _sceneMascot == mascot
            && _scenePostFx == postFx
            && _sceneInk == ink
            && _scenePaper == paper
            && _sceneAccent == accent)
        {
            return true;
        }

        int scaleX = SceneScaleX(area);
        int scaleY = SceneScaleY(area);
        int canvasWidth = area.Width * scaleX;
        int canvasHeight = area.Height * scaleY;
        if (canvasWidth <= 0 || canvasHeight <= 0
            || canvasWidth > Canvas.MaxWidth || canvasHeight > Canvas.MaxHeight)
        {
            return false;
        }

        _sceneCanvas.Resize(canvasWidth, canvasHeight);
        var sceneInk = new Harbor.Tui.CellForge.Capabilities.RgbColor(theme.Text.R, theme.Text.G, theme.Text.B);
        var scenePaper = new Harbor.Tui.CellForge.Capabilities.RgbColor(theme.Background.R, theme.Background.G, theme.Background.B);
        var sceneAccent = new Harbor.Tui.CellForge.Capabilities.RgbColor(theme.Accent.R, theme.Accent.G, theme.Accent.B);
        var sceneFrame = new WelcomeSceneFrame(
            reduced ? 0 : bucket,
            reduced,
            sceneInk,
            scenePaper,
            sceneAccent,
            area.Width,
            area.Height,
            WelcomeSceneCatalog.MascotFor(frame.SceneId),
            MascotVisualState.Idle,
            stage.ArtStyle,
            intensities);
        stage.SceneRenderer.Render(_sceneCanvas, frame.SceneId, sceneFrame);
        if (!reduced && postFx > 0)
        {
            Rect protect = default;
            if (stage.SceneRenderer.GetScene(frame.SceneId) is Harbor.Tui.CellForge.Raster.Welcome.IWelcomeMascotProtection protection)
            {
                Harbor.Tui.CellForge.Rendering.Rect cells = protection.GetMascotCellRect(area.Width, area.Height);
                protect = new Rect(
                    cells.X * scaleX,
                    cells.Y * scaleY,
                    Math.Max(1, cells.Width * scaleX),
                    Math.Max(1, cells.Height * scaleY));
            }

            ApplyRasterPostFx(_sceneCanvas, intensities.PostFx, bucket, paper, protect);
        }

        _canvasHash = _sceneCanvas.ComputeHash();
        _sceneValid = true;
        _sceneId = frame.SceneId;
        _sceneCols = area.Width;
        _sceneRows = area.Height;
        _timeBucket = bucket;
        _sceneReduced = reduced;
        _sceneStyle = stage.ArtStyle;
        _sceneLight = light;
        _sceneWater = water;
        _sceneParticles = particles;
        _sceneMascot = mascot;
        _scenePostFx = postFx;
        _sceneInk = ink;
        _scenePaper = paper;
        _sceneAccent = accent;
        return true;
    }

    private byte[]? ResolveTilePayload(
        int index,
        Rect area,
        Rect placement,
        int scaleX,
        int scaleY,
        IInlineImageSink images)
    {
        int width = placement.Width * scaleX;
        int height = placement.Height * scaleY;
        if (width <= 0 || height <= 0)
        {
            _payloadHashes[index] = 0;
            return null;
        }

        int needed = width * height;
        if (_tilePixels.Length < needed)
        {
            _tilePixels = new uint[needed];
        }

        int canvasWidth = _sceneCanvas.Width;
        int sourceX = (placement.X - area.X) * scaleX;
        int sourceY = (placement.Y - area.Y) * scaleY;
        ReadOnlySpan<uint> pixels = _sceneCanvas.Pixels;
        ulong tileHash = (0xCBF2_9CE4_8422_2325UL ^ (ulong)(uint)needed) * 0x0000_0100_0000_01B3UL;
        for (int row = 0; row < height; row++)
        {
            int dstRow = row * width;
            int sy = sourceY + row;
            for (int col = 0; col < width; col++)
            {
                int sx = sourceX + col;
                uint value = sx >= 0 && sy >= 0 && sx < _sceneCanvas.Width && sy < _sceneCanvas.Height
                    ? pixels[(sy * canvasWidth) + sx]
                    : 0u;
                _tilePixels[dstRow + col] = value;
                tileHash = (tileHash ^ value) * 0x0000_0100_0000_01B3UL;
            }
        }

        byte[]? cached = _payloads[index];
        if (cached is not null && _payloadHashes[index] == tileHash && _payloadRects[index] == placement)
        {
            ReusedTileCount++;
            return cached;
        }

        int pngCapacity = PngOutput.MaxEncodedLength(width, height);
        if (_pngScratch.Length < pngCapacity)
        {
            _pngScratch = new byte[pngCapacity];
        }

        int pngLength = PngOutput.EncodeArgbInto(_tilePixels.AsSpan(0, needed), width, height, _pngScratch);
        byte[]? payload = images.TryEncode(
            "welcome-scene.png",
            "image/png",
            _pngScratch.AsSpan(0, pngLength),
            placement.Width,
            placement.Height,
            0,
            out byte[]? encoded)
            ? encoded
            : null;
        _payloads[index] = payload;
        _payloadHashes[index] = payload is null ? 0 : tileHash;
        EncodedTileCount++;
        return payload;
    }


    /// <summary>
    /// Raster twin of the cell post-effect: sparse horizontal row shear plus
    /// dark tear rows on the scene bitmap before it is tiled around the overlay.
    /// Overlay cells are never part of any tile, so logo/card/text stay clean.
    /// </summary>
    private void ApplyRasterPostFx(Canvas canvas, float intensity, long timeMs, uint paper, Rect protect)
    {
        int width = canvas.Width;
        int height = canvas.Height;
        if (width <= 0 || height <= 0 || intensity <= 0f)
        {
            return;
        }

        float clamped = Math.Clamp(intensity, 0f, 1f);
        long bucket = timeMs / 90;
        int scale = Math.Max(1, width / 150);
        int maxShift = Math.Max(1, (int)((3f * clamped) + 0.5f) * scale);
        if (protect.Width > 0 && protect.Height > 0)
        {
            int left = Math.Max(0, protect.X - maxShift);
            int right = Math.Min(width, protect.Right + maxShift);
            protect = new Rect(left, protect.Y, Math.Max(0, right - left), protect.Height);
        }
        if (_postFxRow.Length < width)
        {
            _postFxRow = new uint[width];
        }

        Span<uint> pixels = canvas.Pixels;
        for (int y = 0; y < height; y++)
        {
            uint hash = PostFxMix((uint)y, (uint)bucket, 0x51u);
            bool displaced = (hash & 0x7u) == 0u;
            int shift = displaced ? (int)(hash % (uint)((maxShift * 2) + 1)) - maxShift : 0;
            bool tearRow = displaced && (hash & 0x1Fu) == 0u && clamped > 0.4f;
            if (shift == 0 && !tearRow)
            {
                continue;
            }

            int rowStart = y * width;
            pixels.Slice(rowStart, width).CopyTo(_postFxRow);
            for (int x = 0; x < width; x++)
            {
                if (protect.Width > 0 && protect.Height > 0 && protect.Contains(x, y))
                {
                    pixels[rowStart + x] = _postFxRow[x];
                    continue;
                }

                int sourceX = Math.Clamp(x - shift, 0, width - 1);
                uint source = _postFxRow[sourceX];
                if (tearRow && (PostFxMix((uint)x, (uint)y, (uint)bucket) & 0x7u) == 0u)
                {
                    source = paper;
                }

                pixels[rowStart + x] = source;
            }
        }
    }

    private static uint PostFxMix(uint x, uint y, uint z)
    {
        uint h = (x * 374761393u) + (y * 668265263u) + (z * 2246822519u);
        h ^= h >> 13;
        h *= 1274126177u;
        h ^= h >> 16;
        return h;
    }

    private static int SceneScaleX(Rect area) =>
        area.Width > 0 ? Math.Max(1, Math.Min(4, Canvas.MaxWidth / area.Width)) : 1;

    private static int SceneScaleY(Rect area) =>
        area.Height > 0 ? Math.Max(1, Math.Min(8, Canvas.MaxHeight / area.Height)) : 1;

    private static byte Quantize(float value) => (byte)Math.Round(Math.Clamp(value, 0f, 1f) * 255f);

    private static uint Project(Harbor.Ui.Framework.Projection.RgbColor color) =>
        0xFF00_0000u | ((uint)color.R << 16) | ((uint)color.G << 8) | color.B;
}
