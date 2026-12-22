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

    private const uint CrestRgb = 0x5AC8F0;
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

    private int _cols = DefaultCols;
    private int _rows = DefaultRows;
    private int _pixelWidth;
    private int _pixelHeight;
    private int _scenePixelHeight;
    private float _worldPerPixelX;
    private float _worldPerPixelY;
    private float _worldHalfHeight;
    private float _frameScale = 1f;
    private float _frameTranslateY;
    private MascotColorMode _colorMode;
    private MascotFrameInfo _frameInfo = MascotFrameInfo.Empty;
    private ulong _lastHash;
    private bool _hasRendered;

    public MascotSdfRenderer(int cols, int rows, MascotColorMode colorMode)
    {
        _colorMode = colorMode;
        Resize(cols, rows);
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
        _scenePixelHeight = (_rows - WaterRows) * 2;
        _worldPerPixelX = (MascotScenes.WorldHalfWidth * 2f) / _pixelWidth;
        _worldPerPixelY = _worldPerPixelX * 2f;
        _worldHalfHeight = _scenePixelHeight * _worldPerPixelY * 0.5f;
        _hasRendered = false;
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
                    color = TraceScene(rayOrigin, scene, rimRgb, px, py, out hit);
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
                Vector3 model = MascotScenes.ToModel(world, scene);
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

        bool water = custom ? scene.CustomModel!.Water : true;
        if (water)
        {
            RenderWater(pixelW, pixelH, sceneH, scene, _pixels, MaxPixelWidth);
        }

        bool particlesEnabled = custom ? scene.CustomModel!.Particles : true;
        if (particlesEnabled && !input.ReducedMotion)
        {
            particles.SyncMicroTags(input.State, MascotMicroTags.CachePercent(input.CacheHitRatio));
            DrawParticles(pixelW, pixelH, particles.Particles, rimRgb, input.ArtStyle);
        }

        MascotStyleKit.ApplyEdgeFade(_pixels.AsSpan(), _hitMask.AsSpan(), pixelW, pixelH, MaxPixelWidth, 6f);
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
        };
        MascotStyleKernel.ApplySilhouette(
            scene.ArtStyle,
            _pixels.AsSpan(),
            _hitMask.AsSpan(),
            pixelW,
            pixelH,
            MaxPixelWidth,
            silhouetteInput);

        _frameInfo = MascotFrameAnalyzerCore.Analyze(_hitMask.AsSpan(), pixelW, pixelH, MaxPixelWidth, sceneH);

        RasterizeBraille(scene, water);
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
        MascotSceneParams scene,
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
            float distance = MascotScenes.Map(p, scene, out int found);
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
        Vector3 normal = NormalAtScene(position, scene);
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

    private static Vector3 NormalAtScene(Vector3 p, MascotSceneParams scene)
    {
        const float e = 0.0025f;
        float dx = MascotScenes.Map(new Vector3(p.X + e, p.Y, p.Z), scene, out _)
            - MascotScenes.Map(new Vector3(p.X - e, p.Y, p.Z), scene, out _);
        float dy = MascotScenes.Map(new Vector3(p.X, p.Y + e, p.Z), scene, out _)
            - MascotScenes.Map(new Vector3(p.X, p.Y - e, p.Z), scene, out _);
        float dz = MascotScenes.Map(new Vector3(p.X, p.Y, p.Z + e), scene, out _)
            - MascotScenes.Map(new Vector3(p.X, p.Y, p.Z - e), scene, out _);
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
        int stride)
    {
        float time = scene.ReducedMotion ? 0f : scene.Time;
        int waterRows = pixelH - sceneH;
        if (waterRows <= 0)
        {
            return;
        }

        for (int py = sceneH; py < pixelH; py++)
        {
            int depth = py - sceneH;
            float depthT = waterRows <= 1 ? 0f : (float)depth / (waterRows - 1);
            for (int px = 0; px < pixelW; px++)
            {
                uint water = 0;
                int mirrorSpan = Math.Max(1, sceneH);
                int mirrorRow = sceneH - 1 - (((depth * 2) + (px & 1)) % mirrorSpan);
                mirrorRow = Math.Clamp(mirrorRow, 0, sceneH - 1);
                float waveShift = MathF.Sin((px * 0.42f) + (time * 3.5f) + (depth * 0.9f));
                int sampleX = px + (int)MathF.Round(waveShift * (1.6f + (depth * 0.5f)));
                sampleX = Math.Clamp(sampleX, 0, pixelW - 1);
                uint reflection = pixels[(mirrorRow * stride) + sampleX];
                if ((reflection >> 24) > 24)
                {
                    float reflectionAlpha = (0.30f - (depthT * 0.12f)) * (0.65f + (waveShift * 0.35f));
                    if (reflectionAlpha > 0f)
                    {
                        water = MascotColorMath.BlendRgb(
                            water,
                            reflection & 0x00FF_FFFFu,
                            Math.Clamp(reflectionAlpha, 0f, 0.55f));
                    }
                }

                float bayer = 0f;
                if (scene.ArtStyle != MascotArtStyle.HarborCel)
                {
                    float strength = scene.ArtStyle == MascotArtStyle.HarborMix ? 0.08f : 0.12f;
                    bayer = MascotStyleKit.BayerOffset(px, py) * strength;
                }

                float ray = MathF.Sin((px * 0.23f) + (depth * 1.4f) + (time * 2.1f)) + bayer;
                if (ray > 0.72f)
                {
                    float rayStrength = ((ray - 0.72f) / 0.28f) * (0.28f - (depthT * 0.16f));
                    if (rayStrength > 0.01f)
                    {
                        water = MascotColorMath.BlendRgb(water, CrestRgb, rayStrength);
                    }
                }

                float crestWave = MathF.Sin((px * 0.31f) - (time * 5.0f) + (depth * 1.25f)) + bayer;
                if (crestWave > 0.80f)
                {
                    float crest = ((crestWave - 0.80f) / 0.20f) * (0.52f - (depthT * 0.28f));
                    if (crest > 0.01f)
                    {
                        water = MascotColorMath.BlendRgb(water, CrestRgb, crest);
                    }
                }

                pixels[(py * stride) + px] = water;
            }
        }
    }

    private void DrawParticles(
        int pixelW,
        int pixelH,
        ReadOnlySpan<MascotParticle> particles,
        uint rimRgb,
        MascotArtStyle style)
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
                {
                    uint tagRgb = MascotStyleKernel.MicroTagColor(style, MascotMicroTags.BaseColor(particle.Kind));
                    MascotMicroTags.DrawPixels(
                        _pixels.AsSpan(),
                        pixelW,
                        pixelH,
                        MaxPixelWidth,
                        cx,
                        cy,
                        particle.Kind,
                        particle.TagValue,
                        tagRgb,
                        MascotStyleKernel.MicroTagAlpha(style));
                    break;
                }
                default:
                    DrawDotPx(pixelW, pixelH, cx, cy, 1.1f, OrbiterRgb, 0.95f);
                    break;
            }

            PlotParticleBraille(particle, rimRgb, style);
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

        if (state == MascotVisualState.Error || state == MascotVisualState.ToolBash)
        {
            return EyeKind.Squeeze;
        }

        if (state == MascotVisualState.Abort)
        {
            return EyeKind.Cross;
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
                if (scene.IdleMicroScene == 0)
                {
                    float local = scene.Time % 18f;
                    if ((local > 3.0f && local < 3.14f) || (local > 3.30f && local < 3.44f))
                    {
                        return EyeKind.Closed;
                    }
                }
                else if (scene.IdleMicroScene == 3)
                {
                    float local = scene.Time % 80f;
                    if (local > 60f && local < 63f)
                    {
                        return EyeKind.Closed;
                    }
                }
            }

            return EyeKind.Happy;
        }

        return EyeKind.Normal;
    }

    private static bool EyeShape(EyeKind kind, float dx, float dy, float rx, float ry, int side)
    {
        switch (kind)
        {
            case EyeKind.Normal:
                return ((dx * dx) / (rx * rx)) + ((dy * dy) / (ry * ry)) <= 1f;
            case EyeKind.Happy:
            {
                float nx = Math.Clamp(dx / rx, -1f, 1f);
                float lineY = (0.50f * ry) - (0.80f * ry * MathF.Abs(nx));
                return MathF.Abs(dx) <= rx && MathF.Abs(dy - lineY) < (0.24f * ry);
            }
            case EyeKind.Round:
            {
                float r = MathF.Sqrt(((dx * dx) / (rx * rx)) + ((dy * dy) / (ry * ry)));
                return MathF.Abs(r - 0.80f) < 0.27f;
            }
            case EyeKind.Squeeze:
            {
                float s = side < 0 ? 1f : -1f;
                float d1 = SegmentDistance2D(dx, dy, -0.55f * rx * s, -0.58f * ry, 0.45f * rx * s, 0f);
                float d2 = SegmentDistance2D(dx, dy, -0.55f * rx * s, 0.58f * ry, 0.45f * rx * s, 0f);
                return MathF.Min(d1, d2) < 0.20f * ry;
            }
            case EyeKind.Closed:
                return MathF.Abs(dx) <= rx && MathF.Abs(dy) < (0.17f * ry);
            default:
            {
                if (MathF.Abs(dx) > rx || MathF.Abs(dy) > ry)
                {
                    return false;
                }

                float slope = ry / rx;
                return MathF.Abs(dy - (dx * slope * 0.85f)) < (0.17f * ry)
                    || MathF.Abs(dy + (dx * slope * 0.85f)) < (0.17f * ry);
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
        MascotVisualState.Approval or MascotVisualState.Compacting or MascotVisualState.ToolBash => AmberRgb,
        MascotVisualState.Success or MascotVisualState.Restored => EmeraldRgb,
        MascotVisualState.CacheJackpot => GoldRgb,
        MascotVisualState.Idle
            or MascotVisualState.Thinking
            or MascotVisualState.Working
            or MascotVisualState.Subagents
            or MascotVisualState.Boop
            or MascotVisualState.UserTyping
            or MascotVisualState.Streaming
            or MascotVisualState.ToolRead
            or MascotVisualState.ToolEdit => CyanRgb,
        _ => CyanRgb,
    };

    private static uint OverlaySeal(uint color, bool hit, Vector3 world, Vector3 model, MascotSceneParams scene)
    {
        float lookX = scene.LookX * 0.026f;
        float lookY = scene.LookY * 0.012f;

        for (int side = -1; side <= 1; side += 2)
        {
            float startX = side * 0.085f;
            float startY = 0.088f + (lookY * 0.4f);
            float endX = side * 0.255f;
            if (SegmentDistance2D(model.X, model.Y, startX, startY, endX, 0.122f + (lookY * 0.4f)) < 0.005f
                || SegmentDistance2D(model.X, model.Y, startX, startY, endX, 0.090f + (lookY * 0.4f)) < 0.005f
                || SegmentDistance2D(model.X, model.Y, startX, startY, endX, 0.056f + (lookY * 0.4f)) < 0.005f)
            {
                color = MascotColorMath.BlendRgb(color, WhiskerRgb, 0.92f);
            }
        }

        if (!hit)
        {
            return OverlaySealStamp(color, world, scene);
        }

        EyeKind kind = EyeKindForState(scene);
        uint ink = (scene.State is MascotVisualState.Error
            or MascotVisualState.Reconnecting
            or MascotVisualState.HighContext
            or MascotVisualState.Abort)
            ? RedRgb
            : scene.State == MascotVisualState.Approval ? AmberRgb : EyeRgb;
        for (int side = -1; side <= 1; side += 2)
        {
            float centerX = (side * 0.075f) + lookX;
            float centerY = 0.162f + lookY;
            float dx = model.X - centerX;
            float dy = model.Y - centerY;
            if (EyeShape(kind, dx, dy, 0.037f, 0.041f, side))
            {
                color = MascotColorMath.Opaque(kind is EyeKind.Normal or EyeKind.Round ? EyeRgb : ink);
                if (kind is EyeKind.Normal or EyeKind.Round)
                {
                    float gx = dx + 0.011f;
                    float gy = dy - 0.015f;
                    if ((gx * gx) + (gy * gy) < 0.00016f)
                    {
                        color = MascotColorMath.Opaque(scene.State == MascotVisualState.Approval ? AmberRgb : 0xFFFFFFu);
                    }
                }
            }
        }

        float noseX = model.X - (lookX * 0.25f);
        float noseY = model.Y - 0.095f;
        if (((noseX * noseX) / (0.026f * 0.026f)) + ((noseY * noseY) / (0.016f * 0.016f)) <= 1f)
        {
            color = MascotColorMath.Opaque(NoseRgb);
        }

        if (SegmentDistance2D(model.X, model.Y, 0f, 0.074f, 0.032f, 0.060f) < 0.004f
            || SegmentDistance2D(model.X, model.Y, 0f, 0.074f, -0.032f, 0.060f) < 0.004f)
        {
            color = MascotColorMath.BlendRgb(color, NoseRgb, 0.85f);
        }

        return OverlaySealStamp(color, world, scene);
    }

    private static uint OverlaySealStamp(uint color, Vector3 world, MascotSceneParams scene)
    {
        if (scene.State != MascotVisualState.Approval)
        {
            return color;
        }

        float stampX = world.X;
        float stampY = world.Y + (scene.ReducedMotion ? 0f : MathF.Sin(scene.Time * 2f) * 0.008f);
        float dx = stampX - 0.46f;
        float dy = stampY - 0.03f;
        float radius = MathF.Sqrt((dx * dx) + (dy * dy));
        float pulse = scene.ReducedMotion ? 1f : 0.75f + (0.25f * MathF.Sin(scene.Time * 4f));
        if (MathF.Abs(radius - 0.080f) < 0.010f || MathF.Abs(radius - 0.064f) < 0.008f)
        {
            color = MascotColorMath.BlendRgb(color, AmberRgb, 0.92f * pulse);
        }
        else if (radius < 0.064f)
        {
            float check1 = SegmentDistance2D(dx, dy, -0.030f, -0.004f, -0.005f, -0.028f);
            float check2 = SegmentDistance2D(dx, dy, -0.005f, -0.028f, 0.036f, 0.028f);
            if (MathF.Min(check1, check2) < 0.010f)
            {
                color = MascotColorMath.BlendRgb(color, 0xFFFFFFu, 0.95f);
            }
        }
        else if (radius < 0.098f)
        {
            color = MascotColorMath.BlendRgb(color, AmberRgb, 0.16f * pulse);
        }

        return color;
    }

    private static uint OverlayPortopus(uint color, bool hit, Vector3 model, MascotSceneParams scene)
    {
        if (!hit)
        {
            return color;
        }

        float lookX = scene.LookX * 0.020f;
        float lookY = scene.LookY * 0.010f;
        uint eyeColor = EyeColorForState(scene);
        EyeKind kind = EyeKindForState(scene);
        for (int side = -1; side <= 1; side += 2)
        {
            float centerX = (side * 0.068f) + lookX;
            float centerY = 0.105f + lookY;
            float dx = model.X - centerX;
            float dy = model.Y - centerY;
            if (EyeShape(kind, dx, dy, 0.041f, 0.044f, side))
            {
                color = MascotColorMath.Opaque(eyeColor);
                if ((kind is EyeKind.Normal or EyeKind.Round) && (dx * dx) + (dy * dy) < 0.00015f)
                {
                    color = MascotColorMath.Opaque(0xFFFFFFu);
                }
            }
        }

        if (SegmentDistance2D(model.X, model.Y, -0.15f, 0.245f, -0.055f, 0.305f) < 0.012f)
        {
            color = MascotColorMath.Opaque(0xDCEBFF);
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
        float originY = 0.250f;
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
        if (along < 0.06f || along > 1.90f)
        {
            return 0f;
        }

        float perp = MathF.Abs((dx * dirY) - (dy * dirX));
        float width = 0.035f + (along * 0.20f);
        float lateral = 1f - (perp / width);
        if (lateral <= 0f)
        {
            return 0f;
        }

        lateral = lateral * lateral * (3f - (2f * lateral));
        float radial = 1f - (along / 1.90f);
        float strength = radial * radial * lateral * (alert ? 0.62f : 0.42f);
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
        float originY = 0.250f;
        bool cacheFlash = scene.State == MascotVisualState.CacheJackpot
            || scene.CacheHitRatio > MascotPalette.CacheBoostThreshold;
        if (cacheFlash)
        {
            float pulse = scene.ReducedMotion ? 0.8f : 0.62f + (0.38f * MathF.Sin(time * 8f));
            float dx = model.X;
            float dy = model.Y - originY;
            float distance = MathF.Sqrt((dx * dx) + (dy * dy));
            if (distance < 0.20f)
            {
                float halo = (1f - (distance / 0.20f)) * 0.55f * pulse;
                color = MascotColorMath.BlendRgb(color, GoldRgb, halo);
            }

            for (int i = 0; i < 4; i++)
            {
                float angle = (i * 1.5707964f) + 0.7853982f;
                float inner = 0.09f;
                float outer = 0.16f + (0.04f * pulse);
                float sx = MathF.Cos(angle) * inner;
                float sy = originY + (MathF.Sin(angle) * inner);
                float ex = MathF.Cos(angle) * outer;
                float ey = originY + (MathF.Sin(angle) * outer);
                if (SegmentDistance2D(model.X, model.Y, sx, sy, ex, ey) < 0.012f)
                {
                    color = MascotColorMath.BlendRgb(color, 0xFFF1B8u, 0.85f * pulse);
                }
            }
        }

        if (MascotVisualStateInfo.IsAlert(scene.State))
        {
            float phase = scene.ReducedMotion ? 0f : time * 0.7f;
            float ring1 = 0.14f + (phase % 0.45f);
            float ring2 = 0.14f + ((phase + 0.225f) % 0.45f);
            float dx = model.X;
            float dy = model.Y - originY;
            float ringDistance = MathF.Sqrt((dx * dx) + (dy * dy));
            if (MathF.Abs(ringDistance - ring1) < 0.020f || MathF.Abs(ringDistance - ring2) < 0.020f)
            {
                color = MascotColorMath.BlendRgb(color, RedRgb, 0.78f);
            }
        }

        if (!hit)
        {
            return color;
        }

        EyeKind kind = EyeKindForState(scene);
        uint windowColor = EyeColorForState(scene);
        for (int side = -1; side <= 1; side += 2)
        {
            float centerX = side * 0.045f;
            float centerY = 0.128f;
            float dx = model.X - centerX;
            float dy = model.Y - centerY;
            float r2 = ((dx * dx) / (0.026f * 0.026f)) + ((dy * dy) / (0.021f * 0.021f));
            if (r2 > 1f)
            {
                continue;
            }

            if (kind == EyeKind.Closed)
            {
                if (MathF.Abs(dy) < 0.006f && MathF.Abs(dx) < 0.020f)
                {
                    color = MascotColorMath.Opaque(0x334155u);
                }
            }
            else
            {
                color = MascotColorMath.Opaque(windowColor);
                if (MathF.Abs(dx) < 0.004f || MathF.Abs(dy) < 0.004f)
                {
                    color = MascotColorMath.Opaque(0x0A0E16u);
                }
                else if ((dx + 0.008f) * (dx + 0.008f) + ((dy - 0.008f) * (dy - 0.008f)) < 0.00005f)
                {
                    color = MascotColorMath.Opaque(0xFFFFFFu);
                }
            }
        }

        float glintX = model.X + 0.030f;
        float glintY = model.Y - 0.275f;
        if ((glintX * glintX) + (glintY * glintY) < 0.00022f)
        {
            color = MascotColorMath.Opaque(0xFFFFFFu);
        }

        return color;
    }

    private static uint OverlayBosunCat(uint color, bool hit, Vector3 model, MascotSceneParams scene)
    {
        float lookX = scene.LookX * 0.020f;
        float lookY = scene.LookY * 0.008f;
        for (int side = -1; side <= 1; side += 2)
        {
            float startX = side * 0.075f;
            float startY = 0.070f + (lookY * 0.5f);
            if (SegmentDistance2D(model.X, model.Y, startX, startY, side * 0.275f, 0.104f + (lookY * 0.5f)) < 0.0045f
                || SegmentDistance2D(model.X, model.Y, startX, startY, side * 0.285f, 0.064f + (lookY * 0.5f)) < 0.0045f
                || SegmentDistance2D(model.X, model.Y, startX, startY, side * 0.265f, 0.030f + (lookY * 0.5f)) < 0.0045f)
            {
                color = MascotColorMath.BlendRgb(color, WhiskerRgb, 0.9f);
            }
        }

        if (!hit)
        {
            return color;
        }

        bool goggles = scene.State is MascotVisualState.Streaming or MascotVisualState.ToolBash;
        if (goggles)
        {
            for (int side = -1; side <= 1; side += 2)
            {
                float centerX = side * 0.062f;
                float centerY = 0.128f;
                float dx = model.X - centerX;
                float dy = model.Y - centerY;
                float r2 = ((dx * dx) / (0.062f * 0.062f)) + ((dy * dy) / (0.045f * 0.045f));
                if (r2 <= 1f)
                {
                    color = MascotColorMath.Opaque(VisorRgb);
                    float r = MathF.Sqrt(r2);
                    if (r > 0.80f)
                    {
                        color = MascotColorMath.Opaque(0x2DD4BFu);
                    }
                    else if (SegmentDistance2D(dx, dy, -0.022f, 0.016f, 0.015f, -0.012f) < 0.007f)
                    {
                        color = MascotColorMath.Opaque(VisorGlintRgb);
                    }
                }
            }

            if (MathF.Abs(model.X) < 0.024f && MathF.Abs(model.Y - 0.128f) < 0.012f)
            {
                color = MascotColorMath.Opaque(VisorRgb);
            }

            if (MathF.Abs(model.Y - 0.138f) < 0.010f && MathF.Abs(model.X) > 0.105f && MathF.Abs(model.X) < 0.19f)
            {
                color = MascotColorMath.Opaque(VisorRgb);
            }

            return color;
        }

        EyeKind kind = EyeKindForState(scene);
        uint eyeColor = scene.State switch
        {
            MascotVisualState.Sleep => PackMascotColor(MascotPalette.Muted),
            MascotVisualState.Error
                or MascotVisualState.Reconnecting
                or MascotVisualState.HighContext
                or MascotVisualState.Undo
                or MascotVisualState.Abort => RedRgb,
            MascotVisualState.Approval or MascotVisualState.Compacting => AmberRgb,
            MascotVisualState.Success or MascotVisualState.Restored => EmeraldRgb,
            MascotVisualState.CacheJackpot => GoldRgb,
            MascotVisualState.Idle
                or MascotVisualState.Thinking
                or MascotVisualState.Working
                or MascotVisualState.Subagents
                or MascotVisualState.ToolRead
                or MascotVisualState.ToolEdit
                or MascotVisualState.ToolBash
                or MascotVisualState.UserTyping
                or MascotVisualState.Streaming
                or MascotVisualState.Boop => CatEyeRgb,
            _ => CatEyeRgb,
        };

        for (int side = -1; side <= 1; side += 2)
        {
            float centerX = (side * 0.065f) + lookX;
            float centerY = 0.132f + lookY;
            float dx = model.X - centerX;
            float dy = model.Y - centerY;
            if (EyeShape(kind, dx, dy, 0.036f, 0.040f, side))
            {
                color = MascotColorMath.Opaque(eyeColor);
                if (kind == EyeKind.Normal)
                {
                    float slitX = dx / 0.009f;
                    float slitY = dy / 0.026f;
                    if ((slitX * slitX) + (slitY * slitY) <= 1f)
                    {
                        color = MascotColorMath.Opaque(EyeRgb);
                    }
                    else if ((dx + 0.009f) * (dx + 0.009f) + ((dy - 0.010f) * (dy - 0.010f)) < 0.00008f)
                    {
                        color = MascotColorMath.Opaque(0xFFFFFFu);
                    }
                }
            }
        }

        float noseX = model.X;
        float noseY = model.Y - (0.072f + (lookY * 0.25f));
        if (((noseX * noseX) / (0.022f * 0.022f)) + ((noseY * noseY) / (0.015f * 0.015f)) <= 1f)
        {
            color = MascotColorMath.Opaque(PinkNoseRgb);
        }

        if (SegmentDistance2D(model.X, model.Y, 0f, 0.058f + (lookY * 0.25f), 0.034f, 0.044f + (lookY * 0.25f)) < 0.004f
            || SegmentDistance2D(model.X, model.Y, 0f, 0.058f + (lookY * 0.25f), -0.034f, 0.044f + (lookY * 0.25f)) < 0.004f)
        {
            color = MascotColorMath.BlendRgb(color, NoseRgb, 0.85f);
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

        if (hit)
        {
            float dChevron1 = SegmentDistance2D(model.X, model.Y, -0.095f, 0.120f, -0.035f, 0.065f);
            float dChevron2 = SegmentDistance2D(model.X, model.Y, -0.035f, 0.065f, -0.095f, 0.010f);
            float dUnder = SegmentDistance2D(model.X, model.Y, -0.015f, 0.010f, 0.080f, 0.010f);
            float glow = MathF.Min(MathF.Min(dChevron1, dChevron2), dUnder);
            if (glow < 0.018f)
            {
                color = MascotColorMath.BlendRgb(color, ShellGlowRgb, 0.28f * pulse);
            }

            if (glow < 0.007f)
            {
                color = MascotColorMath.Opaque(0xFFA53Au);
            }
        }

        if (hidden)
        {
            uint eyeInk = EyeColorForState(scene);
            for (int side = -1; side <= 1; side += 2)
            {
                float centerX = side * 0.075f;
                float centerY = 0.145f;
                float dx = model.X - centerX;
                float dy = model.Y - centerY;
                float distance = MathF.Sqrt((dx * dx) + (dy * dy));
                if (distance < 0.052f)
                {
                    float halo = (1f - (distance / 0.052f)) * 0.35f * pulse;
                    color = MascotColorMath.BlendRgb(color, eyeInk, halo);
                }

                if (hit && distance < 0.028f)
                {
                    color = MascotColorMath.Opaque(eyeInk);
                    if (distance < 0.011f)
                    {
                        color = MascotColorMath.Opaque(0xFFFFFFu);
                    }
                }
            }

            return color;
        }

        if (!hit)
        {
            return color;
        }

        EyeKind kind = EyeKindForState(scene);
        uint eyeColor = EyeColorForState(scene);
        for (int side = -1; side <= 1; side += 2)
        {
            float centerX = side * 0.105f;
            float centerY = 0.265f;
            float dx = model.X - centerX;
            float dy = model.Y - centerY;
            if (EyeShape(kind, dx, dy, 0.026f, 0.026f, side))
            {
                color = MascotColorMath.Opaque(kind == EyeKind.Cross ? RedRgb : eyeColor);
                if (kind == EyeKind.Normal && ((dx - 0.006f) * (dx - 0.006f) + ((dy - 0.008f) * (dy - 0.008f))) < 0.00006f)
                {
                    color = MascotColorMath.Opaque(EyeRgb);
                }
                else if ((dx + 0.007f) * (dx + 0.007f) + ((dy - 0.008f) * (dy - 0.008f)) < 0.00004f)
                {
                    color = MascotColorMath.Opaque(0xFFFFFFu);
                }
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

        float centerX = scene.LookX * 0.018f;
        float baseY = input.Candidate switch
        {
            MascotCandidateId.Portopus => 0.105f,
            MascotCandidateId.BeaconBuoy => 0.128f,
            MascotCandidateId.BosunCat => 0.132f,
            MascotCandidateId.HermitShell => 0.265f,
            MascotCandidateId.HarborSeal => 0.162f,
            _ => 0.162f,
        };
        float slide = Math.Clamp(input.GlassesSlide, 0f, 1f);
        float centerY = baseY + ((1f - slide) * 0.45f);
        float halfWidth = 0.075f;
        float halfHeight = 0.045f;
        for (int side = -1; side <= 1; side += 2)
        {
            float lensCenterX = centerX + (side * 0.080f);
            float dx = model.X - lensCenterX;
            float dy = model.Y - centerY;
            if (MathF.Abs(dx) <= halfWidth && MathF.Abs(dy) <= halfHeight)
            {
                color = MascotColorMath.Opaque(GlassesRgb);
                if (side < 0 && MathF.Abs((dx * 0.7f) - dy) < 0.010f && MathF.Abs(dx) < 0.045f)
                {
                    color = MascotColorMath.Opaque(GlassesGlintRgb);
                }
            }
        }

        if (MathF.Abs(model.X - centerX) <= 0.020f && MathF.Abs(model.Y - centerY) <= 0.013f)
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
                if (scene.IdleMicroScene == 2)
                {
                    color = DrawSparkle(color, world, 0.34f, 0.22f, 0.036f, CyanRgb, 0.8f);
                    color = DrawSparkle(color, world, -0.38f, 0.16f, 0.026f, WhiteRgb, 0.65f);
                }
                else if (scene.IdleMicroScene == 3)
                {
                    color = DrawSparkle(color, world, 0.40f, 0.24f, 0.030f, WhiteRgb, 0.55f);
                }

                break;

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
                for (int i = 0; i < 3; i++)
                {
                    float angle = (i * 2.094f) + (scene.ReducedMotion ? 0f : time * 1.1f);
                    float cx = MathF.Cos(angle) * 0.36f;
                    float cy = 0.04f + (MathF.Sin(angle) * 0.19f);
                    float dx = world.X - cx;
                    float dy = world.Y - cy;
                    if ((dx * dx) + (dy * dy) < 0.0016f)
                    {
                        color = MascotColorMath.BlendRgb(color, OrbiterRgb, 0.95f);
                    }
                }

                break;

            case MascotVisualState.Reconnecting:
            {
                float phase = scene.ReducedMotion ? 0f : time * 0.7f;
                float ring1 = 0.14f + (phase % 0.45f);
                float ring2 = 0.14f + ((phase + 0.225f) % 0.45f);
                float distance = MathF.Sqrt((world.X * world.X) + (world.Y * world.Y));
                if (MathF.Abs(distance - ring1) < 0.020f || MathF.Abs(distance - ring2) < 0.020f)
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

                color = DrawSparkle(color, world, -0.40f, 0.22f, 0.034f, EmeraldRgb, 0.72f);
                color = DrawSparkle(color, world, 0.50f, 0.04f, 0.026f, EmeraldRgb, 0.72f);
                break;
            }

            case MascotVisualState.Sleep:
                color = DrawZ(color, world, 0.24f, 0.21f, 0.050f, 0.78f);
                color = DrawZ(color, world, 0.34f, 0.28f, 0.066f, 0.86f);
                color = DrawZ(color, world, 0.47f, 0.35f, 0.086f, 0.94f);
                break;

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

                color = DrawSparkle(color, world, 0.42f, 0.30f, 0.050f, CyanRgb, 0.9f);
                color = DrawSparkle(color, world, -0.42f, 0.30f, 0.045f, WhiteRgb, 0.85f);
                color = DrawSparkle(color, world, 0.48f, -0.18f, 0.035f, CyanRgb, 0.8f);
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
                color = DrawSparkle(color, world, -0.36f, 0.08f, 0.038f, VisorGlintRgb, 0.88f * pulse);
                color = DrawSparkle(color, world, 0.36f, 0.14f, 0.034f, VisorGlintRgb, 0.86f * pulse);
                color = DrawSparkle(color, world, 0.30f, -0.10f, 0.028f, CyanRgb, 0.80f * pulse);
                color = DrawSparkle(color, world, -0.30f, -0.10f, 0.026f, VisorGlintRgb, 0.76f * pulse);
                break;
            }

            case MascotVisualState.ToolBash:
            {
                float pulse = scene.ReducedMotion ? 1f : 0.72f + (0.28f * MathF.Sin(time * 7f));
                color = DrawSparkle(color, world, 0.36f, 0.20f, 0.038f, SparkRgb, 0.9f * pulse);
                color = DrawSparkle(color, world, -0.34f, -0.04f, 0.034f, OrangeRgb, 0.86f * pulse);
                color = DrawSparkle(color, world, 0.34f, -0.12f, 0.030f, SparkRgb, 0.82f * pulse);
                if (SegmentDistance2D(world.X, world.Y, 0.35f, 0.30f, 0.42f, 0.24f) < 0.010f
                    || SegmentDistance2D(world.X, world.Y, 0.42f, 0.24f, 0.35f, 0.18f) < 0.010f)
                {
                    color = MascotColorMath.BlendRgb(color, OrangeRgb, 0.85f);
                }

                break;
            }

            case MascotVisualState.CacheJackpot:
            {
                float pulse = scene.ReducedMotion ? 1f : 0.72f + (0.28f * MathF.Sin(time * 7f));
                color = DrawSparkle(color, world, -0.42f, 0.22f, 0.045f, GoldRgb, 0.92f * pulse);
                color = DrawSparkle(color, world, 0.42f, 0.26f, 0.052f, GoldRgb, 0.92f * pulse);
                color = DrawSparkle(color, world, -0.34f, -0.08f, 0.032f, GoldRgb, 0.84f * pulse);
                color = DrawSparkle(color, world, 0.46f, -0.10f, 0.036f, GoldRgb, 0.86f * pulse);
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

                float dx = model.X - 0.195f;
                float dy = model.Y - 0.225f;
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

    private static uint DrawSparkle(uint color, Vector3 world, float cx, float cy, float radius, uint rgb, float alpha)
    {
        float dx = MathF.Abs(world.X - cx);
        float dy = MathF.Abs(world.Y - cy);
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

    private void RasterizeBraille(MascotSceneParams scene, bool water)
    {
        if (water)
        {
            RasterizeWaterBraille(scene);
        }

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
                int originX = bx - (tagW / 2);
                int originY = by - (tagH / 2);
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

    private void RasterizeWaterBraille(MascotSceneParams scene)
    {
        int gridW = _cols * 2;
        int sceneGridH = (_rows - WaterRows) * 4;
        int gridH = _rows * 4;
        if (gridW <= 1 || gridH <= sceneGridH)
        {
            return;
        }

        float time = scene.ReducedMotion ? 0f : scene.Time;
        int waterGridRows = gridH - sceneGridH;
        for (int gy = sceneGridH; gy < gridH; gy++)
        {
            int depth = gy - sceneGridH;
            float depthT = waterGridRows <= 1 ? 0f : (float)depth / (waterGridRows - 1);
            for (int gx = 0; gx < gridW; gx++)
            {
                float crestWave = MathF.Sin((gx * 0.31f) - (time * 5.0f) + (depth * 1.0f));
                float ray = MathF.Sin((gx * 0.23f) + (depth * 1.4f) + (time * 2.1f));
                if (crestWave > 0.86f)
                {
                    PlotBrailleDot(gx, gy, CrestRgb, (byte)(120 + (int)((crestWave - 0.86f) * 350f * (1f - (depthT * 0.5f)))));
                }
                else if (ray > 0.93f && depthT < 0.55f)
                {
                    PlotBrailleDot(gx, gy, CrestRgb, 100);
                }
            }
        }
    }

    private void RasterizePortopusBraille(MascotSceneParams scene)
    {
        PlotBrailleModel(0.141f, 0.241f, GoldRgb, 220);
        PlotBrailleModel(-0.141f, 0.241f, GoldRgb, 220);
        PlotBrailleModel(0.141f, -0.041f, GoldRgb, 200);
        PlotBrailleModel(-0.141f, -0.041f, GoldRgb, 200);
        PlotBrailleModel(0.40f, 0.14f, BubbleRgb, 190);
        PlotBrailleModel(-0.42f, 0.04f, BubbleRgb, 180);
        PlotBrailleModel(0.32f, -0.20f, BubbleRgb, 170);
        int litTips = Math.Clamp(scene.ActiveSubagents, 0, 8);
        float time = scene.Time;
        for (int i = 0; i < litTips; i++)
        {
            float baseX = -0.19f + (i * 0.0542857f);
            float phase = (i * 0.78f) + (time * (1.5f + ((i % 3) * 0.18f)));
            float tipX = (baseX * 1.55f) + (MathF.Sin(phase + 1.15f) * 0.075f);
            float tipY = -0.305f + (MathF.Cos(phase + 1.15f) * 0.035f);
            PlotBrailleModel(tipX, tipY, OrbiterRgb, 255);
        }
    }

    private void RasterizeWhiskerBraille(MascotSceneParams scene, bool cat)
    {
        float lookX = scene.LookX * 0.020f;
        float lookY = scene.LookY * 0.010f;
        for (int side = -1; side <= 1; side += 2)
        {
            if (cat)
            {
                float sx = (side * 0.075f) + lookX;
                float sy = 0.070f + lookY;
                PlotBrailleLineModel(sx, sy, side * 0.275f, 0.104f + lookY, WhiskerRgb, 220, 10);
                PlotBrailleLineModel(sx, sy, side * 0.285f, 0.064f + lookY, WhiskerRgb, 220, 10);
                PlotBrailleLineModel(sx, sy, side * 0.265f, 0.030f + lookY, WhiskerRgb, 200, 10);
            }
            else
            {
                float sx = (side * 0.085f) + lookX;
                float sy = 0.088f + lookY;
                PlotBrailleLineModel(sx, sy, side * 0.255f, 0.122f + lookY, WhiskerRgb, 220, 9);
                PlotBrailleLineModel(sx, sy, side * 0.255f, 0.090f + lookY, WhiskerRgb, 220, 9);
                PlotBrailleLineModel(sx, sy, side * 0.255f, 0.056f + lookY, WhiskerRgb, 200, 9);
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
            PlotBrailleModel(0.075f, 0.145f, eyeColor, 255);
            PlotBrailleModel(-0.075f, 0.145f, eyeColor, 255);
        }
        else
        {
            for (int side = -1; side <= 1; side += 2)
            {
                PlotBrailleLineModel(side * 0.075f, 0.10f, side * 0.105f, 0.265f, EyeColorForState(scene), 210, 8);
                PlotBrailleModel(side * 0.105f, 0.265f, EyeColorForState(scene), 255);
            }
        }

        PlotBrailleLineModel(-0.095f, 0.120f, -0.035f, 0.065f, ShellGlowRgb, 240, 5);
        PlotBrailleLineModel(-0.035f, 0.065f, -0.095f, 0.010f, ShellGlowRgb, 240, 5);
        PlotBrailleLineModel(-0.015f, 0.010f, 0.080f, 0.010f, ShellGlowRgb, 240, 5);
    }

    private void RasterizeBeaconBraille(MascotSceneParams scene)
    {
        int gridW = _cols * 2;
        int sceneGridH = (_rows - WaterRows) * 4;
        if (gridW <= 1 || sceneGridH <= 1)
        {
            return;
        }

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
                    PlotBrailleDot(gx, gy, beamColor, (byte)Math.Clamp((int)(beam * 400f), 60, 255));
                }
                else if (MascotVisualStateInfo.IsAlert(scene.State))
                {
                    float dx = mx;
                    float dy = my - 0.250f;
                    float distance = MathF.Sqrt((dx * dx) + (dy * dy));
                    float phase = scene.ReducedMotion ? 0f : scene.Time * 0.7f;
                    float ring1 = 0.14f + (phase % 0.45f);
                    if (MathF.Abs(distance - ring1) < 0.030f)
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
