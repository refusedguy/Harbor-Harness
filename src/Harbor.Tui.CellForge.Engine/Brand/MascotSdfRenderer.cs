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
}

/// <summary>
/// Procedural half-block TrueColor SDF renderer. All working buffers are
/// allocated once in the fixed maximum geometry; Render allocates nothing.
/// </summary>
internal sealed class MascotSdfRenderer
{
    public const int DefaultCols = 28;
    public const int DefaultRows = 9;
    public const int MinCols = 8;
    public const int MinRows = 4;
    public const int MaxCols = 48;
    public const int MaxRows = 24;
    public const int WaterRows = 2;

    private const ulong FnvOffset = 0xCBF2_9CE4_8422_2325UL;
    private const ulong FnvPrime = 0x0000_0100_0000_01B3UL;
    private const int MaxSteps = 32;
    private const float HitEpsilon = 0.0018f;
    private const float MaxDistance = 3.2f;

    private static readonly Vector3 LightDirection = Vector3.Normalize(new Vector3(-0.45f, 0.72f, 0.58f));
    private static readonly Vector3 ViewDirection = Vector3.UnitZ;

    private const uint SkyTopRgb = 0x070B12;
    private const uint SkyBottomRgb = 0x0A121E;
    private const uint DeepWaterTopRgb = 0x0A1C30;
    private const uint DeepWaterBottomRgb = 0x06111E;
    private const uint CrestRgb = 0x5AC8F0;
    private const uint BubbleRgb = 0x96E1F5;
    private const uint SparkRgb = 0xFFC45A;
    private const uint OrbiterRgb = 0x78DCFA;
    private const uint EyeRgb = 0x0A0E16;
    private const uint WhiskerRgb = 0xD8E2EE;
    private const uint NoseRgb = 0x372026;
    private const uint StampDarkRgb = 0x462606;
    private const uint GlassesRgb = 0x05070C;
    private const uint GlassesGlintRgb = 0xDCEBFF;

    private readonly uint[] _pixels = new uint[MaxCols * (MaxRows * 2)];
    private readonly MascotCell[] _cells = new MascotCell[MaxCols * MaxRows];

    private int _cols = DefaultCols;
    private int _rows = DefaultRows;
    private int _scenePixelHeight;
    private float _worldPerPixelX;
    private float _worldPerPixelY;
    private float _worldHalfHeight;
    private MascotColorMode _colorMode;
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

    public ReadOnlySpan<MascotCell> Cells => _cells.AsSpan(0, _cols * _rows);

    public void Resize(int cols, int rows)
    {
        _cols = Math.Clamp(cols, MinCols, MaxCols);
        _rows = Math.Clamp(rows, MinRows, MaxRows);
        _scenePixelHeight = (_rows - WaterRows) * 2;
        _worldPerPixelX = (MascotScenes.WorldHalfWidth * 2f) / _cols;
        _worldHalfHeight = MascotScenes.WorldHalfWidth * _scenePixelHeight / _cols;
        _worldPerPixelY = (_worldHalfHeight * 2f) / _scenePixelHeight;
        _hasRendered = false;
    }

