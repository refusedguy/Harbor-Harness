using System;
using System.Numerics;

namespace Harbor.Tui.CellForge.Brand;

internal struct MascotRenderInput
{
    public MascotCandidateId Candidate;
    public MascotVisualState State;
    public MascotColorMode ColorMode;
    public float Time;
    public float LookX;
    public float LookY;
    public float Squash;
    public float GlassesSlide;
    public bool GlassesActive;
    public int ActiveTools;
    public int ActiveSubagents;
    public float CacheHitRatio;
    public bool ReducedMotion;
    public int IdleMicroScene;
    public MascotArtStyle ArtStyle;
    public MascotSdfModel? CustomModel;
    public bool SuppressMicroTags;
    public bool HideWater;
    public bool SuppressParticles;
    public uint OutlineRgb;
}

/// <summary>
/// Procedural SDF renderer with transparent background, 2×2 subpixels per cell,
/// hybrid quadrant/half-block cells, braille particle/beam overlays and bounded
/// custom SDF model support. All working buffers are allocated once in the
/// fixed maximum geometry; Render allocates nothing.
/// </summary>
internal sealed class MascotSdfRenderer
{
    public const int DefaultCols = 28;
    public const int DefaultRows = 9;
    public const int MinCols = 8;
    public const int MinRows = 4;
    public const int MaxCols = 64;
    public const int MaxRows = 32;
    public const int WaterRows = 2;

    private const int MaxPixelWidth = MaxCols * 2;
    private const int MaxPixelHeight = MaxRows * 2;
    private const int MaxCellCount = MaxCols * MaxRows;
    private const int BrailleBase = 0x2800;

    private const ulong FnvOffset = 0xCBF2_9CE4_8422_2325UL;
    private const ulong FnvPrime = 0x0000_0100_0000_01B3UL;
    private const int MaxSteps = 32;
    private const float HitEpsilon = 0.0018f;
    private const float MaxDistance = 3.2f;

    private static readonly Vector3 ViewDirection = Vector3.UnitZ;

    private const uint BubbleRgb = 0x96E1F5;
    private const uint SparkRgb = 0xFFC45A;
    private const uint OrbiterRgb = 0x78DCFA;
    private const uint EyeRgb = 0x0A0E16;
    private const uint WhiskerRgb = 0xD8E2EE;
    private const uint NoseRgb = 0x372026;
    private const uint PinkNoseRgb = 0xE58A8A;
    private const uint GlassesRgb = 0x05070C;
    private const uint GlassesGlintRgb = 0xDCEBFF;
    private const uint ZzzRgb = 0xCBD5E1;
    private const uint SweatRgb = 0x7DD3FC;
    private const uint GoldRgb = 0xFFC45A;
    private const uint EmeraldRgb = 0x10B981;
    private const uint RedRgb = 0xEF4444;
    private const uint AmberRgb = 0xF59E0B;
    private const uint CyanRgb = 0x38BDF8;
    private const uint OrangeRgb = 0xFF8A1E;
    private const uint ShellGlowRgb = 0xFF7A1A;
    private const uint VisorRgb = 0x062A33;
    private const uint VisorGlintRgb = 0x67E8F9;
    private const uint CatEyeRgb = 0xFACC15;
    private const uint WhiteRgb = 0xE2E8F0;

    private static readonly int[] QuadrantRunes =
    [
        MascotCell.Space, // 0
        0x2598, // 1 TL ▘
        0x259D, // 2 TR ▝
        0x2580, // 3 TL+TR ▀
        0x2596, // 4 BL ▖
        0x258C, // 5 TL+BL ▌
        0x259E, // 6 TR+BL ▞
        0x259B, // 7 TL+TR+BL ▛
        0x2597, // 8 BR ▗
        0x259A, // 9 TL+BR ▚
        0x2590, // 10 TR+BR ▐
        0x259C, // 11 TL+TR+BR ▜
        0x2584, // 12 BL+BR ▄
        0x2599, // 13 TL+BL+BR ▙
        0x259F, // 14 TR+BL+BR ▟
        MascotCell.FullBlock,
    ];

    private readonly uint[] _pixels = new uint[MaxPixelWidth * MaxPixelHeight];
    private readonly byte[] _hitMask = new byte[MaxPixelWidth * MaxPixelHeight];
    private readonly MascotCell[] _cells = new MascotCell[MaxCellCount];
    private readonly byte[] _brailleMask = new byte[MaxCellCount];
    private readonly uint[] _brailleColor = new uint[MaxCellCount];
    private readonly byte[] _brailleStrength = new byte[MaxCellCount];
    private readonly MascotFrameDerived _derived = new();

    private int _cols = DefaultCols;
    private int _rows = DefaultRows;
    private int _pixelWidth;
    private int _pixelHeight;
    private int _scenePixelHeight;
    private float _worldPerPixelX;
    private float _worldPerPixelY;
    private float _worldHalfHeight;
    private float _cellPixelAspect = 2f;
    private float _frameScale = 1f;
    private float _frameTranslateY;
    private MascotColorMode _colorMode;
    private MascotFrameInfo _frameInfo = MascotFrameInfo.Empty;
    private ulong _lastHash;
    private bool _hasRendered;
    private bool _hideWater;

    public MascotSdfRenderer(int cols, int rows, MascotColorMode colorMode)
    {
        _colorMode = colorMode;
        Resize(cols, rows);
    }

    /// <summary>When true, reclaim the reserved water rows for the scene.</summary>
    public bool HideWater
    {
        get => _hideWater;
        set
        {
            if (_hideWater != value)
            {
                _hideWater = value;
                Resize(_cols, _rows);
            }
        }
    }

    public int Cols => _cols;

    public int Rows => _rows;

    public MascotColorMode ColorMode
    {
        get => _colorMode;
        set => _colorMode = value;
    }

    public ulong FrameHash => _lastHash;

    public MascotFrameInfo FrameInfo => _frameInfo;

    public ReadOnlySpan<MascotCell> Cells => _cells.AsSpan(0, _cols * _rows);

    public void Resize(int cols, int rows)
    {
        _cols = Math.Clamp(cols, MinCols, MaxCols);
        _rows = Math.Clamp(rows, MinRows, MaxRows);
        _pixelWidth = _cols * 2;
        _pixelHeight = _rows * 2;
        _scenePixelHeight = (_rows - (_hideWater ? 0 : WaterRows)) * 2;
        _worldPerPixelX = (MascotScenes.WorldHalfWidth * 2f) / _pixelWidth;
        _worldPerPixelY = _worldPerPixelX * _cellPixelAspect;
        _worldHalfHeight = _scenePixelHeight * _worldPerPixelY * 0.5f;
        _hasRendered = false;
    }

    internal void SetCellPixelAspect(float aspect)
    {
        float clamped = Math.Clamp(aspect, 0.5f, 4f);
        if (MathF.Abs(_cellPixelAspect - clamped) < 1e-4f)
        {
            return;
        }

        _cellPixelAspect = clamped;
        Resize(_cols, _rows);
    }

    public bool Render(MascotRenderInput input, MascotParticleSystem particles)
    {
        MascotSceneParams scene = new()
        {
            Candidate = input.Candidate,
            State = input.State,
            Time = input.ReducedMotion ? 0f : input.Time,
            LookX = input.LookX,
            LookY = input.LookY,
            Squash = input.Squash,
            ActiveTools = input.ActiveTools,
            ActiveSubagents = input.ActiveSubagents,
            CacheHitRatio = input.CacheHitRatio,
            ReducedMotion = input.ReducedMotion,
            IdleMicroScene = input.IdleMicroScene,
            ArtStyle = input.ArtStyle,
            CustomModel = input.CustomModel,
            Derived = _derived,
            OutlineRgb = input.OutlineRgb,
        };
        MascotScenes.Prepare(ref scene);
        scene.ArtStyle = input.ArtStyle;
        MascotFrameFit fit = MascotFrameFitter.ApplyStyleAndFraming(
            ref scene,
            MascotScenes.WorldHalfWidth,
            _worldHalfHeight);
        _frameScale = fit.Valid ? fit.Scale : 1f;
        _frameTranslateY = fit.Valid ? fit.TranslateY : 0f;

        uint rimRgb = PackMascotColor(MascotPalette.RimColor(input.State, input.CacheHitRatio));
        int pixelW = _pixelWidth;
        int pixelH = _pixelHeight;
        int sceneH = _scenePixelHeight;

        Array.Clear(_pixels, 0, _pixels.Length);
        Array.Clear(_hitMask, 0, _hitMask.Length);
        Array.Clear(_brailleMask, 0, _brailleMask.Length);
        Array.Clear(_brailleColor, 0, _brailleColor.Length);
        Array.Clear(_brailleStrength, 0, _brailleStrength.Length);

        bool custom = scene.CustomModel is not null;
        for (int py = 0; py < sceneH; py++)
        {
            float wy = _worldHalfHeight - ((py + 0.5f) * _worldPerPixelY);
            for (int px = 0; px < pixelW; px++)
            {
                float wx = -MascotScenes.WorldHalfWidth + ((px + 0.5f) * _worldPerPixelX);
                Vector3 rayOrigin = new(wx, wy, 2.4f);
                uint color;
                bool hit;
                if (custom)
                {
                    color = TraceCustom(rayOrigin, scene, rimRgb, scene.CustomModel!, px, py, out hit);
                }
                else
                {
                    color = TraceScene(rayOrigin, ref scene, rimRgb, px, py, out hit);
                }

                if (!hit)
                {
                    color = 0;
                }
                else if (scene.Brightness != 1f)
                {
                    color = DimArgb(color, scene.Brightness);
                }

                Vector3 world = new(wx, wy, 0.25f);
                Vector3 model = MascotScenes.ToModelRef(world, ref scene);
                color = ApplyOverlay(color, hit, world, model, scene, input);
                int index = (py * MaxPixelWidth) + px;
                _pixels[index] = color;
                _hitMask[index] = hit ? (byte)1 : (byte)0;
            }
        }

        MascotFigurePostInput figureInput = new()
        {
            Candidate = input.Candidate,
            State = scene.State,
            Time = scene.Time,
            ReducedMotion = scene.ReducedMotion,
            RimRgb = rimRgb,
            Brightness = scene.Brightness,
            Width = pixelW,
            Height = pixelH,
            SceneHeight = sceneH,
            FrameScale = _frameScale,
            FrameTranslateY = _frameTranslateY,
        };
        MascotStyleKernel.ApplyFigurePost(
            scene.ArtStyle,
            _pixels.AsSpan(),
            _hitMask.AsSpan(),
            pixelW,
            pixelH,
            MaxPixelWidth,
            figureInput);

        bool water = !input.HideWater && (custom ? scene.CustomModel!.Water : true);
        if (water)
        {
            RenderWater(pixelW, pixelH, sceneH, scene, _pixels, MaxPixelWidth, cellInset: true);
        }

        _frameInfo = MascotFrameAnalyzerCore.Analyze(_hitMask.AsSpan(), pixelW, pixelH, MaxPixelWidth, sceneH, 2);

        bool particlesEnabled = !input.SuppressParticles && (custom ? scene.CustomModel!.Particles : true);
        bool drawParticles = particlesEnabled && !input.ReducedMotion;
        if (drawParticles)
        {
            particles.SyncMicroTags(input.State, MascotMicroTags.CachePercent(input.CacheHitRatio));
            DrawParticles(pixelW, pixelH, particles.Particles, rimRgb, input.ArtStyle, input.SuppressMicroTags);
        }

        if (scene.Candidate == MascotCandidateId.BeaconBuoy && pixelW <= 128)
        {
            // Hybrid cell output cannot represent smooth beam alpha; keep the
            // fallback beam sparse instead of turning it into an opaque wedge.
            for (int py = 0; py < pixelH; py++)
            {
                int row = py * MaxPixelWidth;
                for (int px = 0; px < pixelW; px++)
                {
                    int index = row + px;
                    if (_hitMask[index] != 0)
                    {
                        continue;
                    }

                    uint argb = _pixels[index];
                    uint alpha = argb >> 24;
                    if (alpha == 0 || alpha > 130u)
                    {
                        continue;
                    }

                    uint dimmed = (uint)((alpha * 0.18f) + 0.5f);
                    _pixels[index] = dimmed < 60u
                        ? 0u
                        : (dimmed << 24) | (argb & 0x00FF_FFFFu);
                }
            }
        }

        MascotStyleKit.ApplyOverlayDither(_pixels.AsSpan(), _hitMask.AsSpan(), pixelW, pixelH, MaxPixelWidth);
        MascotStyleKit.ApplyEdgeFade(_pixels.AsSpan(), _hitMask.AsSpan(), pixelW, pixelH, MaxPixelWidth, 4f);
        MascotStyleKit.SanitizeAlpha(_pixels.AsSpan(), pixelW, pixelH, MaxPixelWidth);

        MascotSilhouetteInput silhouetteInput = new()
        {
            Candidate = input.Candidate,
            State = scene.State,
            Time = scene.Time,
            ReducedMotion = scene.ReducedMotion,
            RimRgb = rimRgb,
            Width = pixelW,
            Height = pixelH,
            SceneHeight = sceneH,
            OutlineThickness = scene.ArtStyle == MascotArtStyle.HarborMix ? 1 : 2,
            OutlineRgb = scene.OutlineRgb,
        };
        MascotStyleKernel.ApplySilhouette(
            scene.ArtStyle,
            _pixels.AsSpan(),
            _hitMask.AsSpan(),
            pixelW,
            pixelH,
            MaxPixelWidth,
            silhouetteInput);

        if (drawParticles)
        {
            DrawTagPixels(pixelW, pixelH, particles.Particles, input.ArtStyle, input.SuppressMicroTags);
        }

        RasterizeBraille(scene);
        return ConvertToCells(input);
    }

    private bool ConvertToCells(MascotRenderInput input)
    {
        ulong hash = FnvOffset;
        int cellIndex = 0;
        for (int cy = 0; cy < _rows; cy++)
        {
            int topRow = cy * 2;
            int bottomRow = topRow + 1;
            for (int cx = 0; cx < _cols; cx++)
            {
                int leftX = cx * 2;
                uint tl = _pixels[(topRow * MaxPixelWidth) + leftX];
                uint tr = _pixels[(topRow * MaxPixelWidth) + leftX + 1];
                uint bl = _pixels[(bottomRow * MaxPixelWidth) + leftX];
                uint br = _pixels[(bottomRow * MaxPixelWidth) + leftX + 1];

                MascotCell cell;
                if (input.ColorMode == MascotColorMode.Ascii)
                {
                    cell = ConvertAsciiCell(tl, tr, bl, br);
                }
                else
                {
                    cell = ConvertColorCell(tl, tr, bl, br, input.ColorMode);

                    byte mask = _brailleMask[cellIndex];
                    if (mask != 0 && CanOverlayBraille(cell))
                    {
                        uint brailleRgb = _brailleColor[cellIndex];
                        if (brailleRgb == 0)
                        {
                            brailleRgb = WhiteRgb;
                        }

                        MascotColor fg = MascotColorMath.ToMascotColor(brailleRgb, input.ColorMode);
                        cell = new MascotCell(BrailleBase + mask, fg, MascotColor.Default);
                    }
                }

                _cells[cellIndex++] = cell;
                hash = (hash ^ (uint)cell.Rune) * FnvPrime;
                hash = (hash ^ cell.Fg.Raw) * FnvPrime;
                hash = (hash ^ cell.Bg.Raw) * FnvPrime;
            }
        }

        bool changed = !_hasRendered || hash != _lastHash;
        _lastHash = hash;
        _hasRendered = true;
        return changed;
    }

    private static bool CanOverlayBraille(MascotCell cell) => cell.Bg.IsDefault;

    private static MascotCell ConvertAsciiCell(uint tl, uint tr, uint bl, uint br)
    {
        float l0 = PixelLuminance(tl);
        float l1 = PixelLuminance(tr);
        float l2 = PixelLuminance(bl);
        float l3 = PixelLuminance(br);
        float luminance = (l0 + l1 + l2 + l3) * 0.25f;
        if (luminance <= 0.5f)
        {
            return MascotCell.Blank;
        }

        int rampIndex = (int)((luminance / 255f) * (MascotColorMath.AsciiRamp.Length - 1) + 0.5f);
        rampIndex = Math.Clamp(rampIndex, 0, MascotColorMath.AsciiRamp.Length - 1);
        return new MascotCell(MascotColorMath.AsciiRamp[rampIndex], MascotColor.Default, MascotColor.Default);
    }

