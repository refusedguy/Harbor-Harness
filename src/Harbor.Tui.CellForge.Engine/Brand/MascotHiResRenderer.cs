using System;
using System.Numerics;
using System.Threading.Tasks;

namespace Harbor.Tui.CellForge.Brand;

/// <summary>Scene request for the high-resolution RGBA mascot renderer.</summary>
public readonly record struct MascotHiResScene(
    MascotCandidateId Candidate,
    MascotVisualState State,
    float Time,
    float LookX = 0f,
    float LookY = 0f,
    float Squash = 0f,
    bool GlassesActive = false,
    float GlassesSlide = 0f,
    int ActiveTools = 0,
    int ActiveSubagents = 0,
    float CacheHitRatio = 0f,
    bool ReducedMotion = false,
    MascotSdfModel? CustomModel = null,
    MascotArtStyle ArtStyle = MascotArtStyles.Default);

/// <summary>
/// Preallocated high-resolution RGBA renderer for Kitty graphics placements.
/// Pixels are packed as <c>0xAARRGGBB</c> (alpha 0 for transparent background)
/// and live in a fixed max-size buffer; PNG bytes are only produced when the
/// frame or size changes.
/// </summary>
public sealed class MascotHiResRenderer
{
    /// <summary>Default output width in pixels.</summary>
    public const int DefaultWidth = 192;

    /// <summary>Default output height in pixels.</summary>
    public const int DefaultHeight = 128;

    /// <summary>Maximum supported output width in pixels.</summary>
    public const int MaxWidth = 256;

    /// <summary>Maximum supported output height in pixels.</summary>
    public const int MaxHeight = 192;

    private const float SceneHalfHeight = 0.35f;
    private const float SceneTop = SceneHalfHeight;
    private const float SceneBottom = -SceneHalfHeight;

    private readonly uint[] _pixels = new uint[MaxWidth * MaxHeight];
    private readonly byte[] _hitMask = new byte[MaxWidth * MaxHeight];
    private readonly MascotParticleSystem _sceneParticles = new();
    private readonly MascotFrameDerived _derived = new();
    private int _width;
    private int _height;
    private MascotFrameInfo _frameInfo = MascotFrameInfo.Empty;
    private ulong _lastHash;
    private bool _hasRendered;
    private bool _hideWater;

    /// <summary>Quantize beam/overlay alpha to ordered dither levels for the dock.</summary>
    internal bool DitherBeam { get; set; }

    // TraceRow state + delegate reused so the row loop can run in parallel
    // without allocating a closure per frame.
    private Action<int>? _traceRowAction;
    private MascotRenderInput _traceInput;
    private MascotSceneParams _traceScene;
    private uint _traceRimRgb;
    private int _traceWidth;
    private float _traceWorldHalfWidth;
    private float _traceWorldPerPixel;
    private float _traceSceneTop;
    private bool _traceCustom;

    /// <summary>Creates a renderer at the requested pixel dimensions.</summary>
    public MascotHiResRenderer(int width = DefaultWidth, int height = DefaultHeight)
    {
        _width = Math.Clamp(width, 16, MaxWidth);
        _height = Math.Clamp(height, 16, MaxHeight);
    }

    /// <summary>Current output width in pixels.</summary>
    public int Width => _width;

    /// <summary>Current output height in pixels.</summary>
    public int Height => _height;

    /// <summary>Last rendered ARGB pixels in row-major order.</summary>
    public ReadOnlySpan<uint> Pixels => _pixels.AsSpan(0, _width * _height);

    /// <summary>Hash of the last rendered pixel grid and dimensions.</summary>
    public ulong FrameHash => _lastHash;

    /// <summary>Figure bounds and normalized centroid of the last rendered frame.</summary>
    public MascotFrameInfo FrameInfo => _frameInfo;

    /// <summary>When true, omit the engine-owned water strip from explicit scene renders.</summary>
    public bool HideWater
    {
        get => _hideWater;
        set
        {
            if (_hideWater != value)
            {
                _hideWater = value;
                _hasRendered = false;
            }
        }
    }

    /// <summary>Resizes the output; the next render reports a change.</summary>
    public void Resize(int width, int height)
    {
        int clampedWidth = Math.Clamp(width, 16, MaxWidth);
        int clampedHeight = Math.Clamp(height, 16, MaxHeight);
        if (_width == clampedWidth && _height == clampedHeight)
        {
            return;
        }

        _width = clampedWidth;
        _height = clampedHeight;
        _hasRendered = false;
    }

