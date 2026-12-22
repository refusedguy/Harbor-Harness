using System;
using System.Numerics;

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
    MascotSdfModel? CustomModel = null);

/// <summary>
/// Preallocated high-resolution RGBA renderer for Kitty graphics placements.
/// Pixels are packed as <c>0xAARRGGBB</c> (alpha 0 for transparent background)
/// and live in a fixed max-size buffer. Steady-state rendering allocates
/// nothing; PNG bytes are only produced when the frame or size changes.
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

    private const float SceneTop = 0.38f;
    private const float SceneBottom = -0.32f;

    private readonly uint[] _pixels = new uint[MaxWidth * MaxHeight];
    private int _width;
    private int _height;
    private ulong _lastHash;
    private bool _hasRendered;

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
            CustomModel = scene.CustomModel,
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
            CustomModel = input.CustomModel,
        };
        MascotScenes.Prepare(ref scene);

        uint rimRgb = PackMascotColor(MascotPalette.RimColor(input.State, input.CacheHitRatio));
        int width = _width;
        int height = _height;
        Array.Clear(_pixels, 0, _pixels.Length);

        float worldHalfWidth = MascotScenes.WorldHalfWidth;
        float worldPerPixel = (worldHalfWidth * 2f) / width;
        int sceneRows = (int)MathF.Ceiling((SceneTop - SceneBottom) / worldPerPixel);
        sceneRows = Math.Clamp(sceneRows, 1, height);
        bool custom = scene.CustomModel is not null;

        for (int y = 0; y < sceneRows; y++)
        {
            float wy = SceneTop - ((y + 0.5f) * worldPerPixel);
            for (int x = 0; x < width; x++)
            {
                float wx = -worldHalfWidth + ((x + 0.5f) * worldPerPixel);
                Vector3 rayOrigin = new(wx, wy, 2.4f);
                uint color;
                bool hit;
                if (custom)
                {
                    color = MascotSdfRenderer.TraceCustom(rayOrigin, scene, rimRgb, scene.CustomModel!, out hit);
                }
                else
                {
                    color = MascotSdfRenderer.TraceScene(rayOrigin, scene, rimRgb, out hit);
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
                color = MascotSdfRenderer.ApplyOverlay(color, hit, world, model, scene, input);
                _pixels[(y * width) + x] = color;
            }
        }

        bool water = custom ? scene.CustomModel!.Water : true;
        if (water)
        {
            MascotSdfRenderer.RenderWater(width, height, sceneRows, scene, _pixels, width);
        }

        bool particlesEnabled = custom ? scene.CustomModel!.Particles : true;
        if (particlesEnabled && particles is not null && !input.ReducedMotion)
        {
            DrawParticles(width, height, particles.Particles, rimRgb);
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

    private void DrawParticles(int width, int height, ReadOnlySpan<MascotParticle> particles, uint rimRgb)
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
                default:
                    DrawDot(width, height, cx, cy, 1.1f * scale, 0x78DCFAu, 0.95f);
                    break;
            }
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