    private static MascotCell ConvertColorCell(uint tl, uint tr, uint bl, uint br, MascotColorMode mode)
    {
        bool v0 = IsVisibleCellPixel(tl);
        bool v1 = IsVisibleCellPixel(tr);
        bool v2 = IsVisibleCellPixel(bl);
        bool v3 = IsVisibleCellPixel(br);
        int visibleCount = (v0 ? 1 : 0) + (v1 ? 1 : 0) + (v2 ? 1 : 0) + (v3 ? 1 : 0);
        if (visibleCount == 0)
        {
            return MascotCell.Blank;
        }

        uint c0 = v0 ? NormalizeCellRgb(tl) : 0;
        uint c1 = v1 ? NormalizeCellRgb(tr) : 0;
        uint c2 = v2 ? NormalizeCellRgb(bl) : 0;
        uint c3 = v3 ? NormalizeCellRgb(br) : 0;

        uint colorA = 0;
        uint colorB = 0;
        int colorCount = 0;
        if (v0)
        {
            AddColor(ref colorA, ref colorB, ref colorCount, c0);
        }

        if (v1)
        {
            AddColor(ref colorA, ref colorB, ref colorCount, c1);
        }

        if (v2)
        {
            AddColor(ref colorA, ref colorB, ref colorCount, c2);
        }

        if (v3)
        {
            AddColor(ref colorA, ref colorB, ref colorCount, c3);
        }

        bool hasTransparent = visibleCount < 4;
        int categories = colorCount + (hasTransparent ? 1 : 0);
        if (colorCount <= 2 && categories <= 2)
        {
            if (colorCount == 1 && visibleCount == 4)
            {
                MascotColor single = MascotColorMath.ToMascotColor(colorA, mode);
                return new MascotCell(MascotCell.FullBlock, single, single);
            }

            int maskA = 0;
            if (v0 && c0 == colorA)
            {
                maskA |= 1;
            }

            if (v1 && c1 == colorA)
            {
                maskA |= 2;
            }

            if (v2 && c2 == colorA)
            {
                maskA |= 4;
            }

            if (v3 && c3 == colorA)
            {
                maskA |= 8;
            }

            if (colorCount == 1)
            {
                int rune = QuadrantRunes[maskA];
                MascotColor fg = MascotColorMath.ToMascotColor(colorA, mode);
                return new MascotCell(rune, fg, MascotColor.Default);
            }

            int maskB = 0;
            if (v0 && c0 == colorB)
            {
                maskB |= 1;
            }

            if (v1 && c1 == colorB)
            {
                maskB |= 2;
            }

            if (v2 && c2 == colorB)
            {
                maskB |= 4;
            }

            if (v3 && c3 == colorB)
            {
                maskB |= 8;
            }

            if (maskA == 0 || maskB == 0)
            {
                // One opaque color plus transparency: pick the non-empty color as fg.
                int mask = maskA != 0 ? maskA : maskB;
                uint rgb = maskA != 0 ? colorA : colorB;
                int rune = QuadrantRunes[mask];
                MascotColor fg = MascotColorMath.ToMascotColor(rgb, mode);
                return new MascotCell(rune, fg, MascotColor.Default);
            }

            if (maskA == 15 || maskB == 15)
            {
                int mask = maskA == 15 ? maskB : maskA;
                uint rgb = maskA == 15 ? colorB : colorA;
                MascotColor fg = MascotColorMath.ToMascotColor(rgb, mode);
                return new MascotCell(QuadrantRunes[mask], fg, MascotColor.Default);
            }

            MascotColor fgA = MascotColorMath.ToMascotColor(colorA, mode);
            MascotColor bgB = MascotColorMath.ToMascotColor(colorB, mode);
            return new MascotCell(QuadrantRunes[maskA], fgA, bgB);
        }

        uint top = AverageRow(tl, tr);
        uint bottom = AverageRow(bl, br);
        bool topVisible = (top >> 24) >= 20;
        bool bottomVisible = (bottom >> 24) >= 20;
        if (!topVisible && !bottomVisible)
        {
            return MascotCell.Blank;
        }

        if (topVisible && !bottomVisible)
        {
            MascotColor topColor = MascotColorMath.ToMascotColor(NormalizeCellRgb(top), mode);
            return new MascotCell(MascotCell.UpperHalfBlock, topColor, MascotColor.Default);
        }

        if (!topVisible && bottomVisible)
        {
            MascotColor bottomColor = MascotColorMath.ToMascotColor(NormalizeCellRgb(bottom), mode);
            return new MascotCell(MascotCell.LowerHalfBlock, bottomColor, MascotColor.Default);
        }

        uint topRgb = NormalizeCellRgb(top);
        uint bottomRgb = NormalizeCellRgb(bottom);
        if (topRgb == bottomRgb)
        {
            MascotColor same = MascotColorMath.ToMascotColor(topRgb, mode);
            return new MascotCell(MascotCell.FullBlock, same, same);
        }

        MascotColor topC = MascotColorMath.ToMascotColor(topRgb, mode);
        MascotColor bottomC = MascotColorMath.ToMascotColor(bottomRgb, mode);
        return new MascotCell(MascotCell.UpperHalfBlock, topC, bottomC);
    }

    private static void AddColor(ref uint colorA, ref uint colorB, ref int colorCount, uint rgb)
    {
        if (colorCount == 0)
        {
            colorA = rgb;
            colorCount = 1;
            return;
        }

        if (rgb == colorA)
        {
            return;
        }

        if (colorCount == 1)
        {
            colorB = rgb;
            colorCount = 2;
            return;
        }

        if (rgb != colorB)
        {
            colorCount = 3;
        }
    }

    private static bool IsVisibleCellPixel(uint argb) => (argb >> 24) >= 30u;

    private static uint NormalizeCellRgb(uint argb)
    {
        float alpha = (argb >> 24) / 255f;
        float factor = 0.35f + (0.65f * alpha);
        return MascotColorMath.ScaleRgb(argb & 0x00FF_FFFFu, factor);
    }

    private static uint AverageRow(uint left, uint right)
    {
        bool lv = IsVisibleCellPixel(left);
        bool rv = IsVisibleCellPixel(right);
        if (!lv)
        {
            return rv ? right : 0;
        }

        if (!rv)
        {
            return left;
        }

        return MascotColorMath.AverageArgb(left, right);
    }

    private static float PixelLuminance(uint argb)
    {
        uint a = argb >> 24;
        if (a == 0)
        {
            return 0f;
        }

        return MascotColorMath.Luminance(argb & 0x00FF_FFFFu) * (a / 255f);
    }

    private static uint DimArgb(uint argb, float brightness)
    {
        uint alpha = argb >> 24;
        uint rgb = MascotColorMath.ScaleRgb(argb & 0x00FF_FFFFu, brightness);
        return (alpha << 24) | rgb;
    }

    internal static uint TraceScene(
        Vector3 rayOrigin,
        ref MascotSceneParams scene,
        uint rimRgb,
        int pixelX,
        int pixelY,
        out bool hit)
    {
        float t = 0f;
        int material = MascotMaterial.None;
        hit = false;
        for (int step = 0; step < MaxSteps; step++)
        {
            Vector3 p = new(rayOrigin.X, rayOrigin.Y, rayOrigin.Z - t);
            float distance = MascotScenes.MapRef(p, ref scene, out int found);
            if (distance < HitEpsilon)
            {
                hit = true;
                material = found;
                break;
            }

            t += MathF.Max(distance, 0.0005f);
            if (t > MaxDistance)
            {
                break;
            }
        }

        if (!hit)
        {
            return 0;
        }

        Vector3 position = new(rayOrigin.X, rayOrigin.Y, rayOrigin.Z - t);
        Vector3 normal = NormalAtScene(position, ref scene);
        Vector3 baseColor = MascotScenes.BaseColor(material, scene);
        return Shade(
            scene,
            baseColor,
            MascotScenes.IsEmissive(material),
            MascotScenes.Gloss(material),
            MascotScenes.SpecularStrength(material),
            normal,
            rimRgb,
            pixelX,
            pixelY);
    }

    internal static uint TraceCustom(
        Vector3 rayOrigin,
        MascotSceneParams scene,
        uint rimRgb,
        MascotSdfModel model,
        int pixelX,
        int pixelY,
        out bool hit)
    {
        float t = 0f;
        hit = false;
        MascotSdfSample sample = default;
        float time = scene.ReducedMotion ? 0f : scene.Time;
        float stepScale = MathF.Min(MathF.Abs(scene.ScaleX), MathF.Abs(scene.ScaleY));
        if (stepScale > 1f)
        {
            stepScale = 1f;
        }

        if (stepScale < 0.05f)
        {
            stepScale = 0.05f;
        }

        for (int step = 0; step < MaxSteps; step++)
        {
            Vector3 p = new(rayOrigin.X, rayOrigin.Y, rayOrigin.Z - t);
            Vector3 q = MascotScenes.ToModel(p, scene);
            MascotSdfSample current = model.Evaluate(q, scene.State, time, scene.ReducedMotion);
            if (!current.Valid)
            {
                break;
            }

            if (current.Distance < HitEpsilon)
            {
                hit = true;
                sample = current;
                break;
            }

            t += MathF.Max(current.Distance * stepScale, 0.0005f);
            if (t > MaxDistance)
            {
                break;
            }
        }

        if (!hit)
        {
            return 0;
        }

        Vector3 position = new(rayOrigin.X, rayOrigin.Y, rayOrigin.Z - t);
        Vector3 normal = NormalAtCustom(position, model, scene, time);
        Vector3 baseColor = new(sample.R, sample.G, sample.B);
        return Shade(
            scene,
            baseColor,
            sample.Emissive,
            MathF.Max(1f, sample.Gloss),
            sample.Emissive ? 0.75f : 0.35f,
            normal,
            rimRgb,
            pixelX,
            pixelY);
    }

    private static Vector3 NormalAtScene(Vector3 p, ref MascotSceneParams scene)
    {
        const float e = 0.0025f;
        float dx = MascotScenes.MapRef(new Vector3(p.X + e, p.Y, p.Z), ref scene, out _)
            - MascotScenes.MapRef(new Vector3(p.X - e, p.Y, p.Z), ref scene, out _);
        float dy = MascotScenes.MapRef(new Vector3(p.X, p.Y + e, p.Z), ref scene, out _)
            - MascotScenes.MapRef(new Vector3(p.X, p.Y - e, p.Z), ref scene, out _);
        float dz = MascotScenes.MapRef(new Vector3(p.X, p.Y, p.Z + e), ref scene, out _)
            - MascotScenes.MapRef(new Vector3(p.X, p.Y, p.Z - e), ref scene, out _);
        Vector3 normal = new(dx, dy, dz);
        float length = normal.Length();
        return length > 1e-6f ? normal / length : ViewDirection;
    }

    private static Vector3 NormalAtCustom(Vector3 p, MascotSdfModel model, MascotSceneParams scene, float time)
    {
        const float e = 0.0025f;
        float d0 = EvalCustomDistance(model, new Vector3(p.X + e, p.Y, p.Z), scene, time)
            - EvalCustomDistance(model, new Vector3(p.X - e, p.Y, p.Z), scene, time);
        float d1 = EvalCustomDistance(model, new Vector3(p.X, p.Y + e, p.Z), scene, time)
            - EvalCustomDistance(model, new Vector3(p.X, p.Y - e, p.Z), scene, time);
        float d2 = EvalCustomDistance(model, new Vector3(p.X, p.Y, p.Z + e), scene, time)
            - EvalCustomDistance(model, new Vector3(p.X, p.Y, p.Z - e), scene, time);
        Vector3 normal = new(d0, d1, d2);
        float length = normal.Length();
        return length > 1e-6f ? normal / length : ViewDirection;
    }

    private static float EvalCustomDistance(
        MascotSdfModel model,
        Vector3 p,
        MascotSceneParams scene,
        float time)
    {
        Vector3 q = MascotScenes.ToModel(p, scene);
        MascotSdfSample sample = model.Evaluate(q, scene.State, time, scene.ReducedMotion);
        return sample.Valid ? sample.Distance : 4f;
    }

    private static uint Shade(
        MascotSceneParams scene,
        Vector3 baseColor,
        bool emissive,
        float gloss,
        float specularStrength,
        Vector3 normal,
        uint rimRgb,
        int pixelX,
        int pixelY)
    {
        MascotShadeInput input = new()
        {
            BaseColor = baseColor,
            Normal = normal,
            RimRgb = rimRgb,
            Gloss = gloss,
            SpecularStrength = specularStrength,
            Brightness = scene.Brightness,
            Emissive = emissive,
            PixelX = pixelX,
            PixelY = pixelY,
            Time = scene.Time,
            State = scene.State,
        };
        return MascotStyleKernel.Shade(scene.ArtStyle, input);
    }

    internal static void RenderWater(
        int pixelW,
        int pixelH,
        int sceneH,
        MascotSceneParams scene,
        uint[] pixels,
        int stride,
        bool cellInset = false)
    {
        float time = scene.ReducedMotion ? 0f : scene.Time;
        int waterRows = pixelH - sceneH;
        if (waterRows <= 0 || pixelW <= 0)
        {
            return;
        }

        int insetX = cellInset ? 2 : 0;
        int maxPy = pixelH - (cellInset ? 1 : 0);
        if (pixelW <= insetX * 2 || sceneH >= maxPy)
        {
            return;
        }

        bool cel = scene.ArtStyle == MascotArtStyle.HarborCel;
        float waveScale = MathF.Min(3.5f, MathF.Max(1f, waterRows * 0.28f));
        uint deepTop = cel ? 0x0A2F43u : 0x0D3B52u;
        uint deepBottom = 0x06121Eu;
        uint crestCool = cel ? 0x4FB6D8u : 0x6FDDF8u;
        uint crestHot = cel ? 0x8FE6FAu : 0x9EEBFFu;
        uint beamColor = 0xFBBF24u;
        uint beamBright = 0xFDE68Au;
        float beamCenter = (pixelW - 1) * 0.5f;
        if (!scene.ReducedMotion)
        {
            beamCenter += MathF.Sin(time * 1.1f) * pixelW * 0.055f;
        }

        for (int px = insetX; px < pixelW - insetX; px++)
        {
            float nx = px * 0.15f;
            float wave = (0.55f * MathF.Sin(nx + (time * 3.4f)))
                + (0.32f * MathF.Sin((nx * 0.53f) - (time * 2.1f) + 1.2f))
                + (0.13f * MathF.Sin((nx * 1.7f) + (time * 4.2f)));
            float crest01 = Math.Clamp((wave * 0.5f) + 0.5f, 0f, 1f);
            int surfaceRow = sceneH + (int)MathF.Round((1f - crest01) * waveScale);
            surfaceRow = Math.Clamp(surfaceRow, sceneH, maxPy - 1);
            float beamDist = MathF.Abs(px - beamCenter);
            float beam = Math.Clamp(1f - (beamDist / MathF.Max(4f, pixelW * 0.065f)), 0f, 1f);
            beam *= beam;

            for (int py = sceneH; py < maxPy; py++)
            {
                if (py < surfaceRow)
                {
                    pixels[(py * stride) + px] = 0u;
                    continue;
                }

                int depth = py - sceneH;
                float depthT = waterRows <= 1 ? 0f : (float)depth / (waterRows - 1);
                uint color = LerpWaterRgb(deepTop, deepBottom, Math.Clamp((depthT * 0.8f) + (0.2f * (1f - crest01)), 0f, 1f));
                float ripple = 0.5f + (0.5f * MathF.Sin((nx * 1.7f) + (time * 3.0f) + (depth * 1.15f)));
                color = LerpWaterRgb(color, 0x1C6888u, 0.10f + (0.18f * ripple * (1f - (depthT * 0.45f))));
                if (py == surfaceRow)
                {
                    uint crest = LerpWaterRgb(crestCool, crestHot, crest01);
                    color = LerpWaterRgb(color, crest, cel ? 0.78f : 0.92f);
                }
                else if (py == surfaceRow + 1)
                {
                    color = LerpWaterRgb(color, 0x4FC3E8u, cel ? 0.30f : 0.44f);
                }

                if (beam > 0.01f)
                {
                    uint highlight = py == surfaceRow ? beamBright : beamColor;
                    float alpha = beam * ((py == surfaceRow ? 0.85f : 0.52f) - (depthT * 0.18f));
                    color = LerpWaterRgb(color, highlight, Math.Clamp(alpha, 0f, 0.92f));
                }

                pixels[(py * stride) + px] = MascotColorMath.Opaque(color);
            }
        }
    }