    /// <summary>Renders the engine's current frame into the RGBA buffer.</summary>
    public bool Render(MascotEngine engine)
    {
        ArgumentNullException.ThrowIfNull(engine);
        return RenderCore(engine.BuildRenderInput(), engine.ParticleSystem);
    }

    /// <summary>Renders an explicit scene into the RGBA buffer.</summary>
    public bool Render(in MascotHiResScene scene)
    {
        MascotRenderInput input = new()
        {
            Candidate = scene.Candidate,
            State = scene.State,
            ColorMode = MascotColorMode.TrueColor,
            Time = scene.ReducedMotion ? 0f : scene.Time,
            LookX = scene.LookX,
            LookY = scene.LookY,
            Squash = scene.Squash,
            GlassesActive = scene.GlassesActive,
            GlassesSlide = scene.GlassesSlide,
            ActiveTools = scene.ActiveTools,
            ActiveSubagents = scene.ActiveSubagents,
            CacheHitRatio = scene.CacheHitRatio,
            ReducedMotion = scene.ReducedMotion,
            IdleMicroScene = scene.ReducedMotion ? 0 : MascotEngine.ResolveIdleMicroScene(scene.Time),
            ArtStyle = scene.ArtStyle,
            CustomModel = scene.CustomModel,
            HideWater = _hideWater,
            OutlineRgb = scene.OutlineRgb,
        };
        return RenderCore(input, null);
    }

    /// <summary>Renders the engine frame and returns PNG bytes only when the frame changed.</summary>
    public byte[]? RenderPng(MascotEngine engine)
    {
        ArgumentNullException.ThrowIfNull(engine);
        return Render(engine) ? EncodePng() : null;
    }

    /// <summary>Renders an explicit scene and returns PNG bytes only when the frame changed.</summary>
    public byte[]? RenderPng(in MascotHiResScene scene) => Render(scene) ? EncodePng() : null;

    /// <summary>Encodes the current RGBA buffer as PNG unconditionally.</summary>
    public byte[] EncodePng() => MascotPngEncoder.EncodeArgb(Pixels, _width, _height);

    private bool RenderCore(MascotRenderInput input, MascotParticleSystem? particles)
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
        int width = _width;
        int height = _height;
        float worldHalfWidth = MascotScenes.WorldHalfWidth;
        float worldPerPixel = (worldHalfWidth * 2f) / width;
        float sceneHalfHeight = input.HideWater ? worldPerPixel * height * 0.5f : SceneHalfHeight;
        float sceneTop = input.HideWater ? sceneHalfHeight : SceneTop;
        MascotFrameFit fit = MascotFrameFitter.ApplyStyleAndFraming(
            ref scene,
            worldHalfWidth,
            sceneHalfHeight);

        uint rimRgb = PackMascotColor(MascotPalette.RimColor(input.State, input.CacheHitRatio));
        Array.Clear(_pixels, 0, width * height);
        Array.Clear(_hitMask, 0, width * height);