    public bool Render(in MascotRenderInput input, MascotParticleSystem particles)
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
        };
        MascotScenes.Prepare(ref scene);

        uint rimRgb = PackMascotColor(MascotPalette.RimColor(input.State, input.CacheHitRatio));
        int pixelW = _cols;
        int pixelH = _rows * 2;
        int sceneH = _scenePixelHeight;

        for (int py = 0; py < sceneH; py++)
        {
            float wy = _worldHalfHeight - ((py + 0.5f) * _worldPerPixelY);
            for (int px = 0; px < pixelW; px++)
            {
                float wx = -MascotScenes.WorldHalfWidth + ((px + 0.5f) * _worldPerPixelX);
                Vector3 rayOrigin = new(wx, wy, 2.4f);
                uint color = Trace(rayOrigin, in scene, rimRgb, out bool hit);
                if (!hit)
                {
                    color = SkyColor(px, py, sceneH);
                }

                Vector3 world = new(wx, wy, 0.25f);
                Vector3 model = MascotScenes.ToModel(world, in scene);
                color = ApplyOverlay(color, world, model, in scene, in input);
                _pixels[(py * MaxCols) + px] = color;
            }
        }

        RenderWater(pixelW, pixelH, sceneH, in scene);
        if (!input.ReducedMotion)
        {
            DrawParticles(pixelW, pixelH, particles.Particles, rimRgb);
        }

        return ConvertToCells(in input);
    }

    private bool ConvertToCells(in MascotRenderInput input)
    {
        ulong hash = FnvOffset;
        int cellIndex = 0;
        for (int cy = 0; cy < _rows; cy++)
        {
            int topRow = cy * 2;
            int bottomRow = topRow + 1;
            for (int cx = 0; cx < _cols; cx++)
            {
                uint top = _pixels[(topRow * MaxCols) + cx];
                uint bottom = _pixels[(bottomRow * MaxCols) + cx];
                MascotCell cell;
                if (input.ColorMode == MascotColorMode.Ascii)
                {
                    float luminance = (MascotColorMath.Luminance(top) + MascotColorMath.Luminance(bottom)) * 0.5f;
                    int rampIndex = (int)((luminance / 255f) * (MascotColorMath.AsciiRamp.Length - 1) + 0.5f);
                    rampIndex = Math.Clamp(rampIndex, 0, MascotColorMath.AsciiRamp.Length - 1);
                    cell = new MascotCell(MascotColorMath.AsciiRamp[rampIndex], MascotColor.Default, MascotColor.Default);
                }
                else
                {
                    MascotColor topColor = MascotColorMath.ToMascotColor(top, input.ColorMode);
                    MascotColor bottomColor = MascotColorMath.ToMascotColor(bottom, input.ColorMode);
                    if (topColor == bottomColor)
                    {
                        cell = new MascotCell(MascotCell.FullBlock, topColor, topColor);
                    }
                    else if (top == SkyColor(cx, topRow, _scenePixelHeight))
                    {
                        cell = new MascotCell(MascotCell.LowerHalfBlock, bottomColor, topColor);
                    }
                    else
                    {
                        cell = new MascotCell(MascotCell.UpperHalfBlock, topColor, bottomColor);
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

    private static uint Trace(Vector3 rayOrigin, in MascotSceneParams scene, uint rimRgb, out bool hit)
    {
        float t = 0f;
        int material = MascotMaterial.None;
        hit = false;
        for (int step = 0; step < MaxSteps; step++)
        {
            Vector3 p = new(rayOrigin.X, rayOrigin.Y, rayOrigin.Z - t);
            float distance = MascotScenes.Map(p, in scene, out int found);
            if (distance < HitEpsilon)
            {
                hit = true;
                material = found;
                break;
            }

            t += distance;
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
        Vector3 normal = NormalAt(position, in scene);
        Vector3 baseColor = MascotScenes.BaseColor(material, in scene);
        float diffuse = MathF.Max(Vector3.Dot(normal, LightDirection), 0f);
        Vector3 halfVector = Vector3.Normalize(LightDirection + ViewDirection);
        float gloss = MascotScenes.Gloss(material);
        float specular = MathF.Pow(MathF.Max(Vector3.Dot(normal, halfVector), 0f), gloss)
            * MascotScenes.SpecularStrength(material);
        float fresnel = MathF.Pow(1f - MathF.Max(Vector3.Dot(normal, ViewDirection), 0f), 2.4f);
        Vector3 rim = MascotColorMath.ToVector(rimRgb);

        Vector3 lit = (baseColor * (0.34f + (0.78f * diffuse)))
            + (Vector3.One * (specular * 0.65f))
            + (rim * (fresnel * 0.95f))
            + (new Vector3(0.05f, 0.11f, 0.16f) * (MathF.Max(-normal.Y, 0f) * 0.25f));
        if (material == MascotMaterial.Lamp)
        {
            lit *= 1.25f;
        }

        return MascotColorMath.Pack(lit);
    }

    private static Vector3 NormalAt(Vector3 p, in MascotSceneParams scene)
    {
        const float e = 0.0025f;
        float dx = MascotScenes.Map(new Vector3(p.X + e, p.Y, p.Z), in scene, out _)
            - MascotScenes.Map(new Vector3(p.X - e, p.Y, p.Z), in scene, out _);
        float dy = MascotScenes.Map(new Vector3(p.X, p.Y + e, p.Z), in scene, out _)
            - MascotScenes.Map(new Vector3(p.X, p.Y - e, p.Z), in scene, out _);
        float dz = MascotScenes.Map(new Vector3(p.X, p.Y, p.Z + e), in scene, out _)
            - MascotScenes.Map(new Vector3(p.X, p.Y, p.Z - e), in scene, out _);
        Vector3 normal = new(dx, dy, dz);
        float length = normal.Length();
        return length > 1e-6f ? normal / length : ViewDirection;
    }

    private static uint SkyColor(int px, int py, int sceneH)
    {
        float t = sceneH <= 1 ? 0f : (float)py / (sceneH - 1);
        return MascotColorMath.Blend(SkyTopRgb, SkyBottomRgb, t * 0.85f);
    }

    private void RenderWater(int pixelW, int pixelH, int sceneH, in MascotSceneParams scene)
    {
        float time = scene.Time;
        int waterRows = pixelH - sceneH;
        for (int py = sceneH; py < pixelH; py++)
        {
            int depth = py - sceneH;
            float depthT = waterRows <= 1 ? 0f : (float)depth / (waterRows - 1);
            uint deep = MascotColorMath.Blend(DeepWaterTopRgb, DeepWaterBottomRgb, depthT);
            for (int px = 0; px < pixelW; px++)
            {
                int mirrorSpan = Math.Max(1, sceneH);
                int mirrorRow = sceneH - 1 - (((depth * 2) + (px & 1)) % mirrorSpan);
                mirrorRow = Math.Clamp(mirrorRow, 0, sceneH - 1);
                float waveShift = MathF.Sin((px * 0.55f) + (time * 3.5f) + (depth * 0.9f));
                int sampleX = px + (int)MathF.Round(waveShift * (1.2f + (depth * 0.4f)));
                sampleX = Math.Clamp(sampleX, 0, pixelW - 1);
                uint reflection = _pixels[(mirrorRow * MaxCols) + sampleX];
                float reflectionWeight = 0.42f + (depth * 0.08f);
                uint water = MascotColorMath.Blend(reflection, deep, Math.Clamp(reflectionWeight, 0f, 1f));
                float crestWave = MathF.Sin((px * 0.62f) - (time * 5f) + (depth * 1.25f));
                if (crestWave > 0.78f)
                {
                    float crest = (crestWave - 0.78f) / 0.22f;
                    water = MascotColorMath.Blend(water, CrestRgb, crest * 0.65f);
                }

                _pixels[(py * MaxCols) + px] = water;
            }
        }
    }

    private void DrawParticles(int pixelW, int pixelH, ReadOnlySpan<MascotParticle> particles, uint rimRgb)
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
                default:
                    DrawDotPx(pixelW, pixelH, cx, cy, 1.1f, OrbiterRgb, 0.95f);
                    break;
            }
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

        int index = (py * MaxCols) + px;
        _pixels[index] = MascotColorMath.Blend(_pixels[index], color, alpha);
    }

    private static uint PackMascotColor(MascotColor color)
    {
        (byte r, byte g, byte b) = color.RgbChannels;
        return MascotColorMath.Pack(r, g, b);
    }

    private static uint ApplyOverlay(
        uint color,
        Vector3 world,
        Vector3 model,
        in MascotSceneParams scene,
        in MascotRenderInput input)
    {
        switch (input.Candidate)
        {
            case MascotCandidateId.Portopus:
                color = OverlayPortopus(color, model, in scene);
                break;
            case MascotCandidateId.BeaconBuoy:
                color = OverlayBeacon(color, model, in scene);
                break;
            default:
                color = OverlaySeal(color, world, model, in scene);
                break;
        }

        if (input.GlassesActive)
        {
            color = OverlayGlasses(color, model, in scene, in input);
        }

        return color;
    }

    private static uint OverlaySeal(uint color, Vector3 world, Vector3 model, in MascotSceneParams scene)
    {
        float lookX = scene.LookX * 0.026f;
        float lookY = scene.LookY * 0.012f;
        bool blink = scene.State == MascotVisualState.Sleep
            || (scene.State == MascotVisualState.Idle && !scene.ReducedMotion && (scene.Time % 4.2f) < 0.14f);

        for (int side = -1; side <= 1; side += 2)
        {
            float eyeCenterX = (side * 0.075f) + lookX;
            float eyeCenterY = 0.162f + lookY;
            float dx = model.X - eyeCenterX;
            float dy = model.Y - eyeCenterY;
            if (blink)
            {
                if (MathF.Abs(dy + 0.005f) < 0.013f && MathF.Abs(dx) < 0.042f)
                {
                    color = EyeRgb;
                }
            }
            else if (((dx * dx) / (0.034f * 0.034f)) + ((dy * dy) / (0.038f * 0.038f)) <= 1f)
            {
                color = EyeRgb;
                float gx = dx + 0.012f;
                float gy = dy - 0.016f;
                if ((gx * gx) + (gy * gy) < 0.00014f)
                {
                    color = scene.State == MascotVisualState.Approval ? PackMascotColor(MascotPalette.Amber) : 0xFFFFFFu;
                }
            }
        }

        float noseX = model.X - (lookX * 0.25f);
        float noseY = model.Y - 0.095f;
        if (((noseX * noseX) / (0.026f * 0.026f)) + ((noseY * noseY) / (0.016f * 0.016f)) <= 1f)
        {
            color = NoseRgb;
        }

        for (int side = -1; side <= 1; side += 2)
        {
            float startX = side * 0.085f;
            float startY = 0.088f + (lookY * 0.4f);
            float endX = side * 0.25f;
            float endY = 0.118f + (lookY * 0.4f);
            if (SegmentDistance2D(model.X, model.Y, startX, startY, endX, endY) < 0.006f)
            {
                color = WhiskerRgb;
            }

            if (SegmentDistance2D(model.X, model.Y, startX, startY, endX, 0.088f + (lookY * 0.4f)) < 0.006f)
            {
                color = WhiskerRgb;
            }

            if (SegmentDistance2D(model.X, model.Y, startX, startY, endX, 0.058f + (lookY * 0.4f)) < 0.006f)
            {
                color = WhiskerRgb;
            }
        }

        if (scene.State == MascotVisualState.Approval)
        {
            float stampX = world.X;
            float stampY = world.Y + (scene.ReducedMotion ? 0f : MathF.Sin(scene.Time * 2f) * 0.008f);
            if (stampX >= 0.34f && stampX <= 0.62f && stampY >= -0.13f && stampY <= 0.07f)
            {
                bool border = stampX < 0.36f || stampX > 0.60f || stampY < -0.11f || stampY > 0.05f;
                color = border ? PackMascotColor(MascotPalette.Amber) : StampDarkRgb;
                if (!border)
                {
                    if (MathF.Abs(stampY - 0.005f) < 0.008f || MathF.Abs(stampY + 0.045f) < 0.008f)
                    {
                        color = PackMascotColor(MascotPalette.Amber);
                    }

                    float sealDx = stampX - 0.48f;
                    float sealDy = stampY + 0.055f;
                    if ((sealDx * sealDx) + (sealDy * sealDy) < 0.0007f)
                    {
                        color = PackMascotColor(MascotPalette.Amber);
                    }
                }
            }
        }

        return color;
    }

    private static uint OverlayPortopus(uint color, Vector3 model, in MascotSceneParams scene)
    {
        float lookX = scene.LookX * 0.020f;
        float lookY = scene.LookY * 0.010f;
        uint eyeColor;
        if (MascotVisualStateInfo.IsAlert(scene.State))
        {
            eyeColor = PackMascotColor(MascotPalette.Red);
        }
        else if (scene.State == MascotVisualState.Approval)
        {
            eyeColor = PackMascotColor(MascotPalette.Amber);
        }
        else if (scene.State == MascotVisualState.Success)
        {
            eyeColor = PackMascotColor(MascotPalette.Emerald);
        }
        else
        {
            eyeColor = PackMascotColor(MascotPalette.Cyan);
        }

        for (int side = -1; side <= 1; side += 2)
        {
            float centerX = (side * 0.065f) + lookX;
            float centerY = 0.11f + lookY;
            float dx = model.X - centerX;
            float dy = model.Y - centerY;
            if (((dx * dx) / (0.027f * 0.027f)) + ((dy * dy) / (0.030f * 0.030f)) <= 1f)
            {
                color = eyeColor;
                if ((dx * dx) + (dy * dy) < 0.00010f)
                {
                    color = 0xFFFFFFu;
                }
            }
        }

        return color;
    }

    private static uint OverlayBeacon(uint color, Vector3 model, in MascotSceneParams scene)
    {
        float originY = 0.20f;
        float dx = model.X;
        float dy = model.Y - originY;
        float distance = MathF.Sqrt((dx * dx) + (dy * dy));
        if (distance > 0.08f && distance < 1.10f)
        {
            float angle = scene.ReducedMotion ? 0f : scene.Time * 1.6f;
            float dirX = MathF.Cos(angle);
            float dirY = MathF.Sin(angle) * 0.28f;
            float dirLength = MathF.Sqrt((dirX * dirX) + (dirY * dirY));
            if (dirLength > 1e-5f)
            {
                dirX /= dirLength;
                dirY /= dirLength;
                float alignment = ((dx * dirX) + (dy * dirY)) / distance;
                if (alignment > 0.955f)
                {
                    float beam = ((alignment - 0.955f) / 0.045f) * (1f - (distance / 1.10f)) * 0.45f;
                    uint beamColor = MascotVisualStateInfo.IsAlert(scene.State)
                        ? PackMascotColor(MascotPalette.Red)
                        : PackMascotColor(MascotPalette.Amber);
                    color = MascotColorMath.Blend(color, beamColor, beam);
                }
            }
        }

        if (MascotVisualStateInfo.IsAlert(scene.State))
        {
            float time = scene.ReducedMotion ? 0f : scene.Time;
            float phase = time * 0.7f;
            float ring1 = 0.14f + (phase % 0.45f);
            float ring2 = 0.14f + ((phase + 0.225f) % 0.45f);
            float ringDistance = MathF.Sqrt((model.X * model.X) + ((model.Y - originY) * (model.Y - originY)));
            if (MathF.Abs(ringDistance - ring1) < 0.025f || MathF.Abs(ringDistance - ring2) < 0.025f)
            {
                color = MascotColorMath.Blend(color, PackMascotColor(MascotPalette.Red), 0.8f);
            }
        }

        return color;
    }

    private static uint OverlayGlasses(uint color, Vector3 model, in MascotSceneParams scene, in MascotRenderInput input)
    {
        float centerX = scene.LookX * 0.018f;
        float baseY = input.Candidate switch
        {
            MascotCandidateId.Portopus => 0.11f,
            MascotCandidateId.BeaconBuoy => 0.20f,
            _ => 0.162f,
        };
        float slide = Math.Clamp(input.GlassesSlide, 0f, 1f);
        float centerY = baseY + ((1f - slide) * 0.45f);
        float halfWidth = 0.080f;
        float halfHeight = 0.048f;
        for (int side = -1; side <= 1; side += 2)
        {
            float lensCenterX = centerX + (side * 0.085f);
            float dx = model.X - lensCenterX;
            float dy = model.Y - centerY;
            if (MathF.Abs(dx) <= halfWidth && MathF.Abs(dy) <= halfHeight)
            {
                color = GlassesRgb;
                if (side < 0 && MathF.Abs((dx * 0.7f) - dy) < 0.010f && MathF.Abs(dx) < 0.045f)
                {
                    color = GlassesGlintRgb;
                }
            }
        }

        if (MathF.Abs(model.X - centerX) <= 0.022f && MathF.Abs(model.Y - centerY) <= 0.014f)
        {
            color = GlassesRgb;
        }

        return color;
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