    private static uint LerpWaterRgb(uint from, uint to, float t)
    {
        float clamped = Math.Clamp(t, 0f, 1f);
        int r = (int)((((from >> 16) & 0xFFu) * (1f - clamped)) + (((to >> 16) & 0xFFu) * clamped) + 0.5f);
        int g = (int)((((from >> 8) & 0xFFu) * (1f - clamped)) + (((to >> 8) & 0xFFu) * clamped) + 0.5f);
        int b = (int)(((from & 0xFFu) * (1f - clamped)) + ((to & 0xFFu) * clamped) + 0.5f);
        return ((uint)Math.Clamp(r, 0, 255) << 16) | ((uint)Math.Clamp(g, 0, 255) << 8) | (uint)Math.Clamp(b, 0, 255);
    }

    private void DrawParticles(
        int pixelW,
        int pixelH,
        ReadOnlySpan<MascotParticle> particles,
        uint rimRgb,
        MascotArtStyle style,
        bool suppressMicroTags)
    {
        for (int i = 0; i < particles.Length; i++)
        {
            ref readonly MascotParticle particle = ref particles[i];
            if (!particle.Alive)
            {
                continue;
            }

            int cx = (int)MathF.Round(((particle.X + 1f) * 0.5f) * (pixelW - 1));
            int cy = (int)MathF.Round(((1f - particle.Y) * 0.5f) * (pixelH - 1));
            if (cy >= _scenePixelHeight)
            {
                continue;
            }

            bool tag = particle.Kind is MascotParticleKind.MicroTagPercent
                or MascotParticleKind.MicroTagCheck
                or MascotParticleKind.MicroTagLightning;
            if (tag)
            {
                if (!suppressMicroTags)
                {
                    PlotParticleBraille(particle, rimRgb, style);
                }

                continue;
            }

            switch (particle.Kind)
            {
                case MascotParticleKind.Bubble:
                    DrawRingPx(pixelW, pixelH, cx, cy, 1.35f, BubbleRgb, 0.85f);
                    break;
                case MascotParticleKind.Spark:
                    DrawDotPx(pixelW, pixelH, cx, cy, 0.9f, SparkRgb, 0.95f);
                    break;
                case MascotParticleKind.Sonar:
                    DrawRingPx(pixelW, pixelH, cx, cy, particle.Radius * pixelW * 0.5f, rimRgb, 0.75f);
                    break;
                case MascotParticleKind.MicroTagPercent:
                case MascotParticleKind.MicroTagCheck:
                case MascotParticleKind.MicroTagLightning:
                    break;
                default:
                    DrawDotPx(pixelW, pixelH, cx, cy, 1.1f, OrbiterRgb, 0.95f);
                    break;
            }

            PlotParticleBraille(particle, rimRgb, style);
        }
    }

    private void DrawTagPixels(
        int pixelW,
        int pixelH,
        ReadOnlySpan<MascotParticle> particles,
        MascotArtStyle style,
        bool suppressMicroTags)
    {
        if (suppressMicroTags)
        {
            return;
        }

        MascotBounds bounds = _frameInfo.FigureBounds;
        for (int i = 0; i < particles.Length; i++)
        {
            ref readonly MascotParticle particle = ref particles[i];
            if (!particle.Alive || particle.Kind is not (MascotParticleKind.MicroTagPercent
                or MascotParticleKind.MicroTagCheck
                or MascotParticleKind.MicroTagLightning))
            {
                continue;
            }

            int cx = (int)MathF.Round(((particle.X + 1f) * 0.5f) * (pixelW - 1));
            int cy = (int)MathF.Round(((1f - particle.Y) * 0.5f) * (pixelH - 1));
            uint tagRgb = MascotStyleKernel.MicroTagColor(style, MascotMicroTags.BaseColor(particle.Kind));
            int figureRight = bounds.IsEmpty ? cx : bounds.Right;
            int figureTop = bounds.IsEmpty ? cy : bounds.Top;
            int figureBottom = bounds.IsEmpty ? cy : bounds.Bottom;
            MascotMicroTags.DrawPlaced(
                _pixels.AsSpan(),
                pixelW,
                pixelH,
                MaxPixelWidth,
                figureRight,
                figureTop,
                figureBottom,
                particle.Kind,
                particle.TagValue,
                tagRgb,
                MascotStyleKernel.MicroTagAlpha(style));
        }
    }

    private void DrawDotPx(int width, int height, int cx, int cy, float radius, uint color, float alpha)
    {
        int minX = cx - 2;
        int maxX = cx + 2;
        int minY = cy - 2;
        int maxY = cy + 2;
        for (int py = minY; py <= maxY; py++)
        {
            for (int px = minX; px <= maxX; px++)
            {
                float dx = px - cx;
                float dy = py - cy;
                if ((dx * dx) + (dy * dy) <= (radius * radius))
                {
                    BlendPx(width, height, px, py, color, alpha);
                }
            }
        }
    }

    private void DrawRingPx(int width, int height, int cx, int cy, float radius, uint color, float alpha)
    {
        if (radius < 0.7f)
        {
            DrawDotPx(width, height, cx, cy, 0.9f, color, alpha);
            return;
        }

        int extent = (int)MathF.Ceiling(radius) + 1;
        int minX = cx - extent;
        int maxX = cx + extent;
        int minY = cy - extent;
        int maxY = cy + extent;
        for (int py = minY; py <= maxY; py++)
        {
            for (int px = minX; px <= maxX; px++)
            {
                float dx = px - cx;
                float dy = py - cy;
                float distance = MathF.Sqrt((dx * dx) + (dy * dy));
                if (MathF.Abs(distance - radius) <= 0.85f)
                {
                    BlendPx(width, height, px, py, color, alpha);
                }
            }
        }
    }

    private void BlendPx(int width, int height, int px, int py, uint color, float alpha)
    {
        if ((uint)px >= (uint)width || (uint)py >= (uint)height)
        {
            return;
        }

        int index = (py * MaxPixelWidth) + px;
        _pixels[index] = MascotColorMath.BlendRgb(_pixels[index], color, alpha);
    }

    private static uint PackMascotColor(MascotColor color)
    {
        if (!color.IsRgb)
        {
            return 0xE2E8F0u;
        }

        (byte r, byte g, byte b) = color.RgbChannels;
        return MascotColorMath.Pack(r, g, b);
    }

    internal static uint ApplyOverlay(
        uint color,
        bool hit,
        Vector3 world,
        Vector3 model,
        MascotSceneParams scene,
        MascotRenderInput input)
    {
        if (scene.CustomModel is not null)
        {
            return color;
        }

        color = input.Candidate switch
        {
            MascotCandidateId.Portopus => OverlayPortopus(color, hit, model, scene),
            MascotCandidateId.BeaconBuoy => OverlayBeacon(color, hit, model, scene),
            MascotCandidateId.BosunCat => OverlayBosunCat(color, hit, model, scene),
            MascotCandidateId.HermitShell => OverlayHermitShell(color, hit, model, scene),
            MascotCandidateId.HarborSeal => OverlaySeal(color, hit, world, model, scene),
            _ => OverlaySeal(color, hit, world, model, scene),
        };

        color = ApplyStateOverlay(color, world, model, scene);

        if (input.GlassesActive)
        {
            color = OverlayGlasses(color, hit, model, scene, input);
        }

        return color;
    }

    private const uint ScleraRgb = 0xFFF8E7u;
    private const uint WarmScleraRgb = 0xFFF1D0u;
    private const uint EyeInkRgb = 0x0A0E16u;
    private const uint GlintRgb = 0xFFFFFFu;
    private const uint ShellCreamRgb = 0xF6DDB0u;

    private enum EyeKind : byte
    {
        Normal = 0,
        Happy = 1,
        Round = 2,
        Squeeze = 3,
        Closed = 4,
        Cross = 5,
    }

    private static EyeKind EyeKindForState(MascotSceneParams scene)
    {
        MascotVisualState state = scene.State;
        if (state == MascotVisualState.Sleep)
        {
            return EyeKind.Closed;
        }

        if (state == MascotVisualState.Error || state == MascotVisualState.Abort)
        {
            return EyeKind.Cross;
        }

        if (state == MascotVisualState.ToolBash)
        {
            return EyeKind.Squeeze;
        }

        if (state == MascotVisualState.Compacting)
        {
            return EyeKind.Closed;
        }

        if (state is MascotVisualState.Approval
            or MascotVisualState.Reconnecting
            or MascotVisualState.HighContext
            or MascotVisualState.CacheJackpot)
        {
            return EyeKind.Round;
        }

        if (state is MascotVisualState.Success or MascotVisualState.Restored or MascotVisualState.Boop)
        {
            return EyeKind.Happy;
        }

        if (state == MascotVisualState.Idle)
        {
            if (!scene.ReducedMotion)
            {
                float local = MascotBehavior.MicroSceneLocalTime(scene);
                switch (scene.IdleMicroScene)
                {
                    case MascotBehavior.LookAroundScene:
                        if ((local > 2.4f && local < 2.58f)
                            || (local > 4.4f && local < 4.58f)
                            || (local > 9.6f && local < 9.78f))
                        {
                            return EyeKind.Closed;
                        }

                        return EyeKind.Normal;
                    case MascotBehavior.CatchBubbleScene:
                        MascotBehavior.CatchBubble(scene, out float bx, out _, out _, out _, out bool bubbleVisible);
                        if (!bubbleVisible)
                        {
                            return EyeKind.Happy;
                        }

                        return bx < 0.27f ? EyeKind.Round : EyeKind.Normal;
                    case MascotBehavior.AdjustGearScene:
                        return EyeKind.Normal;
                    default:
                        return (local % 5f) < 2.8f ? EyeKind.Closed : EyeKind.Normal;
                }
            }

            return EyeKind.Normal;
        }

        if (!scene.ReducedMotion
            && BlinkActive(scene.Time)
            && (state is MascotVisualState.Thinking
                or MascotVisualState.Working
                or MascotVisualState.Subagents
                or MascotVisualState.UserTyping
                or MascotVisualState.Streaming
                or MascotVisualState.ToolRead
                or MascotVisualState.ToolEdit))
        {
            return EyeKind.Closed;
        }

        return EyeKind.Normal;
    }

    private static bool BlinkActive(float time)
    {
        float local = (time + 1.37f) % 4.6f;
        return local >= 0f && local < 0.11f;
    }

    private static bool EyeShape(EyeKind kind, float dx, float dy, float rx, float ry, int side)
    {
        if (rx <= 1e-5f || ry <= 1e-5f)
        {
            return false;
        }

        float nx = dx / rx;
        float ny = dy / ry;
        switch (kind)
        {
            case EyeKind.Normal:
            case EyeKind.Round:
                return (nx * nx) + (ny * ny) <= 1f;
            case EyeKind.Happy:
            {
                float lineY = 0.42f - (0.85f * MathF.Abs(nx));
                return MathF.Abs(nx) <= 1f && MathF.Abs(ny - lineY) <= 0.26f;
            }
            case EyeKind.Squeeze:
            {
                float s = side < 0 ? 1f : -1f;
                float d1 = SegmentDistance2D(nx, ny, -0.62f * s, -0.62f, 0.50f * s, 0f);
                float d2 = SegmentDistance2D(nx, ny, -0.62f * s, 0.62f, 0.50f * s, 0f);
                return MathF.Min(d1, d2) < 0.24f;
            }
            case EyeKind.Closed:
                return MathF.Abs(nx) <= 0.95f && MathF.Abs(ny) <= 0.48f;
            default:
            {
                if (MathF.Abs(nx) > 0.95f || MathF.Abs(ny) > 0.95f)
                {
                    return false;
                }

                return MathF.Abs(ny - (nx * 0.90f)) <= 0.22f
                    || MathF.Abs(ny + (nx * 0.90f)) <= 0.22f;
            }
        }
    }

    private static uint EyeColorForState(MascotSceneParams scene) => scene.State switch
    {
        MascotVisualState.Sleep => PackMascotColor(MascotPalette.Muted),
        MascotVisualState.Error
            or MascotVisualState.Reconnecting
            or MascotVisualState.HighContext
            or MascotVisualState.Undo
            or MascotVisualState.Abort => RedRgb,
        MascotVisualState.Approval
            or MascotVisualState.Compacting
            or MascotVisualState.ToolBash => AmberRgb,
        MascotVisualState.Success or MascotVisualState.Restored or MascotVisualState.Boop => EmeraldRgb,
        MascotVisualState.CacheJackpot => GoldRgb,
        MascotVisualState.Idle
            or MascotVisualState.Thinking
            or MascotVisualState.Working
            or MascotVisualState.Subagents
            or MascotVisualState.UserTyping
            or MascotVisualState.Streaming
            or MascotVisualState.ToolRead
            or MascotVisualState.ToolEdit => CyanRgb,
        _ => CyanRgb,
    };

    private static uint DrawEye(
        uint color,
        float px,
        float py,
        float cx,
        float cy,
        float rx,
        float ry,
        int side,
        EyeKind kind,
        uint scleraRgb,
        uint irisRgb,
        uint inkRgb,
        uint glintRgb,
        uint lineRgb,
        bool slitPupil)
    {
        float dx = px - cx;
        float dy = py - cy;
        if (kind is EyeKind.Normal or EyeKind.Round)
        {
            if (rx <= 1e-5f || ry <= 1e-5f)
            {
                return color;
            }

            float nx = dx / rx;
            float ny = dy / ry;
            float r2 = (nx * nx) + (ny * ny);
            if (r2 > 1f)
            {
                return color;
            }

            if (r2 > 0.82f)
            {
                return MascotColorMath.Opaque(inkRgb);
            }

            color = MascotColorMath.Opaque(scleraRgb);
            if (kind == EyeKind.Round)
            {
                float radius = MathF.Sqrt(r2);
                if (radius >= 0.44f && radius <= 0.74f)
                {
                    color = MascotColorMath.Opaque(irisRgb);
                }
                else if (radius < 0.44f)
                {
                    color = MascotColorMath.Opaque(inkRgb);
                }

                float gx = nx + 0.26f;
                float gy = ny - 0.30f;
                if ((gx * gx) + (gy * gy) < 0.042f)
                {
                    color = MascotColorMath.Opaque(glintRgb);
                }

                return color;
            }

            float ix = nx / 0.70f;
            float iy = ny / 0.74f;
            if ((ix * ix) + (iy * iy) <= 1f)
            {
                color = MascotColorMath.Opaque(irisRgb);
                if (slitPupil)
                {
                    float sx = nx / 0.21f;
                    float sy = ny / 0.58f;
                    if ((sx * sx) + (sy * sy) <= 1f)
                    {
                        color = MascotColorMath.Opaque(inkRgb);
                    }
                }
                else
                {
                    float qx = nx / 0.34f;
                    float qy = ny / 0.40f;
                    if ((qx * qx) + (qy * qy) <= 1f)
                    {
                        color = MascotColorMath.Opaque(inkRgb);
                    }
                }
            }

            float hx = nx + 0.30f;
            float hy = ny - 0.55f;
            if ((hx * hx) + (hy * hy) < 0.28f)
            {
                color = MascotColorMath.Opaque(glintRgb);
            }

            if (r2 > 0.70f && ny > 0.55f)
            {
                color = MascotColorMath.Opaque(inkRgb);
            }

            return color;
        }

        if (EyeShape(kind, dx, dy, rx, ry, side))
        {
            return MascotColorMath.Opaque(lineRgb);
        }

        return color;
    }