        int sceneRows = input.HideWater
            ? height
            : (int)MathF.Ceiling(((SceneTop - SceneBottom) / worldPerPixel) - 0.0001f);
        sceneRows = Math.Clamp(sceneRows, 1, height);
        bool custom = scene.CustomModel is not null;
        _traceInput = input;
        _traceScene = scene;
        _traceRimRgb = rimRgb;
        _traceWidth = width;
        _traceWorldHalfWidth = worldHalfWidth;
        _traceWorldPerPixel = worldPerPixel;
        _traceSceneTop = sceneTop;
        _traceCustom = custom;
        if (!custom && sceneRows * width >= 4096 && Environment.ProcessorCount > 1)
        {
            Parallel.For(0, sceneRows, _traceRowAction ??= TraceRow);
        }
        else
        {
            for (int y = 0; y < sceneRows; y++)
            {
                TraceRow(y);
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
            Width = width,
            Height = height,
            SceneHeight = sceneRows,
            FrameScale = fit.Valid ? fit.Scale : 1f,
            FrameTranslateY = fit.Valid ? fit.TranslateY : 0f,
        };
        MascotStyleKernel.ApplyFigurePost(
            scene.ArtStyle,
            _pixels.AsSpan(),
            _hitMask.AsSpan(),
            width,
            height,
            width,
            figureInput);

        bool water = !input.HideWater && (custom ? scene.CustomModel!.Water : true);
        if (water)
        {
            MascotSdfRenderer.RenderWater(width, height, sceneRows, scene, _pixels, width);
        }

        _frameInfo = MascotFrameAnalyzerCore.Analyze(_hitMask.AsSpan(), width, height, width, sceneRows);

        bool particlesEnabled = !input.SuppressParticles && (custom ? scene.CustomModel!.Particles : true);
        bool drawParticles = particlesEnabled && !input.ReducedMotion;
        MascotParticleSystem? activeSystem = null;
        if (drawParticles)
        {
            activeSystem = particles ?? _sceneParticles;
            activeSystem.SyncMicroTags(input.State, MascotMicroTags.CachePercent(input.CacheHitRatio));
            DrawParticles(width, height, sceneRows, activeSystem.Particles, rimRgb, input.ArtStyle);
        }

        MascotStyleKit.ApplyOverlayDither(_pixels.AsSpan(), _hitMask.AsSpan(), width, height, width);
        MascotStyleKit.ApplyEdgeFade(_pixels.AsSpan(), _hitMask.AsSpan(), width, height, width, 6f);
        MascotStyleKit.SanitizeAlpha(_pixels.AsSpan(), width, height, width);

        MascotSilhouetteInput silhouetteInput = new()
        {
            Candidate = input.Candidate,
            State = scene.State,
            Time = scene.Time,
            ReducedMotion = scene.ReducedMotion,
            RimRgb = rimRgb,
            Width = width,
            Height = height,
            SceneHeight = sceneRows,
            OutlineThickness = 1,
            OutlineRgb = scene.OutlineRgb,
        };
        MascotStyleKernel.ApplySilhouette(
            scene.ArtStyle,
            _pixels.AsSpan(),
            _hitMask.AsSpan(),
            width,
            height,
            width,
            silhouetteInput);
        if (input.Candidate == MascotCandidateId.BeaconBuoy && DitherBeam)
        {
            DitherBeaconBeam(width, height);
        }

        if (activeSystem is not null && !input.SuppressMicroTags)
        {
            DrawTagPixels(width, height, activeSystem.Particles, input.ArtStyle);
        }

        ulong hash = 0xCBF2_9CE4_8422_2325UL;
        hash = (hash ^ (ulong)(uint)width) * 0x0000_0100_0000_01B3UL;
        hash = (hash ^ (ulong)(uint)height) * 0x0000_0100_0000_01B3UL;
        int count = width * height;
        for (int i = 0; i < count; i++)
        {
            hash = (hash ^ _pixels[i]) * 0x0000_0100_0000_01B3UL;
        }

        bool changed = !_hasRendered || hash != _lastHash;
        _lastHash = hash;
        _hasRendered = true;
        return changed;
    }