    private static uint DrawGlossyEye(
        uint color,
        float px,
        float py,
        float cx,
        float cy,
        float rx,
        float ry,
        int side,
        EyeKind kind,
        uint lineRgb)
    {
        float dx = px - cx;
        float dy = py - cy;
        if (kind is EyeKind.Normal or EyeKind.Round)
        {
            if (rx <= 1e-5f || ry <= 1e-5f)
            {
                return color;
            }

            float nx = dx / rx;
            float ny = dy / ry;
            float r2 = (nx * nx) + (ny * ny);
            if (r2 > 1f)
            {
                return color;
            }

            if (r2 > 0.82f)
            {
                return MascotColorMath.Opaque(0x1E2A38u);
            }

            color = MascotColorMath.Opaque(EyeInkRgb);
            float lx = nx - 0.22f;
            float ly = ny + 0.32f;
            if ((lx * lx) + (ly * ly) < 0.11f && r2 > 0.35f)
            {
                color = MascotColorMath.Opaque(0x18324Au);
            }

            if (kind == EyeKind.Round)
            {
                float radius = MathF.Sqrt(r2);
                if (radius > 0.62f && radius < 0.72f)
                {
                    color = MascotColorMath.Opaque(0xFFFFFFu);
                }
            }

            float gx = nx + 0.30f;
            float gy = ny - 0.55f;
            if ((gx * gx) + (gy * gy) < 0.28f)
            {
                color = MascotColorMath.Opaque(0xFFFFFFu);
            }

            float g2x = nx - 0.34f;
            float g2y = ny + 0.30f;
            if ((g2x * g2x) + (g2y * g2y) < 0.12f)
            {
                color = MascotColorMath.Opaque(0xFFFFFFu);
            }

            return color;
        }

        if (EyeShape(kind, dx, dy, rx, ry, side))
        {
            return MascotColorMath.Opaque(lineRgb);
        }

        return color;
    }

    private static bool ArcBand(
        float x,
        float y,
        float cx,
        float cy,
        float radius,
        float minAngle,
        float maxAngle,
        float width)
    {
        float dx = x - cx;
        float dy = y - cy;
        float r = MathF.Sqrt((dx * dx) + (dy * dy));
        if (MathF.Abs(r - radius) > width)
        {
            return false;
        }

        float angle = MathF.Atan2(dy, dx);
        return angle >= minAngle && angle <= maxAngle;
    }

    private static uint CatIrisForState(MascotSceneParams scene) => scene.State switch
    {
        MascotVisualState.Sleep => PackMascotColor(MascotPalette.Muted),
        MascotVisualState.Error
            or MascotVisualState.Reconnecting
            or MascotVisualState.HighContext
            or MascotVisualState.Undo
            or MascotVisualState.Abort => RedRgb,
        MascotVisualState.Approval or MascotVisualState.Compacting => AmberRgb,
        MascotVisualState.Success or MascotVisualState.Restored or MascotVisualState.Boop => EmeraldRgb,
        MascotVisualState.CacheJackpot => GoldRgb,
        MascotVisualState.Thinking
            or MascotVisualState.Working
            or MascotVisualState.Subagents
            or MascotVisualState.UserTyping
            or MascotVisualState.Streaming
            or MascotVisualState.ToolRead
            or MascotVisualState.ToolEdit
            or MascotVisualState.ToolBash => CyanRgb,
        _ => CatEyeRgb,
    };

    private static uint DrawSealEye(
        uint color,
        float px,
        float py,
        float cx,
        float cy,
        float rx,
        float ry,
        int side,
        EyeKind kind,
        uint lineRgb,
        MascotSceneParams scene)
    {
        float dx = px - cx;
        float dy = py - cy;
        if (kind is EyeKind.Normal or EyeKind.Round)
        {
            if (rx <= 1e-5f || ry <= 1e-5f)
            {
                return color;
            }

            float nx = dx / rx;
            float ny = dy / ry;
            float r2 = (nx * nx) + (ny * ny);
            if (r2 > 1f)
            {
                return color;
            }

            if (r2 > 0.84f)
            {
                return MascotColorMath.Opaque(0x0C1118u);
            }

            if (r2 > 0.70f)
            {
                return MascotColorMath.Opaque(ScleraRgb);
            }

            color = MascotColorMath.Opaque(EyeInkRgb);
            float radius = MathF.Sqrt(r2);
            if (kind == EyeKind.Round)
            {
                if (radius >= 0.34f && radius <= 0.62f)
                {
                    color = MascotColorMath.Opaque(EyeColorForState(scene));
                }
                else if (radius < 0.30f)
                {
                    color = MascotColorMath.Opaque(EyeInkRgb);
                }
            }
            else if (radius >= 0.42f && radius <= 0.62f)
            {
                color = MascotColorMath.Opaque(0x1B3346u);
            }

            float gx = nx + 0.28f;
            float gy = ny - 0.30f;
            if ((gx * gx) + (gy * gy) < 0.060f)
            {
                color = MascotColorMath.Opaque(GlintRgb);
            }

            float hx = nx - 0.30f;
            float hy = ny + 0.26f;
            if ((hx * hx) + (hy * hy) < 0.014f)
            {
                color = MascotColorMath.Opaque(0xDCEBFFu);
            }

            return color;
        }

        if (EyeShape(kind, dx, dy, rx, ry, side))
        {
            return MascotColorMath.Opaque(lineRgb);
        }

        return color;
    }

    private static uint OverlaySeal(uint color, bool hit, Vector3 world, Vector3 model, MascotSceneParams scene)
    {
        bool abort = scene.State == MascotVisualState.Abort;
        Vector3 local = abort
            ? MascotScenes.SealAbortQuery(new Vector3(model.X, model.Y, 0f), scene)
            : model;
        float lx = local.X;
        float ly = local.Y;
        float lookX = scene.LookX * 0.026f;
        float lookY = scene.LookY * 0.012f;
        float muzzleShiftX = lookX * 0.70f;
        float muzzleShiftY = lookY * 0.70f;

        for (int side = -1; side <= 1; side += 2)
        {
            float startX = (side * 0.090f) + muzzleShiftX;
            float startY = 0.071f + muzzleShiftY;
            float endX = side * 0.305f;
            if (SegmentDistance2D(lx, ly, startX, startY, endX, 0.120f + muzzleShiftY) < 0.0060f
                || SegmentDistance2D(lx, ly, startX, startY, endX, 0.071f + muzzleShiftY) < 0.0060f
                || SegmentDistance2D(lx, ly, startX, startY, endX, 0.028f + muzzleShiftY) < 0.0060f)
            {
                color = MascotColorMath.BlendRgb(color, WhiskerRgb, 0.94f);
            }
        }

        if (hit)
        {
            EyeKind kind = EyeKindForState(scene);
            bool alert = scene.State is MascotVisualState.Error
                or MascotVisualState.Reconnecting
                or MascotVisualState.HighContext
                or MascotVisualState.Undo
                or MascotVisualState.Abort;
            uint lineColor = alert ? RedRgb : EyeInkRgb;
            for (int side = -1; side <= 1; side += 2)
            {
                color = DrawSealEye(
                    color,
                    lx,
                    ly,
                    (side * 0.076f) + lookX,
                    0.133f + lookY,
                    0.050f,
                    0.058f,
                    side,
                    kind,
                    lineColor,
                    scene);
            }

            float noseX = lx - (muzzleShiftX * 0.92f);
            float noseY = ly - (0.087f + muzzleShiftY);
            if (((noseX * noseX) / (0.032f * 0.032f)) + ((noseY * noseY) / (0.020f * 0.020f)) <= 1f)
            {
                color = MascotColorMath.Opaque(0x0B0E16u);
            }

            if (SegmentDistance2D(lx, ly, muzzleShiftX, 0.071f + muzzleShiftY, muzzleShiftX, 0.057f + muzzleShiftY) < 0.0048f
                || SegmentDistance2D(lx, ly, muzzleShiftX, 0.057f + muzzleShiftY, muzzleShiftX + 0.034f, 0.044f + muzzleShiftY) < 0.0045f
                || SegmentDistance2D(lx, ly, muzzleShiftX, 0.057f + muzzleShiftY, muzzleShiftX - 0.034f, 0.044f + muzzleShiftY) < 0.0045f)
            {
                color = MascotColorMath.BlendRgb(color, NoseRgb, 0.88f);
            }

            float ringDx = lx - 0.165f;
            float ringDy = ly + 0.032f;
            float ringDist = MathF.Sqrt((ringDx * ringDx) + (ringDy * ringDy));
            if (MathF.Abs(ringDist - 0.052f) < 0.012f && lx > 0.09f && ly > -0.10f && ly < 0.035f)
            {
                color = MascotColorMath.BlendRgb(color, 0xFFD874u, 0.66f);
            }
        }

        if (abort)
        {
            return OverlaySealSplash(color, world, scene);
        }

        return OverlaySealStamp(color, world, scene);
    }

    private static uint OverlaySealSplash(uint color, Vector3 world, MascotSceneParams scene)
    {
        float time = scene.ReducedMotion ? 0f : scene.Time;
        float bob = scene.ReducedMotion ? 0f : 0.010f * MathF.Sin(time * 4f);
        for (int side = -1; side <= 1; side += 2)
        {
            float cx = side * 0.18f;
            float baseY = -0.315f;
            float minAngle = side > 0 ? 0.35f : 1.65f;
            float maxAngle = side > 0 ? 1.45f : 2.80f;
            if (ArcBand(world.X, world.Y, cx, baseY, 0.150f, minAngle, maxAngle, 0.008f)
                || ArcBand(world.X, world.Y, cx, baseY, 0.205f, minAngle + 0.18f, maxAngle - 0.18f, 0.007f))
            {
                color = MascotColorMath.BlendRgb(color, BubbleRgb, 0.78f);
            }

            for (int i = 0; i < 4; i++)
            {
                float t = (i + 0.5f) / 4f;
                float angle = side > 0
                    ? 0.45f + (t * 0.95f)
                    : 3.1415927f - 0.45f - (t * 0.95f);
                float radius = 0.145f + ((i & 1) * 0.045f);
                float dx = cx + (MathF.Cos(angle) * radius);
                float dy = baseY + (MathF.Sin(angle) * radius * 0.90f) + (bob * (0.4f + (t * 0.6f)));
                float dropR = 0.016f + ((i & 1) * 0.006f);
                color = DrawDroplet(color, world, dx, dy, dropR, i % 2 == 0 ? BubbleRgb : 0xBDEFFF, 0.88f);
            }
        }

        color = DrawDroplet(color, world, 0.10f, -0.10f + bob, 0.020f, BubbleRgb, 0.86f);
        color = DrawDroplet(color, world, -0.12f, -0.13f - (bob * 0.4f), 0.017f, 0xBDEFFF, 0.82f);
        color = DrawDroplet(color, world, 0.26f, -0.02f + (bob * 0.5f), 0.014f, 0xFFFFFF, 0.78f);
        color = DrawDroplet(color, world, -0.28f, -0.04f - (bob * 0.5f), 0.015f, BubbleRgb, 0.80f);
        return color;
    }

    private static uint OverlaySealStamp(uint color, Vector3 world, MascotSceneParams scene)
    {
        if (scene.State != MascotVisualState.Approval)
        {
            return color;
        }

        float bob = scene.ReducedMotion ? 0f : MathF.Sin(scene.Time * 2f) * 0.005f;
        float pulse = scene.ReducedMotion ? 0.92f : 0.78f + (0.22f * MathF.Sin(scene.Time * 4f));
        float wx = world.X;
        float wy = world.Y + bob;

        const float left = 0.203f;
        const float right = 0.622f;
        const float bottom = -0.007f;
        const float top = 0.297f;
        const float border = 0.015f;
        const float gridLeft = 0.225f;
        const float gridTop = 0.265f;
        const float cellWidth = 0.025f;
        const float cellHeight = 0.050f;

        if (wx >= left && wx <= right && wy >= bottom && wy <= top)
        {
            bool inBorder = wx < left + border
                || wx > right - border
                || wy < bottom + border
                || wy > top - border;
            if (inBorder)
            {
                color = MascotColorMath.BlendRgb(color, AmberRgb, 0.95f * pulse);
            }
            else
            {
                color = MascotColorMath.BlendRgb(color, 0x1A1005u, 0.88f);
                int col = (int)MathF.Floor((wx - gridLeft) / cellWidth);
                int row = (int)MathF.Floor((gridTop - wy) / cellHeight);
                if ((uint)col < 15u && (uint)row < 5u)
                {
                    int glyph = col / 4;
                    int glyphCol = col % 4;
                    if (glyphCol < 3 && SealGlyph(glyph, glyphCol, row))
                    {
                        color = MascotColorMath.BlendRgb(color, 0xFFF2C6u, 0.96f * pulse);
                    }
                }

                color = MascotColorMath.BlendRgb(color, AmberRgb, 0.08f * pulse);
            }

            return color;
        }

        float outX = MathF.Max(MathF.Max(left - wx, wx - right), 0f);
        float outY = MathF.Max(MathF.Max(bottom - wy, wy - top), 0f);
        float outside = MathF.Sqrt((outX * outX) + (outY * outY));
        if (outside > 0f && outside < 0.026f)
        {
            color = MascotColorMath.BlendRgb(color, AmberRgb, 0.30f * pulse * (1f - (outside / 0.026f)));
        }

        return color;
    }

    private static bool SealGlyph(int glyph, int col, int row)
    {
        int mask = ((glyph * 5) + row) switch
        {
            0 => 0b111,
            1 => 0b001,
            2 => 0b111,
            3 => 0b100,
            4 => 0b111,
            5 => 0b111,
            6 => 0b001,
            7 => 0b111,
            8 => 0b001,
            9 => 0b111,
            10 => 0b010,
            11 => 0b101,
            12 => 0b111,
            13 => 0b101,
            14 => 0b101,
            15 => 0b001,
            16 => 0b001,
            17 => 0b001,
            18 => 0b001,
            19 => 0b111,
            _ => 0,
        };
        return (mask & (1 << col)) != 0;
    }

    private static uint OverlayPortopus(uint color, bool hit, Vector3 model, MascotSceneParams scene)
    {
        if (!hit)
        {
            return color;
        }

        // Keep the cyan helmet rim readable even in tinted states.
        float rimDx = model.X;
        float rimDy = model.Y - 0.070f;
        float rimDist = MathF.Sqrt((rimDx * rimDx) + (rimDy * rimDy));
        if (rimDist > 0.216f && rimDist < 0.248f)
        {
            color = MascotColorMath.BlendRgb(color, 0x2BB3D6u, 0.65f);
        }

        float lookX = scene.LookX * 0.032f;
        float lookY = scene.LookY * 0.015f;
        EyeKind kind = EyeKindForState(scene);
        uint eyeColor = EyeColorForState(scene);
        bool alert = scene.State is MascotVisualState.Error
            or MascotVisualState.Reconnecting
            or MascotVisualState.HighContext
            or MascotVisualState.Undo
            or MascotVisualState.Abort;
        uint lineColor = scene.State switch
        {
            MascotVisualState.Error
                or MascotVisualState.Reconnecting
                or MascotVisualState.HighContext
                or MascotVisualState.Undo
                or MascotVisualState.Abort => RedRgb,
            MascotVisualState.Approval or MascotVisualState.Compacting or MascotVisualState.ToolBash => AmberRgb,
            MascotVisualState.Success or MascotVisualState.Restored or MascotVisualState.Boop => EmeraldRgb,
            MascotVisualState.CacheJackpot => GoldRgb,
            MascotVisualState.Sleep => 0xCBD5E1u,
            _ => 0xA5F3FCu,
        };

        // Diagonal glass reflection on the upper-left of the porthole.
        if (SegmentDistance2D(model.X, model.Y, -0.115f, 0.150f, -0.075f, 0.118f) < 0.012f
            || SegmentDistance2D(model.X, model.Y, -0.098f, 0.166f, -0.058f, 0.136f) < 0.008f)
        {
            color = MascotColorMath.BlendRgb(color, 0xDCEBFF, 0.30f);
        }

        for (int side = -1; side <= 1; side += 2)
        {
            float centerX = (side * 0.070f) + lookX;
            float centerY = 0.070f + lookY;
            color = DrawEye(
                color,
                model.X,
                model.Y,
                centerX,
                centerY,
                0.048f,
                0.054f,
                side,
                kind,
                ScleraRgb,
                eyeColor,
                EyeInkRgb,
                GlintRgb,
                lineColor,
                false);

            if (kind is EyeKind.Normal or EyeKind.Round or EyeKind.Closed)
            {
                float browLift = kind == EyeKind.Round ? 0.007f : kind == EyeKind.Closed ? -0.010f : 0f;
                float slope = alert ? 0.012f : 0.005f;
                float innerX = side * 0.080f + lookX;
                float outerX = side * 0.122f + lookX;
                float innerY = centerY + 0.068f + browLift - (alert ? slope : 0f);
                float outerY = centerY + 0.068f + browLift + (alert ? slope : 0f);
                if (SegmentDistance2D(model.X, model.Y, innerX, innerY, outerX, outerY) < 0.010f)
                {
                    color = MascotColorMath.Opaque(lineColor);
                }
            }
        }

        if (scene.State == MascotVisualState.Subagents)
        {
            int drones = Math.Clamp(scene.ActiveSubagents, 0, 8);
            for (int i = 0; i < drones; i++)
            {
                MascotScenes.PortopusTentacle(i, scene, out _, out _, out _, out _, out Vector3 dronePos);
                float dx = model.X - dronePos.X;
                float dy = model.Y - dronePos.Y;
                float distance = MathF.Sqrt((dx * dx) + (dy * dy));
                if (distance > 0.040f && distance < 0.056f)
                {
                    color = MascotColorMath.BlendRgb(color, 0xFFE08Au, 0.38f);
                }
            }
        }

        return color;
    }

    private static float BeaconBeamIntensity(Vector3 model, MascotSceneParams scene, out uint beamColor)
    {
        bool alert = MascotVisualStateInfo.IsAlert(scene.State);
        bool cacheFlash = scene.State == MascotVisualState.CacheJackpot
            || scene.CacheHitRatio > MascotPalette.CacheBoostThreshold;
        beamColor = alert ? RedRgb : cacheFlash ? GoldRgb : 0xFFD27Au;
        float time = scene.ReducedMotion ? 0f : scene.Time;
        float originY = 0.225f;
        float dx = model.X;
        float dy = model.Y - originY;
        float angle = scene.ReducedMotion ? 0.4f : time * 1.5f;
        float dirX = MathF.Cos(angle);
        float dirY = MathF.Sin(angle) * 0.30f;
        float dirLength = MathF.Sqrt((dirX * dirX) + (dirY * dirY));
        if (dirLength < 1e-5f)
        {
            return 0f;
        }

        dirX /= dirLength;
        dirY /= dirLength;
        float along = (dx * dirX) + (dy * dirY);
        if (along < 0.06f || along > 1.48f)
        {
            return 0f;
        }

        float perp = MathF.Abs((dx * dirY) - (dy * dirX));
        float width = 0.030f + (along * 0.14f);
        float lateral = 1f - (perp / width);
        if (lateral <= 0f)
        {
            return 0f;
        }

        lateral = lateral * lateral * (3f - (2f * lateral));
        float radial = 1f - (along / 1.48f);
        float strength = radial * radial * lateral * (alert ? 0.50f : 0.34f);
        if (scene.State == MascotVisualState.Sleep)
        {
            strength *= 0.20f;
        }

        if (cacheFlash)
        {
            strength *= 1.35f;
        }

        return Math.Clamp(strength, 0f, 0.85f);
    }

    private static uint OverlayBeacon(uint color, bool hit, Vector3 model, MascotSceneParams scene)
    {
        float beam = BeaconBeamIntensity(model, scene, out uint beamColor);
        if (beam > 0.004f)
        {
            color = MascotColorMath.BlendRgb(color, beamColor, beam);
        }

        float time = scene.ReducedMotion ? 0f : scene.Time;
        const float lensY = 0.216f;
        bool cacheFlash = scene.State == MascotVisualState.CacheJackpot
            || scene.CacheHitRatio > MascotPalette.CacheBoostThreshold;
        if (cacheFlash)
        {
            float pulse = scene.ReducedMotion ? 0.8f : 0.62f + (0.38f * MathF.Sin(time * 8f));
            float dx = model.X;
            float dy = model.Y - lensY;
            float distance = MathF.Sqrt((dx * dx) + (dy * dy));
            if (distance < 0.22f)
            {
                float halo = (1f - (distance / 0.22f)) * 0.55f * pulse;
                color = MascotColorMath.BlendRgb(color, GoldRgb, halo);
            }

            for (int i = 0; i < 4; i++)
            {
                float angle = (i * 1.5707964f) + 0.7853982f;
                float inner = 0.10f;
                float outer = 0.18f + (0.04f * pulse);
                float sx = MathF.Cos(angle) * inner;
                float sy = lensY + (MathF.Sin(angle) * inner);
                float ex = MathF.Cos(angle) * outer;
                float ey = lensY + (MathF.Sin(angle) * outer);
                if (SegmentDistance2D(model.X, model.Y, sx, sy, ex, ey) < 0.012f)
                {
                    color = MascotColorMath.BlendRgb(color, 0xFFF1B8u, 0.85f * pulse);
                }
            }
        }

        if (MascotVisualStateInfo.IsAlert(scene.State))
        {
            float phase = scene.ReducedMotion ? 0f : time * 0.7f;
            float ring1 = 0.12f + (phase % 0.27f);
            float ring2 = 0.12f + ((phase + 0.135f) % 0.27f);
            float dx = model.X;
            float dy = model.Y - lensY;
            float ringDistance = MathF.Sqrt((dx * dx) + (dy * dy));
            if (MathF.Abs(ringDistance - ring1) < 0.018f || MathF.Abs(ringDistance - ring2) < 0.018f)
            {
                color = MascotColorMath.BlendRgb(color, RedRgb, 0.78f);
            }
        }

        if (!hit)
        {
            return color;
        }

        float lx = model.X;
        float ly = model.Y - lensY;
        float lensDistance = MathF.Sqrt((lx * lx) + (ly * ly));
        if (lensDistance < 0.090f)
        {
            if (lensDistance > 0.075f)
            {
                color = MascotColorMath.BlendRgb(color, 0xE8B44Eu, 0.72f);
            }
            else
            {
                float warm = 1f - (lensDistance / 0.075f);
                color = MascotColorMath.BlendRgb(color, warm > 0.45f ? 0xFFD070u : 0xFFB347u, 0.30f + (0.20f * warm));
                if (MathF.Abs(MathF.Abs(lx) - 0.044f) < 0.005f && MathF.Abs(ly) < 0.055f)
                {
                    color = MascotColorMath.BlendRgb(color, 0xFFE8B0u, 0.35f);
                }

                if (MathF.Abs(ly) < 0.004f && MathF.Abs(lx) < 0.060f)
                {
                    color = MascotColorMath.BlendRgb(color, 0xFFE8B0u, 0.28f);
                }

                if (ArcBand(lx, ly, 0f, 0f, 0.060f, 2.25f, 2.95f, 0.008f))
                {
                    color = MascotColorMath.BlendRgb(color, 0xFFFFFFu, 0.45f);
                }
            }
        }

        EyeKind kind = EyeKindForState(scene);
        uint irisColor = EyeColorForState(scene);
        bool alertState = MascotVisualStateInfo.IsAlert(scene.State) || scene.State == MascotVisualState.HighContext;
        uint lineColor = alertState
            ? RedRgb
            : scene.State switch
            {
                MascotVisualState.Sleep => 0x3A1C08u,
                MascotVisualState.ToolBash or MascotVisualState.Compacting => 0x3A1C08u,
                _ => EyeInkRgb,
            };
        float eyeLookX = scene.LookX * 0.016f;
        float eyeLookY = scene.LookY * 0.009f;
        const float eyeY = 0.216f;
        for (int side = -1; side <= 1; side += 2)
        {
            color = DrawEye(
                color,
                model.X,
                model.Y,
                (side * 0.032f) + eyeLookX,
                eyeY + eyeLookY,
                0.030f,
                0.043f,
                side,
                kind,
                WarmScleraRgb,
                irisColor,
                EyeInkRgb,
                GlintRgb,
                lineColor,
                false);
        }

        return color;
    }

    private static uint OverlayBosunCat(uint color, bool hit, Vector3 model, MascotSceneParams scene)
    {
        bool sleep = scene.State == MascotVisualState.Sleep;
        float lookX = scene.LookX * 0.036f;
        float lookY = scene.LookY * 0.014f;
        if (!hit)
        {
            if (sleep)
            {
                if (model.X < -0.22f || model.X > 0.22f || model.Y < -0.16f || model.Y > -0.10f)
                {
                    return color;
                }
            }
            else
            {
                float rootShiftX = lookX * 0.72f;
                float rootShiftY = lookY * 0.70f;
                if (MathF.Abs(model.X) > 0.300f + MathF.Abs(rootShiftX)
                    || model.Y < 0.020f + rootShiftY
                    || model.Y > 0.108f + rootShiftY)
                {
                    return color;
                }
            }
        }

        if (sleep)
        {
            for (int side = -1; side <= 1; side += 2)
            {
                float startX = side * 0.058f;
                float startY = -0.125f;
                if (SegmentDistance2D(model.X, model.Y, startX, startY, side * 0.205f, -0.107f) < 0.0045f
                    || SegmentDistance2D(model.X, model.Y, startX, startY, side * 0.212f, -0.130f) < 0.0045f
                    || SegmentDistance2D(model.X, model.Y, startX, startY, side * 0.196f, -0.153f) < 0.0045f)
                {
                    color = MascotColorMath.BlendRgb(color, WhiskerRgb, 0.90f);
                }
            }
        }
        else
        {
            float rootShiftX = lookX * 0.72f;
            float rootShiftY = lookY * 0.70f;
            for (int side = -1; side <= 1; side += 2)
            {
                float startX = (side * 0.080f) + rootShiftX;
                float startY = 0.065f + rootShiftY;
                if (SegmentDistance2D(model.X, model.Y, startX, startY, side * 0.280f, 0.098f + rootShiftY) < 0.0045f
                    || SegmentDistance2D(model.X, model.Y, startX, startY, side * 0.288f, 0.064f + rootShiftY) < 0.0045f
                    || SegmentDistance2D(model.X, model.Y, startX, startY, side * 0.270f, 0.030f + rootShiftY) < 0.0045f)
                {
                    color = MascotColorMath.BlendRgb(color, WhiskerRgb, 0.90f);
                }
            }
        }

        if (!hit)
        {
            return color;
        }

        bool goggles = scene.State is MascotVisualState.Streaming or MascotVisualState.ToolBash;
        if (goggles && !sleep)
        {
            for (int side = -1; side <= 1; side += 2)
            {
                float lensX = (side * 0.066f) + lookX;
                float lensY = 0.129f + lookY;
                float dx = model.X - lensX;
                float dy = model.Y - lensY;
                float r2 = ((dx * dx) / (0.068f * 0.068f)) + ((dy * dy) / (0.052f * 0.052f));
                if (r2 <= 1f)
                {
                    if (r2 > 0.82f)
                    {
                        color = MascotColorMath.Opaque(0x0B1018u);
                    }
                    else if (r2 > 0.56f)
                    {
                        color = MascotColorMath.Opaque(VisorGlintRgb);
                    }
                    else
                    {
                        color = MascotColorMath.Opaque(0x1FB9D6u);
                    }

                    if (SegmentDistance2D(dx, dy, -0.027f, 0.018f, 0.018f, -0.014f) < 0.010f)
                    {
                        color = MascotColorMath.Opaque(0xE0FBFFu);
                    }

                    if ((dx * dx) + (dy * dy) < 0.00003f)
                    {
                        color = MascotColorMath.Opaque(GlintRgb);
                    }
                }
            }

            if (MathF.Abs(model.X - lookX) < 0.020f && MathF.Abs(model.Y - (0.129f + lookY)) < 0.012f)
            {
                color = MascotColorMath.Opaque(0x0B1018u);
            }

            if (MathF.Abs(model.Y - (0.133f + lookY)) < 0.009f
                && MathF.Abs(model.X) > 0.124f
                && MathF.Abs(model.X) < 0.190f)
            {
                color = MascotColorMath.Opaque(0x0B1018u);
            }
        }
        else
        {
            EyeKind kind = EyeKindForState(scene);
            uint irisColor = CatIrisForState(scene);
            uint lineColor = scene.State switch
            {
                MascotVisualState.Error
                    or MascotVisualState.Reconnecting
                    or MascotVisualState.HighContext
                    or MascotVisualState.Undo
                    or MascotVisualState.Abort => RedRgb,
                MascotVisualState.Approval or MascotVisualState.Compacting => AmberRgb,
                MascotVisualState.Success or MascotVisualState.Restored or MascotVisualState.Boop => EmeraldRgb,
                MascotVisualState.CacheJackpot => GoldRgb,
                MascotVisualState.Sleep => 0x4A3525u,
                _ => EyeInkRgb,
            };
            float eyeXOffset = sleep ? 0f : lookX;
            float eyeY = sleep ? -0.100f : 0.129f + lookY;
            float eyeSeparation = sleep ? 0.054f : 0.066f;
            float rx = sleep ? 0.038f : 0.042f;
            float ry = sleep ? 0.044f : 0.052f;
            for (int side = -1; side <= 1; side += 2)
            {
                color = DrawEye(
                    color,
                    model.X,
                    model.Y,
                    (side * eyeSeparation) + eyeXOffset,
                    eyeY,
                    rx,
                    ry,
                    side,
                    kind,
                    WarmScleraRgb,
                    irisColor,
                    EyeInkRgb,
                    GlintRgb,
                    lineColor,
                    kind == EyeKind.Normal && !sleep);
            }
        }

        float muzzleShiftX = sleep ? 0f : lookX * 0.72f;
        float muzzleShiftY = sleep ? 0f : lookY * 0.70f;
        float noseX = model.X - muzzleShiftX;
        float noseY = model.Y - (sleep ? -0.136f : 0.057f + muzzleShiftY);
        if (((noseX * noseX) / (0.022f * 0.022f)) + ((noseY * noseY) / (0.015f * 0.015f)) <= 1f)
        {
            color = MascotColorMath.Opaque(PinkNoseRgb);
        }

        float mouthX = muzzleShiftX;
        float mouthY = sleep ? -0.149f : 0.043f + muzzleShiftY;
        if (SegmentDistance2D(model.X, model.Y, mouthX, mouthY + 0.012f, mouthX, mouthY) < 0.004f
            || SegmentDistance2D(model.X, model.Y, mouthX, mouthY, mouthX + 0.032f, mouthY - 0.010f) < 0.004f
            || SegmentDistance2D(model.X, model.Y, mouthX, mouthY, mouthX - 0.032f, mouthY - 0.010f) < 0.004f)
        {
            color = MascotColorMath.BlendRgb(color, NoseRgb, 0.86f);
        }

        return color;
    }