    private void TraceRow(int y)
    {
        MascotRenderInput input = _traceInput;
        MascotSceneParams scene = _traceScene;
        uint rimRgb = _traceRimRgb;
        int width = _traceWidth;
        float wy = _traceSceneTop - ((y + 0.5f) * _traceWorldPerPixel);
        for (int x = 0; x < width; x++)
        {
            float wx = -_traceWorldHalfWidth + ((x + 0.5f) * _traceWorldPerPixel);
            Vector3 rayOrigin = new(wx, wy, 2.4f);
            uint color;
            bool hit;
            if (_traceCustom)
            {
                color = MascotSdfRenderer.TraceCustom(rayOrigin, scene, rimRgb, scene.CustomModel!, x, y, out hit);
            }
            else
            {
                color = MascotSdfRenderer.TraceScene(rayOrigin, ref scene, rimRgb, x, y, out hit);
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
            color = MascotSdfRenderer.ApplyOverlay(color, hit, world, model, scene, input);
            int index = (y * width) + x;
            _pixels[index] = color;
            _hitMask[index] = hit ? (byte)1 : (byte)0;
        }
    }

    private void DitherBeaconBeam(int width, int height)
    {
        const int levels = 3;
        for (int y = 0; y < height; y++)
        {
            int row = y * width;
            for (int x = 0; x < width; x++)
            {
                int index = row + x;
                if (_hitMask[index] != 0)
                {
                    continue;
                }

                uint argb = _pixels[index];
                uint alpha = argb >> 24;
                if (alpha == 0u)
                {
                    continue;
                }

                float value = (alpha / 255f) * levels;
                float threshold = MascotStyleKit.BayerOffset(x, y) + 0.5f;
                int step = Math.Clamp((int)MathF.Floor(value + threshold), 0, levels);
                if (step == 0)
                {
                    _pixels[index] = 0;
                    continue;
                }

                uint quantized = (uint)((step * 255) / levels);
                _pixels[index] = (quantized << 24) | (argb & 0x00FF_FFFFu);
            }
        }
    }

    private void DrawParticles(
        int width,
        int height,
        int sceneHeight,
        ReadOnlySpan<MascotParticle> particles,
        uint rimRgb,
        MascotArtStyle style)
    {
        float scale = MathF.Max(1f, width / 64f);
        for (int i = 0; i < particles.Length; i++)
        {
            ref readonly MascotParticle particle = ref particles[i];
            if (!particle.Alive)
            {
                continue;
            }

            int cx = (int)MathF.Round(((particle.X + 1f) * 0.5f) * (width - 1));
            int cy = (int)MathF.Round(((1f - particle.Y) * 0.5f) * (height - 1));
            if (cy >= sceneHeight)
            {
                continue;
            }

            switch (particle.Kind)
            {
                case MascotParticleKind.Bubble:
                    DrawRing(width, height, cx, cy, 1.35f * scale, 0x96E1F5u, 0.85f);
                    break;
                case MascotParticleKind.Spark:
                    DrawDot(width, height, cx, cy, 0.9f * scale, 0xFFC45Au, 0.95f);
                    break;
                case MascotParticleKind.Sonar:
                    DrawRing(width, height, cx, cy, particle.Radius * width * 0.5f, rimRgb, 0.75f);
                    break;
                case MascotParticleKind.MicroTagPercent:
                case MascotParticleKind.MicroTagCheck:
                case MascotParticleKind.MicroTagLightning:
                    break;
                default:
                    DrawDot(width, height, cx, cy, 1.1f * scale, 0x78DCFAu, 0.95f);
                    break;
            }
        }
    }

    private void DrawTagPixels(
        int width,
        int height,
        ReadOnlySpan<MascotParticle> particles,
        MascotArtStyle style)
    {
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

            int cx = (int)MathF.Round(((particle.X + 1f) * 0.5f) * (width - 1));
            int cy = (int)MathF.Round(((1f - particle.Y) * 0.5f) * (height - 1));
            uint tagRgb = MascotStyleKernel.MicroTagColor(style, MascotMicroTags.BaseColor(particle.Kind));
            int figureRight = bounds.IsEmpty ? cx : bounds.Right;
            int figureTop = bounds.IsEmpty ? cy : bounds.Top;
            int figureBottom = bounds.IsEmpty ? cy : bounds.Bottom;
            MascotMicroTags.DrawPlaced(
                _pixels.AsSpan(),
                width,
                height,
                width,
                figureRight,
                figureTop,
                figureBottom,
                particle.Kind,
                particle.TagValue,
                tagRgb,
                MascotStyleKernel.MicroTagAlpha(style));
        }
    }

    private void DrawDot(int width, int height, int cx, int cy, float radius, uint color, float alpha)
    {
        int extent = (int)MathF.Ceiling(radius) + 1;
        for (int py = cy - extent; py <= cy + extent; py++)
        {
            for (int px = cx - extent; px <= cx + extent; px++)
            {
                float dx = px - cx;
                float dy = py - cy;
                if ((dx * dx) + (dy * dy) <= radius * radius)
                {
                    BlendPixel(width, height, px, py, color, alpha);
                }
            }
        }
    }

    private void DrawRing(int width, int height, int cx, int cy, float radius, uint color, float alpha)
    {
        if (radius < 1f)
        {
            DrawDot(width, height, cx, cy, 1.2f, color, alpha);
            return;
        }

        int extent = (int)MathF.Ceiling(radius) + 2;
        for (int py = cy - extent; py <= cy + extent; py++)
        {
            for (int px = cx - extent; px <= cx + extent; px++)
            {
                float dx = px - cx;
                float dy = py - cy;
                float distance = MathF.Sqrt((dx * dx) + (dy * dy));
                if (MathF.Abs(distance - radius) <= MathF.Max(0.85f, radius * 0.05f))
                {
                    BlendPixel(width, height, px, py, color, alpha);
                }
            }
        }
    }

    private void BlendPixel(int width, int height, int px, int py, uint color, float alpha)
    {
        if ((uint)px >= (uint)width || (uint)py >= (uint)height)
        {
            return;
        }

        int index = (py * width) + px;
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

    private static uint DimArgb(uint argb, float brightness)
    {
        uint alpha = argb >> 24;
        uint rgb = MascotColorMath.ScaleRgb(argb & 0x00FF_FFFFu, brightness);
        return (alpha << 24) | rgb;
    }
}