    private static uint OverlayHermitShell(uint color, bool hit, Vector3 model, MascotSceneParams scene)
    {
        bool hidden = scene.State is MascotVisualState.Approval
            or MascotVisualState.Error
            or MascotVisualState.Abort;
        float time = scene.ReducedMotion ? 0f : scene.Time;
        float pulse = scene.ReducedMotion ? 1f : 0.7f + (0.3f * MathF.Sin(time * 3.2f));

        Vector3 s = MascotScenes.HermitShellLocal(new Vector3(model.X, model.Y, 0f), scene);
        if (hit && hidden && model.Y > -0.030f)
        {
            color = MascotColorMath.BlendRgb(color, 0x2A1D17u, 0.32f);
        }

        if (hit && s.Y > 0.020f && (s.X * s.X) + (s.Y * s.Y) < 0.064f)
        {
            bool ridge = ArcBand(s.X, s.Y, -0.015f, 0.055f, 0.125f, 0.45f, 2.65f, 0.015f)
                || ArcBand(s.X, s.Y, 0.040f, 0.080f, 0.080f, 0.45f, 2.55f, 0.013f)
                || ArcBand(s.X, s.Y, 0.062f, 0.098f, 0.040f, 0.40f, 2.45f, 0.011f);
            if (ridge)
            {
                color = MascotColorMath.BlendRgb(color, ShellCreamRgb, hidden ? 0.18f : 0.50f);
            }
        }

        if (hit && model.Y > -0.025f && model.Y < 0.100f && model.X > -0.155f && model.X < 0.125f)
        {
            float dChevron1 = SegmentDistance2D(model.X, model.Y, -0.085f, 0.070f, -0.030f, 0.038f);
            float dChevron2 = SegmentDistance2D(model.X, model.Y, -0.030f, 0.038f, -0.085f, 0.006f);
            float dUnder = SegmentDistance2D(model.X, model.Y, 0.000f, 0.006f, 0.075f, 0.006f);
            float glow = MathF.Min(MathF.Min(dChevron1, dChevron2), dUnder);
            if (glow < 0.030f)
            {
                color = MascotColorMath.BlendRgb(color, ShellGlowRgb, 0.38f * pulse);
            }

            if (glow < 0.015f)
            {
                color = MascotColorMath.Opaque(0xFFCF66u);
            }

            if (glow < 0.0075f)
            {
                color = MascotColorMath.Opaque(0xFFF0B8u);
            }
        }

        if (hidden)
        {
            uint eyeAccent = EyeColorForState(scene);
            uint lineColor = scene.State == MascotVisualState.Approval ? 0xFFD27Au : 0xFF8C7Cu;
            EyeKind kind = EyeKindForState(scene);
            float lookX = scene.LookX * 0.010f;
            float lookY = scene.LookY * 0.006f;
            for (int side = -1; side <= 1; side += 2)
            {
                float centerX = (side * 0.050f) + lookX;
                float centerY = -0.138f + lookY;
                float dx = model.X - centerX;
                float dy = model.Y - centerY;
                float distance = MathF.Sqrt((dx * dx) + (dy * dy));
                if (hit && distance < 0.058f)
                {
                    float halo = (1f - (distance / 0.058f)) * 0.32f * pulse;
                    color = MascotColorMath.BlendRgb(color, eyeAccent, halo);
                }

                if (hit && distance < 0.050f)
                {
                    color = DrawEye(
                        color,
                        model.X,
                        model.Y,
                        centerX,
                        centerY,
                        0.038f,
                        0.048f,
                        side,
                        kind,
                        0xFFF3D2u,
                        eyeAccent,
                        EyeInkRgb,
                        GlintRgb,
                        lineColor,
                        false);
                }
            }

            if (hit
                && (SegmentDistance2D(model.X, model.Y, -0.026f + lookX, -0.185f + lookY, lookX, -0.195f + lookY) < 0.0075f
                    || SegmentDistance2D(model.X, model.Y, lookX, -0.195f + lookY, 0.026f + lookX, -0.185f + lookY) < 0.0075f))
            {
                color = MascotColorMath.BlendRgb(color, 0x3A2418u, 0.90f);
            }

            return color;
        }

        if (!hit)
        {
            return color;
        }

        EyeKind visibleKind = EyeKindForState(scene);
        uint visibleLine = scene.State switch
        {
            MascotVisualState.Error
                or MascotVisualState.Reconnecting
                or MascotVisualState.HighContext
                or MascotVisualState.Undo
                or MascotVisualState.Abort => RedRgb,
            MascotVisualState.Success or MascotVisualState.Restored or MascotVisualState.Boop => EmeraldRgb,
            MascotVisualState.CacheJackpot => GoldRgb,
            MascotVisualState.Approval or MascotVisualState.Compacting or MascotVisualState.ToolBash => AmberRgb,
            MascotVisualState.Sleep => 0x475569u,
            _ => EyeInkRgb,
        };
        float eyeLookX = scene.LookX * 0.022f;
        float eyeLookY = scene.LookY * 0.012f;
        for (int side = -1; side <= 1; side += 2)
        {
            color = DrawGlossyEye(
                color,
                model.X,
                model.Y,
                (side * 0.060f) + eyeLookX,
                -0.120f + eyeLookY,
                0.048f,
                0.056f,
                side,
                visibleKind,
                visibleLine);
        }

        if (visibleKind is EyeKind.Normal or EyeKind.Round or EyeKind.Happy)
        {
            float mouthY = -0.170f + eyeLookY;
            if (SegmentDistance2D(model.X, model.Y, -0.030f + eyeLookX, mouthY + 0.010f, eyeLookX, mouthY) < 0.0075f
                || SegmentDistance2D(model.X, model.Y, eyeLookX, mouthY, 0.030f + eyeLookX, mouthY + 0.010f) < 0.0075f)
            {
                color = MascotColorMath.BlendRgb(color, 0x3A2418u, 0.90f);
            }
        }

        return color;
    }

    private static uint OverlayGlasses(
        uint color,
        bool hit,
        Vector3 model,
        MascotSceneParams scene,
        MascotRenderInput input)
    {
        if (!hit)
        {
            return color;
        }

        float centerX = scene.LookX * 0.014f;
        float baseY;
        float lensOffset;
        float halfWidth;
        float halfHeight;
        switch (input.Candidate)
        {
            case MascotCandidateId.Portopus:
                baseY = 0.070f;
                lensOffset = 0.070f;
                halfWidth = 0.060f;
                halfHeight = 0.046f;
                break;
            case MascotCandidateId.BeaconBuoy:
                baseY = 0.216f;
                lensOffset = 0.032f;
                halfWidth = 0.036f;
                halfHeight = 0.048f;
                break;
            case MascotCandidateId.BosunCat:
                baseY = 0.129f;
                lensOffset = 0.066f;
                halfWidth = 0.058f;
                halfHeight = 0.046f;
                break;
            case MascotCandidateId.HermitShell:
                baseY = -0.120f;
                lensOffset = 0.060f;
                halfWidth = 0.052f;
                halfHeight = 0.050f;
                break;
            case MascotCandidateId.HarborSeal:
                baseY = 0.133f;
                lensOffset = 0.076f;
                halfWidth = 0.060f;
                halfHeight = 0.052f;
                break;
            default:
                baseY = 0.136f;
                lensOffset = 0.070f;
                halfWidth = 0.052f;
                halfHeight = 0.036f;
                break;
        }

        float slide = Math.Clamp(input.GlassesSlide, 0f, 1f);
        float centerY = baseY + ((1f - slide) * 0.45f);
        for (int side = -1; side <= 1; side += 2)
        {
            float lensCenterX = centerX + (side * lensOffset);
            float dx = model.X - lensCenterX;
            float dy = model.Y - centerY;
            if (MathF.Abs(dx) <= halfWidth && MathF.Abs(dy) <= halfHeight)
            {
                bool rim = MathF.Abs(dx) > halfWidth - 0.008f || MathF.Abs(dy) > halfHeight - 0.008f;
                color = MascotColorMath.Opaque(rim ? 0x1C2430u : GlassesRgb);
                if (side < 0
                    && MathF.Abs((dx * 0.8f) - dy) < halfHeight * 0.28f
                    && MathF.Abs(dx) < halfWidth * 0.66f)
                {
                    color = MascotColorMath.Opaque(GlassesGlintRgb);
                }
            }

            float armStart = side * (lensOffset + halfWidth);
            float armEnd = side * (lensOffset + halfWidth + 0.052f);
            float minArm = MathF.Min(armStart, armEnd);
            float maxArm = MathF.Max(armStart, armEnd);
            if (model.X >= minArm && model.X <= maxArm && MathF.Abs(model.Y - (centerY + 0.010f)) < 0.007f)
            {
                color = MascotColorMath.Opaque(GlassesRgb);
            }
        }

        float bridgeHalf = MathF.Max(0.010f, lensOffset - halfWidth + 0.004f);
        if (MathF.Abs(model.X - centerX) <= bridgeHalf
            && MathF.Abs(model.Y - centerY) <= halfHeight * 0.30f)
        {
            color = MascotColorMath.Opaque(GlassesRgb);
        }

        return color;
    }

    private static uint ApplyStateOverlay(uint color, Vector3 world, Vector3 model, MascotSceneParams scene)
    {
        float time = scene.ReducedMotion ? 0f : scene.Time;
        switch (scene.State)
        {
            case MascotVisualState.Idle:
            {
                if (scene.ReducedMotion)
                {
                    break;
                }

                MascotFrameDerived? derived = scene.Derived;
                if (scene.IdleMicroScene == MascotBehavior.LookAroundScene)
                {
                    float dir = scene.LookX >= 0f ? 1f : -1f;
                    if (MathF.Abs(scene.LookX) > 0.12f
                        && MathF.Abs(world.X) <= 0.43f
                        && world.Y >= 0.08f
                        && world.Y <= 0.22f)
                    {
                        float alpha = MathF.Min(0.72f, 0.28f + (MathF.Abs(scene.LookX) * 0.42f));
                        float gx = 0.35f * dir;
                        float gy = 0.15f;
                        float back = 0.050f * dir;
                        if (SegmentDistance2D(world.X, world.Y, gx - back, gy + 0.058f, gx + (0.012f * dir), gy) < 0.010f
                            || SegmentDistance2D(world.X, world.Y, gx + (0.012f * dir), gy, gx - back, gy - 0.058f) < 0.010f)
                        {
                            color = MascotColorMath.BlendRgb(color, CyanRgb, alpha);
                        }
                    }
                }
                else if (scene.IdleMicroScene == MascotBehavior.CatchBubbleScene)
                {
                    float bx;
                    float by;
                    float br;
                    float pop;
                    bool bubbleVisible;
                    if (derived is not null)
                    {
                        bx = derived.IdleBubbleX;
                        by = derived.IdleBubbleY;
                        br = derived.IdleBubbleRadius;
                        pop = derived.IdleBubblePop;
                        bubbleVisible = derived.IdleBubbleVisible;
                    }
                    else
                    {
                        MascotBehavior.CatchBubble(scene, out bx, out by, out br, out pop, out bubbleVisible);
                    }

                    float reach = br + 0.11f;
                    if (model.X < bx - reach || model.X > bx + reach
                        || model.Y < by - reach || model.Y > by + reach)
                    {
                        break;
                    }

                    float dx = model.X - bx;
                    float dy = model.Y - by;
                    float dist = MathF.Sqrt((dx * dx) + (dy * dy));
                    if (bubbleVisible)
                    {
                        if (MathF.Abs(dist - br) < 0.0075f)
                        {
                            color = MascotColorMath.BlendRgb(color, BubbleRgb, 0.92f);
                        }

                        float gx = dx + (br * 0.34f);
                        float gy = dy - (br * 0.36f);
                        if ((gx * gx) + (gy * gy) < 0.00007f)
                        {
                            color = MascotColorMath.BlendRgb(color, 0xFFFFFFu, 0.90f);
                        }
                    }
                    else if (pop > 0f)
                    {
                        float fade = 1f - pop;
                        float ringRadius = br + (0.070f * pop);
                        if (MathF.Abs(dist - ringRadius) < 0.009f)
                        {
                            color = MascotColorMath.BlendRgb(color, BubbleRgb, 0.85f * fade);
                        }

                        Vector3 mp = new(model.X, model.Y, 0f);
                        for (int i = 0; i < 4; i++)
                        {
                            float angle = (i * 1.5707964f) + 0.7853982f;
                            float px = bx + (MathF.Cos(angle) * ringRadius * 0.72f);
                            float py = by + (MathF.Sin(angle) * ringRadius * 0.72f);
                            color = DrawSparkle(color, mp, px, py, 0.022f, i % 2 == 0 ? GoldRgb : WhiteRgb, 0.88f * fade, scene.ArtStyle);
                        }
                    }
                }
                else if (scene.IdleMicroScene == MascotBehavior.AdjustGearScene)
                {
                    float gear = derived?.IdleGear ?? MascotBehavior.GearAdjust(scene);
                    if (gear > 0f)
                    {
                        float gx;
                        float gy;
                        switch (scene.Candidate)
                        {
                            case MascotCandidateId.Portopus:
                                gx = 0f;
                                gy = 0.330f;
                                break;
                            case MascotCandidateId.BeaconBuoy:
                                gx = 0f;
                                gy = 0.318f;
                                break;
                            case MascotCandidateId.BosunCat:
                                gx = 0f;
                                gy = 0.292f;
                                break;
                            case MascotCandidateId.HermitShell:
                                gx = 0.010f;
                                gy = 0.060f;
                                break;
                            default:
                                gx = 0.165f;
                                gy = -0.012f;
                                break;
                        }

                        if (MathF.Abs(model.X - gx) > 0.12f || MathF.Abs(model.Y - gy) > 0.08f)
                        {
                            break;
                        }

                        float pulse = 0.65f + (0.35f * MathF.Sin(time * 5f));
                        Vector3 mp = new(model.X, model.Y, 0f);
                        color = DrawSparkle(color, mp, gx - 0.052f, gy + 0.018f, 0.030f, GoldRgb, 0.84f * pulse, scene.ArtStyle);
                        color = DrawSparkle(color, mp, gx + 0.058f, gy - 0.010f, 0.022f, CyanRgb, 0.72f * pulse, scene.ArtStyle);
                    }
                }
                else
                {
                    float yawn = derived?.IdleYawn ?? MascotBehavior.YawnAmount(scene);
                    if (yawn > 0.05f && scene.Candidate == MascotCandidateId.BeaconBuoy)
                    {
                        if (MathF.Abs(model.X - 0.14f) <= 0.08f && MathF.Abs(model.Y - 0.255f) <= 0.07f)
                        {
                            Vector3 mp = new(model.X, model.Y, 0f);
                            color = DrawSparkle(color, mp, 0.115f, 0.275f, 0.034f, 0xFFF1C9u, 0.72f * yawn, scene.ArtStyle);
                            color = DrawSparkle(color, mp, 0.170f, 0.235f, 0.024f, WhiteRgb, 0.62f * yawn, scene.ArtStyle);
                        }
                    }
                    else if (yawn > 0.05f)
                    {
                        float mouthX;
                        float mouthY;
                        float mouthRx;
                        float mouthRy;
                        switch (scene.Candidate)
                        {
                            case MascotCandidateId.Portopus:
                                mouthX = 0f;
                                mouthY = 0.012f;
                                mouthRx = 0.045f;
                                mouthRy = 0.005f + (0.028f * yawn);
                                break;
                            case MascotCandidateId.HarborSeal:
                                mouthX = 0f;
                                mouthY = 0.042f;
                                mouthRx = 0.038f;
                                mouthRy = 0.004f + (0.026f * yawn);
                                break;
                            case MascotCandidateId.HermitShell:
                                mouthX = 0f;
                                mouthY = -0.170f;
                                mouthRx = 0.030f;
                                mouthRy = 0.004f + (0.024f * yawn);
                                break;
                            default:
                                mouthX = 0f;
                                mouthY = 0.043f;
                                mouthRx = 0.030f;
                                mouthRy = 0.005f + (0.022f * yawn);
                                break;
                        }

                        float dx = model.X - mouthX;
                        float dy = model.Y - mouthY;
                        if (MathF.Abs(dx) <= mouthRx && MathF.Abs(dy) <= mouthRy)
                        {
                            float r2 = ((dx * dx) / (mouthRx * mouthRx)) + ((dy * dy) / (mouthRy * mouthRy));
                            if (r2 <= 1f)
                            {
                                color = MascotColorMath.Opaque(0x2A1018u);
                                if (dy < -mouthRy * 0.25f)
                                {
                                    color = MascotColorMath.Opaque(0xD96C6Cu);
                                }
                            }
                        }
                    }
                }

                break;
            }

            case MascotVisualState.Thinking:
                for (int i = 0; i < 3; i++)
                {
                    float cx = 0.34f + (i * 0.085f);
                    float cy = 0.20f + (i * 0.045f);
                    float radius = 0.022f + (0.008f * (scene.ReducedMotion ? 0.5f : MathF.Sin((time * 4f) - (i * 0.8f))));
                    if (((world.X - cx) * (world.X - cx)) + ((world.Y - cy) * (world.Y - cy)) <= radius * radius)
                    {
                        color = MascotColorMath.BlendRgb(color, CyanRgb, 0.82f);
                    }
                }

                break;

            case MascotVisualState.Working:
                for (int i = 0; i < 3; i++)
                {
                    float shift = scene.ReducedMotion ? 0f : MathF.Sin((time * 4f) + i) * 0.025f;
                    float y = 0.16f - (i * 0.11f);
                    if (SegmentDistance2D(world.X, world.Y, -0.54f + shift, y, -0.39f + shift, y - 0.06f) < 0.011f
                        || SegmentDistance2D(world.X, world.Y, 0.39f - shift, y, 0.54f - shift, y - 0.06f) < 0.011f)
                    {
                        color = MascotColorMath.BlendRgb(color, CyanRgb, 0.72f);
                    }
                }

                break;

            case MascotVisualState.Approval:
            {
                if (scene.Candidate == MascotCandidateId.HarborSeal)
                {
                    // The seal carries its own large glowing SEAL stamp plate.
                    break;
                }

                float cx = 0.44f;
                float cy = 0.21f;
                float radius = MathF.Sqrt(((world.X - cx) * (world.X - cx)) + ((world.Y - cy) * (world.Y - cy)));
                float pulse = scene.ReducedMotion ? 1f : 0.8f + (0.2f * MathF.Sin(time * 4f));
                if (MathF.Abs(radius - 0.068f) < 0.010f)
                {
                    color = MascotColorMath.BlendRgb(color, AmberRgb, 0.88f * pulse);
                }
                else if (radius < 0.058f)
                {
                    float check1 = SegmentDistance2D(world.X, world.Y, cx - 0.030f, cy - 0.002f, cx - 0.006f, cy - 0.026f);
                    float check2 = SegmentDistance2D(world.X, world.Y, cx - 0.006f, cy - 0.026f, cx + 0.034f, cy + 0.028f);
                    if (MathF.Min(check1, check2) < 0.010f)
                    {
                        color = MascotColorMath.BlendRgb(color, 0xFFFFFFu, 0.92f);
                    }
                }

                break;
            }

            case MascotVisualState.Subagents:
            {
                int subagents = Math.Clamp(scene.ActiveSubagents, 0, 8);
                float orbitX = model.X;
                float orbitY = model.Y - 0.04f;
                float ellipse = ((orbitX * orbitX) / (0.38f * 0.38f)) + ((orbitY * orbitY) / (0.20f * 0.20f));
                if (MathF.Abs(ellipse - 1f) < 0.050f)
                {
                    float angle = MathF.Atan2(orbitY, orbitX);
                    float dash = MathF.Sin((angle * 5f) + (scene.ReducedMotion ? 0f : time * 0.9f));
                    if (dash > 0.20f)
                    {
                        color = MascotColorMath.BlendRgb(color, OrbiterRgb, 0.34f);
                    }
                }

                if (scene.Candidate != MascotCandidateId.Portopus && subagents > 0)
                {
                    float step = 6.2831853f / subagents;
                    for (int i = 0; i < subagents; i++)
                    {
                        float angle = (i * step) + 0.4f + (scene.ReducedMotion ? 0f : time * 1.1f);
                        float cx = MathF.Cos(angle) * 0.36f;
                        float cy = 0.04f + (MathF.Sin(angle) * 0.19f);
                        float dx = model.X - cx;
                        float dy = model.Y - cy;
                        if ((dx * dx) + (dy * dy) < 0.0017f)
                        {
                            color = MascotColorMath.BlendRgb(color, i % 2 == 0 ? OrbiterRgb : GoldRgb, 0.95f);
                        }
                    }
                }

                break;
            }

            case MascotVisualState.Reconnecting:
            {
                float phase = scene.ReducedMotion ? 0f : time * 0.7f;
                float ring1 = 0.12f + (phase % 0.27f);
                float ring2 = 0.12f + ((phase + 0.135f) % 0.27f);
                float distance = MathF.Sqrt((world.X * world.X) + (world.Y * world.Y));
                if (MathF.Abs(distance - ring1) < 0.016f || MathF.Abs(distance - ring2) < 0.016f)
                {
                    color = MascotColorMath.BlendRgb(color, RedRgb, 0.68f);
                }

                break;
            }

            case MascotVisualState.Error:
            {
                color = DrawBubbles(color, world, time, 0.8f);
                if (MathF.Abs(world.X - 0.42f) < 0.018f && world.Y > 0.13f && world.Y < 0.29f && world.Y < 0.24f)
                {
                    color = MascotColorMath.BlendRgb(color, RedRgb, 0.9f);
                }

                if (((world.X - 0.42f) * (world.X - 0.42f)) + ((world.Y - 0.11f) * (world.Y - 0.11f)) < 0.0005f)
                {
                    color = MascotColorMath.BlendRgb(color, RedRgb, 0.9f);
                }

                break;
            }

            case MascotVisualState.Success:
            {
                float cx = 0.42f;
                float cy = 0.21f;
                float d1 = SegmentDistance2D(world.X, world.Y, cx - 0.034f, cy, cx - 0.010f, cy - 0.024f);
                float d2 = SegmentDistance2D(world.X, world.Y, cx - 0.010f, cy - 0.024f, cx + 0.038f, cy + 0.030f);
                if (MathF.Min(d1, d2) < 0.011f)
                {
                    color = MascotColorMath.BlendRgb(color, EmeraldRgb, 0.92f);
                }

                color = DrawSparkle(color, world, -0.40f, 0.22f, 0.034f, EmeraldRgb, 0.72f, scene.ArtStyle);
                color = DrawSparkle(color, world, 0.50f, 0.04f, 0.026f, EmeraldRgb, 0.72f, scene.ArtStyle);
                break;
            }

            case MascotVisualState.Sleep:
            {
                float drift = scene.ReducedMotion ? 0f : 0.018f * MathF.Sin(time * 1.6f);
                color = DrawZ(color, world, 0.24f + drift, 0.21f, 0.050f, 0.78f);
                color = DrawZ(color, world, 0.34f + (drift * 1.2f), 0.28f, 0.066f, 0.86f);
                color = DrawZ(color, world, 0.47f + (drift * 1.4f), 0.35f, 0.086f, 0.94f);
                break;
            }

            case MascotVisualState.Boop:
                for (int i = 0; i < 8; i++)
                {
                    float angle = i * 0.7853982f;
                    float pulse = scene.ReducedMotion ? 0f : MathF.Sin((time * 10f) + i) * 0.025f;
                    float r1 = 0.20f + pulse;
                    float r2 = 0.27f + pulse;
                    if (SegmentDistance2D(
                            world.X,
                            world.Y,
                            MathF.Cos(angle) * r1,
                            MathF.Sin(angle) * r1 * 0.60f,
                            MathF.Cos(angle) * r2,
                            MathF.Sin(angle) * r2 * 0.60f) < 0.012f)
                    {
                        color = MascotColorMath.BlendRgb(color, i % 2 == 0 ? CyanRgb : WhiteRgb, 0.82f);
                    }
                }

                break;

            case MascotVisualState.UserTyping:
            {
                float blink = scene.ReducedMotion ? 0.9f : (MathF.Sin(time * 5f) > -0.2f ? 0.88f : 0.28f);
                if (MathF.Abs(world.X - 0.37f) < 0.012f && world.Y > -0.06f && world.Y < 0.08f)
                {
                    color = MascotColorMath.BlendRgb(color, WhiteRgb, blink);
                }

                break;
            }

            case MascotVisualState.Streaming:
                for (int i = 0; i < 3; i++)
                {
                    float drift = scene.ReducedMotion ? 0f : (time * 0.22f) % 0.12f;
                    float y = 0.15f - (i * 0.10f);
                    if (SegmentDistance2D(world.X, world.Y, 0.32f + drift, y, 0.55f + drift, y) < 0.018f
                        || SegmentDistance2D(world.X, world.Y, -0.55f - drift, y, -0.32f - drift, y) < 0.018f)
                    {
                        color = MascotColorMath.BlendRgb(color, CyanRgb, 0.78f);
                    }
                }

                color = DrawSparkle(color, world, 0.42f, 0.30f, 0.050f, CyanRgb, 0.9f, scene.ArtStyle);
                color = DrawSparkle(color, world, -0.42f, 0.30f, 0.045f, WhiteRgb, 0.85f, scene.ArtStyle);
                color = DrawSparkle(color, world, 0.48f, -0.18f, 0.035f, CyanRgb, 0.8f, scene.ArtStyle);
                break;

            case MascotVisualState.ToolRead:
            {
                float scanY = scene.ReducedMotion ? 0.02f : 0.27f * MathF.Sin(time * 3.2f);
                if (MathF.Abs(world.X) < 0.56f && MathF.Abs(world.Y - scanY) < 0.012f)
                {
                    color = MascotColorMath.BlendRgb(color, CyanRgb, 0.76f);
                }

                if (MathF.Abs(world.X) > 0.56f && MathF.Abs(world.X) < 0.575f && MathF.Abs(world.Y) < 0.27f)
                {
                    color = MascotColorMath.BlendRgb(color, CyanRgb, 0.55f);
                }

                break;
            }

            case MascotVisualState.ToolEdit:
            {
                float pulse = scene.ReducedMotion ? 1f : 0.72f + (0.28f * MathF.Sin(time * 6f));
                color = DrawSparkle(color, world, -0.36f, 0.08f, 0.038f, VisorGlintRgb, 0.88f * pulse, scene.ArtStyle);
                color = DrawSparkle(color, world, 0.36f, 0.14f, 0.034f, VisorGlintRgb, 0.86f * pulse, scene.ArtStyle);
                color = DrawSparkle(color, world, 0.30f, -0.10f, 0.028f, CyanRgb, 0.80f * pulse, scene.ArtStyle);
                color = DrawSparkle(color, world, -0.30f, -0.10f, 0.026f, VisorGlintRgb, 0.76f * pulse, scene.ArtStyle);
                break;
            }

            case MascotVisualState.ToolBash:
            {
                float pulse = scene.ReducedMotion ? 1f : 0.72f + (0.28f * MathF.Sin(time * 7f));
                uint boltRgb = scene.ArtStyle == MascotArtStyle.HarborMix ? 0xFFF4D6u : OrangeRgb;
                color = DrawSparkle(color, world, 0.36f, 0.20f, 0.038f, SparkRgb, 0.9f * pulse, scene.ArtStyle);
                color = DrawSparkle(color, world, -0.34f, -0.04f, 0.034f, OrangeRgb, 0.86f * pulse, scene.ArtStyle);
                color = DrawSparkle(color, world, 0.34f, -0.12f, 0.030f, SparkRgb, 0.82f * pulse, scene.ArtStyle);
                if (SegmentDistance2D(world.X, world.Y, 0.35f, 0.30f, 0.42f, 0.24f) < 0.010f
                    || SegmentDistance2D(world.X, world.Y, 0.42f, 0.24f, 0.35f, 0.18f) < 0.010f)
                {
                    color = MascotColorMath.BlendRgb(color, boltRgb, scene.ArtStyle == MascotArtStyle.HarborMix ? 0.96f : 0.85f);
                }

                break;
            }

            case MascotVisualState.CacheJackpot:
            {
                float pulse = scene.ReducedMotion ? 1f : 0.72f + (0.28f * MathF.Sin(time * 7f));
                color = DrawSparkle(color, world, -0.42f, 0.22f, 0.045f, GoldRgb, 0.92f * pulse, scene.ArtStyle);
                color = DrawSparkle(color, world, 0.42f, 0.26f, 0.052f, GoldRgb, 0.92f * pulse, scene.ArtStyle);
                color = DrawSparkle(color, world, -0.34f, -0.08f, 0.032f, GoldRgb, 0.84f * pulse, scene.ArtStyle);
                color = DrawSparkle(color, world, 0.46f, -0.10f, 0.036f, GoldRgb, 0.86f * pulse, scene.ArtStyle);
                break;
            }

            case MascotVisualState.HighContext:
            {
                float distance = MathF.Sqrt((world.X * world.X) + (world.Y * world.Y));
                float pulse = scene.ReducedMotion ? 0.8f : 0.7f + (0.3f * MathF.Sin(time * 4f));
                if (MathF.Abs(distance - 0.34f) < 0.015f)
                {
                    color = MascotColorMath.BlendRgb(color, RedRgb, 0.62f * pulse);
                }

                float sweatX;
                float sweatY;
                switch (scene.Candidate)
                {
                    case MascotCandidateId.Portopus:
                        sweatX = 0.150f;
                        sweatY = 0.175f;
                        break;
                    case MascotCandidateId.BeaconBuoy:
                        sweatX = 0.115f;
                        sweatY = 0.230f;
                        break;
                    case MascotCandidateId.BosunCat:
                        sweatX = 0.135f;
                        sweatY = 0.200f;
                        break;
                    case MascotCandidateId.HermitShell:
                        sweatX = 0.165f;
                        sweatY = 0.110f;
                        break;
                    default:
                        sweatX = 0.145f;
                        sweatY = 0.195f;
                        break;
                }

                float dx = model.X - sweatX;
                float dy = model.Y - sweatY;
                if (((dx * dx) / (0.018f * 0.018f)) + ((dy * dy) / (0.030f * 0.030f)) <= 1f && dy < 0.022f)
                {
                    color = MascotColorMath.BlendRgb(color, SweatRgb, 0.9f);
                    if ((dx + 0.006f) * (dx + 0.006f) + ((dy - 0.010f) * (dy - 0.010f)) < 0.00005f)
                    {
                        color = MascotColorMath.BlendRgb(color, 0xFFFFFFu, 0.92f);
                    }
                }

                break;
            }

            case MascotVisualState.Compacting:
            {
                float squeeze = scene.ReducedMotion ? 0f : 0.015f * MathF.Sin(time * 5f);
                float left = -0.50f + squeeze;
                float right = 0.50f - squeeze;
                if (SegmentDistance2D(world.X, world.Y, left, 0.14f, left + 0.09f, 0.02f) < 0.011f
                    || SegmentDistance2D(world.X, world.Y, left + 0.09f, 0.02f, left, -0.10f) < 0.011f
                    || SegmentDistance2D(world.X, world.Y, right, 0.14f, right - 0.09f, 0.02f) < 0.011f
                    || SegmentDistance2D(world.X, world.Y, right - 0.09f, 0.02f, right, -0.10f) < 0.011f)
                {
                    color = MascotColorMath.BlendRgb(color, AmberRgb, 0.78f);
                }

                break;
            }

            case MascotVisualState.Restored:
            {
                float pulse = scene.ReducedMotion ? 1f : 0.72f + (0.28f * MathF.Sin(time * 5f));
                color = DrawDroplet(color, world, -0.40f, 0.18f, 0.030f, EmeraldRgb, 0.88f * pulse);
                color = DrawDroplet(color, world, 0.42f, 0.20f, 0.034f, EmeraldRgb, 0.9f * pulse);
                color = DrawDroplet(color, world, -0.28f, -0.12f, 0.024f, 0x7FD962u, 0.82f * pulse);
                color = DrawDroplet(color, world, 0.30f, -0.14f, 0.028f, EmeraldRgb, 0.84f * pulse);
                break;
            }

            case MascotVisualState.Undo:
            {
                float pulse = scene.ReducedMotion ? 1f : 0.72f + (0.28f * MathF.Sin(time * 5f));
                for (int i = 0; i < 3; i++)
                {
                    float cx = -0.54f + (i * 0.085f);
                    if (SegmentDistance2D(world.X, world.Y, cx, 0.18f, cx + 0.055f, 0.11f) < 0.011f
                        || SegmentDistance2D(world.X, world.Y, cx + 0.055f, 0.11f, cx, 0.04f) < 0.011f)
                    {
                        color = MascotColorMath.BlendRgb(color, RedRgb, 0.85f * pulse);
                    }
                }

                break;
            }

            case MascotVisualState.Abort:
            {
                color = DrawBubbles(color, world, time, 0.8f);
                float cx = 0.42f;
                float cy = 0.20f;
                if (SegmentDistance2D(world.X, world.Y, cx - 0.035f, cy - 0.035f, cx + 0.035f, cy + 0.035f) < 0.012f
                    || SegmentDistance2D(world.X, world.Y, cx - 0.035f, cy + 0.035f, cx + 0.035f, cy - 0.035f) < 0.012f)
                {
                    color = MascotColorMath.BlendRgb(color, RedRgb, 0.9f);
                }

                break;
            }
        }

        return color;
    }

    private static uint DrawZ(uint color, Vector3 world, float cx, float cy, float size, float alpha)
    {
        float lx = world.X - cx;
        float ly = world.Y - cy;
        float half = size * 0.5f;
        float thickness = size * 0.13f;
        bool inBounds = MathF.Abs(lx) <= half && MathF.Abs(ly) <= half;
        if (!inBounds)
        {
            return color;
        }

        bool top = MathF.Abs(ly - half) < thickness;
        bool bottom = MathF.Abs(ly + half) < thickness;
        bool diagonal = MathF.Abs(lx + ly) < thickness;
        return top || bottom || diagonal
            ? MascotColorMath.BlendRgb(color, ZzzRgb, alpha)
            : color;
    }

    private static uint DrawSparkle(
        uint color,
        Vector3 world,
        float cx,
        float cy,
        float radius,
        uint rgb,
        float alpha,
        MascotArtStyle style)
    {
        float dx = MathF.Abs(world.X - cx);
        float dy = MathF.Abs(world.Y - cy);
        if (style == MascotArtStyle.HarborMix)
        {
            float glint = radius * 0.26f;
            return dx <= glint && dy <= glint
                ? MascotColorMath.BlendRgb(color, rgb, alpha * 0.72f)
                : color;
        }

        bool horizontal = dy < radius * 0.24f && dx < radius;
        bool vertical = dx < radius * 0.24f && dy < radius;
        bool diagonal = (dx + dy) < radius * 0.62f;
        return horizontal || vertical || diagonal
            ? MascotColorMath.BlendRgb(color, rgb, alpha)
            : color;
    }

    private static uint DrawDroplet(uint color, Vector3 world, float cx, float cy, float radius, uint rgb, float alpha)
    {
        float dx = world.X - cx;
        float dy = world.Y - cy;
        if (((dx * dx) / (radius * radius)) + ((dy * dy) / (radius * radius * 1.5f)) <= 1f)
        {
            color = MascotColorMath.BlendRgb(color, rgb, alpha);
            if ((dx + radius * 0.25f) * (dx + radius * 0.25f) + ((dy - radius * 0.25f) * (dy - radius * 0.25f)) < radius * radius * 0.10f)
            {
                color = MascotColorMath.BlendRgb(color, 0xFFFFFFu, alpha * 0.8f);
            }
        }

        return color;
    }

    private static uint DrawBubbles(uint color, Vector3 world, float time, float alpha)
    {
        for (int i = 0; i < 4; i++)
        {
            float phase = ((time * 0.5f) + (i * 0.9f)) % 1f;
            float cx = -0.42f + (i * 0.26f);
            float cy = -0.20f + (phase * 0.30f) + ((i & 1) * 0.04f);
            float radius = 0.022f + ((i & 1) * 0.010f);
            float dx = world.X - cx;
            float dy = world.Y - cy;
            float distance = MathF.Sqrt((dx * dx) + (dy * dy));
            if (MathF.Abs(distance - radius) < 0.008f)
            {
                color = MascotColorMath.BlendRgb(color, BubbleRgb, alpha * 0.85f);
            }
        }

        return color;
    }

    private void RasterizeBraille(MascotSceneParams scene)
    {
        if (scene.CustomModel is not null)
        {
            return;
        }

        switch (scene.Candidate)
        {
            case MascotCandidateId.Portopus:
                RasterizePortopusBraille(scene);
                break;
            case MascotCandidateId.BeaconBuoy:
                RasterizeBeaconBraille(scene);
                break;
            case MascotCandidateId.BosunCat:
                RasterizeWhiskerBraille(scene, true);
                break;
            case MascotCandidateId.HermitShell:
                RasterizeHermitBraille(scene);
                break;
            case MascotCandidateId.HarborSeal:
                RasterizeWhiskerBraille(scene, false);
                break;
        }

        if (scene.State == MascotVisualState.Sleep)
        {
            PlotBrailleModelWorld(0.34f, 0.26f, ZzzRgb, 190);
            PlotBrailleModelWorld(0.44f, 0.33f, ZzzRgb, 210);
        }
    }

    private void PlotParticleBraille(MascotParticle particle, uint rimRgb, MascotArtStyle style)
    {
        int gridW = _cols * 2;
        int gridH = _rows * 4;
        if (gridW <= 1 || gridH <= 1)
        {
            return;
        }

        int bx = (int)MathF.Round(((particle.X + 1f) * 0.5f) * (gridW - 1));
        int by = (int)MathF.Round(((1f - particle.Y) * 0.5f) * (gridH - 1));
        switch (particle.Kind)
        {
            case MascotParticleKind.MicroTagPercent:
            case MascotParticleKind.MicroTagCheck:
            case MascotParticleKind.MicroTagLightning:
            {
                MascotMicroTags.GetTagSize(particle.Kind, out int tagW, out int tagH);
                uint tagRgb = MascotStyleKernel.MicroTagColor(style, MascotMicroTags.BaseColor(particle.Kind));
                Span<int> coords = stackalloc int[128];
                int dots = MascotMicroTags.BuildDotCoords(particle.Kind, particle.TagValue, coords);
                MascotBounds bounds = _frameInfo.FigureBounds;
                int originX = bounds.IsEmpty ? bx - (tagW / 2) : bounds.Right + 2;
                int originY = bounds.IsEmpty ? by - (tagH / 2) : bounds.Top * 2;
                if (originX + tagW >= gridW)
                {
                    originX = Math.Max(2, gridW - 2 - tagW);
                }

                if (originY < 2)
                {
                    originY = 2;
                }

                if (originY + tagH >= gridH - 2)
                {
                    originY = Math.Max(2, gridH - 2 - tagH);
                }

                for (int i = 0; i < dots; i++)
                {
                    PlotBrailleDot(
                        originX + coords[i * 2],
                        originY + coords[(i * 2) + 1],
                        tagRgb,
                        255);
                }

                break;
            }
            case MascotParticleKind.Bubble:
                for (int dy = -2; dy <= 2; dy++)
                {
                    for (int dx = -2; dx <= 2; dx++)
                    {
                        float distance = MathF.Sqrt((dx * dx) + (dy * dy));
                        if (MathF.Abs(distance - 1.4f) <= 0.6f)
                        {
                            PlotBrailleDot(bx + dx, by + dy, BubbleRgb, 220);
                        }
                    }
                }

                if (bx >= 0 && bx < gridW && by >= 0 && by < gridH)
                {
                    PlotBrailleDot(bx, by, BubbleRgb, 150);
                }

                break;
            case MascotParticleKind.Spark:
                PlotBrailleDot(bx, by, SparkRgb, 255);
                PlotBrailleDot(bx + 1, by, SparkRgb, 180);
                break;
            case MascotParticleKind.Sonar:
            {
                float rx = MathF.Abs(particle.Radius) * gridW * 0.5f;
                float ry = MathF.Abs(particle.Radius) * gridH * 0.5f;
                int points = Math.Max(12, (int)MathF.Min(48f, (rx + ry) * 0.9f));
                for (int i = 0; i < points; i++)
                {
                    float angle = (i * 6.2831853f) / points;
                    PlotBrailleDot(
                        bx + (int)MathF.Round(MathF.Cos(angle) * rx),
                        by + (int)MathF.Round(MathF.Sin(angle) * ry),
                        rimRgb,
                        190);
                }

                break;
            }
            default:
                PlotBrailleDot(bx, by, OrbiterRgb, 255);
                PlotBrailleDot(bx + 1, by + 1, OrbiterRgb, 220);
                PlotBrailleDot(bx - 1, by + 1, OrbiterRgb, 180);
                break;
        }
    }

    private void PlotBrailleDot(int gx, int gy, uint rgb, byte strength)
    {
        if (gx < 0 || gy < 0)
        {
            return;
        }

        int cx = gx >> 1;
        int cy = gy >> 2;
        if (cx <= 0 || cy <= 0 || cx >= _cols - 1 || cy >= _rows - 1)
        {
            return;
        }

        int lx = gx & 1;
        int ly = gy & 3;
        int bitIndex = lx == 0
            ? (ly switch { 0 => 0, 1 => 1, 2 => 2, _ => 6 })
            : (ly switch { 0 => 3, 1 => 4, 2 => 5, _ => 7 });
        int index = (cy * _cols) + cx;
        byte bit = (byte)(1 << bitIndex);
        _brailleMask[index] |= bit;
        if (strength > _brailleStrength[index])
        {
            _brailleStrength[index] = strength;
            _brailleColor[index] = rgb & 0x00FF_FFFFu;
        }
    }

    private void PlotBrailleModel(float mx, float my, uint rgb, byte strength)
    {
        int gridW = _cols * 2;
        int sceneGridH = (_rows - WaterRows) * 4;
        if (gridW <= 1 || sceneGridH <= 1)
        {
            return;
        }

        float worldX = mx * _frameScale;
        float worldY = (my * _frameScale) + _frameTranslateY;
        float nx = (worldX + MascotScenes.WorldHalfWidth) / (MascotScenes.WorldHalfWidth * 2f);
        float ny = (_worldHalfHeight - worldY) / (_worldHalfHeight * 2f);
        int bx = (int)MathF.Round(nx * (gridW - 1));
        int by = (int)MathF.Round(ny * (sceneGridH - 1));
        PlotBrailleDot(bx, by, rgb, strength);
    }

    private void PlotBrailleModelWorld(float worldX, float worldY, uint rgb, byte strength)
    {
        int gridW = _cols * 2;
        int sceneGridH = (_rows - WaterRows) * 4;
        if (gridW <= 1 || sceneGridH <= 1)
        {
            return;
        }

        float nx = (worldX + MascotScenes.WorldHalfWidth) / (MascotScenes.WorldHalfWidth * 2f);
        float ny = (_worldHalfHeight - worldY) / (_worldHalfHeight * 2f);
        PlotBrailleDot(
            (int)MathF.Round(nx * (gridW - 1)),
            (int)MathF.Round(ny * (sceneGridH - 1)),
            rgb,
            strength);
    }

    private void PlotBrailleLineModel(
        float ax,
        float ay,
        float bx,
        float by,
        uint rgb,
        byte strength,
        int steps)
    {
        int count = Math.Max(1, steps);
        for (int i = 0; i <= count; i++)
        {
            float t = (float)i / count;
            PlotBrailleModel(ax + ((bx - ax) * t), ay + ((by - ay) * t), rgb, strength);
        }
    }

    private void RasterizePortopusBraille(MascotSceneParams scene)
    {
        PlotBrailleModel(0.287f, 0.070f, GoldRgb, 220);
        PlotBrailleModel(-0.287f, 0.070f, GoldRgb, 220);
        PlotBrailleModel(0f, 0.314f, GoldRgb, 210);
        PlotBrailleModel(0f, -0.100f, GoldRgb, 200);
        float time = scene.Time;
        float bubbleSway = scene.ReducedMotion ? 0f : 0.025f * MathF.Sin(time * 1.4f);
        PlotBrailleModel(0.40f + bubbleSway, 0.14f, BubbleRgb, 190);
        PlotBrailleModel(-0.42f - bubbleSway, 0.04f, BubbleRgb, 180);
        PlotBrailleModel(0.32f, -0.04f + bubbleSway, BubbleRgb, 170);
        int drones = scene.State == MascotVisualState.Subagents
            ? Math.Clamp(scene.ActiveSubagents, 0, 8)
            : 0;
        for (int i = 0; i < drones; i++)
        {
            MascotScenes.PortopusTentacle(i, scene, out _, out _, out _, out _, out Vector3 dronePos);
            PlotBrailleModel(dronePos.X, dronePos.Y, GoldRgb, 255);
            PlotBrailleModel(dronePos.X + 0.014f, dronePos.Y, GoldRgb, 200);
            PlotBrailleModel(dronePos.X - 0.014f, dronePos.Y, GoldRgb, 200);
        }
    }

    private void RasterizeWhiskerBraille(MascotSceneParams scene, bool cat)
    {
        if (cat && scene.State == MascotVisualState.Sleep)
        {
            for (int side = -1; side <= 1; side += 2)
            {
                PlotBrailleLineModel(side * 0.058f, -0.125f, side * 0.205f, -0.107f, WhiskerRgb, 190, 7);
                PlotBrailleLineModel(side * 0.058f, -0.125f, side * 0.212f, -0.130f, WhiskerRgb, 190, 7);
                PlotBrailleLineModel(side * 0.058f, -0.125f, side * 0.196f, -0.153f, WhiskerRgb, 170, 7);
            }

            return;
        }

        if (!cat && scene.State == MascotVisualState.Abort)
        {
            for (int side = -1; side <= 1; side += 2)
            {
                float cx = side * 0.18f;
                for (int i = 0; i < 4; i++)
                {
                    float t = (i + 0.5f) / 4f;
                    float angle = side > 0
                        ? 0.45f + (t * 0.95f)
                        : 3.1415927f - 0.45f - (t * 0.95f);
                    float radius = 0.145f + ((i & 1) * 0.045f);
                    float wx = cx + (MathF.Cos(angle) * radius);
                    float wy = -0.315f + (MathF.Sin(angle) * radius * 0.90f);
                    PlotBrailleModelWorld(wx, wy, BubbleRgb, 190);
                }
            }

            return;
        }

        float lookX = cat ? scene.LookX * 0.026f : scene.LookX * 0.018f;
        float lookY = cat ? scene.LookY * 0.010f : scene.LookY * 0.008f;
        for (int side = -1; side <= 1; side += 2)
        {
            if (cat)
            {
                float sx = (side * 0.080f) + lookX;
                float sy = 0.065f + lookY;
                PlotBrailleLineModel(sx, sy, side * 0.280f, 0.098f + lookY, WhiskerRgb, 210, 10);
                PlotBrailleLineModel(sx, sy, side * 0.288f, 0.064f + lookY, WhiskerRgb, 210, 10);
                PlotBrailleLineModel(sx, sy, side * 0.270f, 0.030f + lookY, WhiskerRgb, 190, 10);
            }
            else
            {
                float sx = (side * 0.090f) + lookX;
                float sy = 0.071f + lookY;
                PlotBrailleLineModel(sx, sy, side * 0.305f, 0.120f + lookY, WhiskerRgb, 210, 10);
                PlotBrailleLineModel(sx, sy, side * 0.305f, 0.071f + lookY, WhiskerRgb, 210, 10);
                PlotBrailleLineModel(sx, sy, side * 0.305f, 0.028f + lookY, WhiskerRgb, 190, 10);
            }
        }
    }

    private void RasterizeHermitBraille(MascotSceneParams scene)
    {
        bool hidden = scene.State is MascotVisualState.Approval
            or MascotVisualState.Error
            or MascotVisualState.Abort;
        if (hidden)
        {
            uint eyeColor = scene.State == MascotVisualState.Approval ? AmberRgb : RedRgb;
            PlotBrailleModel(0.050f, -0.138f, eyeColor, 255);
            PlotBrailleModel(-0.050f, -0.138f, eyeColor, 255);
        }
        else
        {
            uint eyeColor = EyeColorForState(scene);
            PlotBrailleModel(0.060f, -0.120f, 0xFFFFFFu, 235);
            PlotBrailleModel(-0.060f, -0.120f, 0xFFFFFFu, 235);
            if (eyeColor != 0xFFFFFFu)
            {
                PlotBrailleModel(0.060f, -0.136f, eyeColor, 200);
                PlotBrailleModel(-0.060f, -0.136f, eyeColor, 200);
            }
        }

        PlotBrailleLineModel(-0.085f, 0.070f, -0.030f, 0.038f, ShellGlowRgb, 240, 5);
        PlotBrailleLineModel(-0.030f, 0.038f, -0.085f, 0.006f, ShellGlowRgb, 240, 5);
        PlotBrailleLineModel(0.000f, 0.006f, 0.075f, 0.006f, ShellGlowRgb, 240, 6);
    }

    private void RasterizeBeaconBraille(MascotSceneParams scene)
    {
        int gridW = _cols * 2;
        int sceneGridH = (_rows - WaterRows) * 4;
        if (gridW <= 1 || sceneGridH <= 1)
        {
            return;
        }

        bool hybrid = _pixelWidth <= 128;
        for (int gy = 0; gy < sceneGridH; gy++)
        {
            float my = _worldHalfHeight - (((float)gy / (sceneGridH - 1)) * _worldHalfHeight * 2f);
            for (int gx = 0; gx < gridW; gx++)
            {
                float mx = -MascotScenes.WorldHalfWidth
                    + (((float)gx / (gridW - 1)) * MascotScenes.WorldHalfWidth * 2f);
                float beam = BeaconBeamIntensity(new Vector3(mx, my, 0f), scene, out uint beamColor);
                if (beam > 0.06f)
                {
                    if (!hybrid || (((gx + gy) & 1) == 0))
                    {
                        PlotBrailleDot(
                            gx,
                            gy,
                            beamColor,
                            (byte)Math.Clamp((int)(beam * (hybrid ? 220f : 400f)), hybrid ? 40 : 60, 255));
                    }
                }
                else if (MascotVisualStateInfo.IsAlert(scene.State))
                {
                    float dx = mx;
                    float dy = my - 0.216f;
                    float distance = MathF.Sqrt((dx * dx) + (dy * dy));
                    float phase = scene.ReducedMotion ? 0f : scene.Time * 0.7f;
                    float ring1 = 0.12f + (phase % 0.27f);
                    if (MathF.Abs(distance - ring1) < 0.024f)
                    {
                        PlotBrailleDot(gx, gy, RedRgb, 180);
                    }
                }
            }
        }
    }

    private static float SegmentDistance2D(
        float px,
        float py,
        float ax,
        float ay,
        float bx,
        float by)
    {
        float vx = bx - ax;
        float vy = by - ay;
        float wx = px - ax;
        float wy = py - ay;
        float lengthSquared = (vx * vx) + (vy * vy);
        float t = lengthSquared <= 1e-6f
            ? 0f
            : Math.Clamp(((wx * vx) + (wy * vy)) / lengthSquared, 0f, 1f);
        float dx = wx - (vx * t);
        float dy = wy - (vy * t);
        return MathF.Sqrt((dx * dx) + (dy * dy));
    }
}
