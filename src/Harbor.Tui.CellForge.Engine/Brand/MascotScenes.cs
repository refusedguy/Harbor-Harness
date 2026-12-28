using System;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace Harbor.Tui.CellForge.Brand;

internal static class MascotMaterial
{
    public const int None = 0;
    public const int Fur = 1;
    public const int Belly = 2;
    public const int Leather = 3;
    public const int Gold = 4;
    public const int Glass = 5;
    public const int Metal = 6;
    public const int Tentacle = 7;
    public const int Lamp = 8;
    public const int Tower = 9;
    public const int Base = 10;
    public const int Helmet = 11;
    public const int CatFur = 12;
    public const int CatBelly = 13;
    public const int Cap = 14;
    public const int Shell = 15;
    public const int Claw = 16;
    public const int EyeStalk = 17;
    public const int EyeGlow = 18;
    public const int Orbiter = 19;
    public const int Tentacle2 = 20;
    public const int TowerStripe = 21;
    public const int ShellRidge = 22;
    public const int ShellOpening = 23;
    public const int Face = 24;
    public const int Brass = 25;
    public const int Drone = 26;
    public const int Nose = 27;
    public const int ShellGroove = 28;
    public const int ClawTip = 29;
    public const int HelmetRim = 30;
}

internal struct MascotSceneParams
{
    public MascotCandidateId Candidate;
    public MascotVisualState State;
    public float Time;
    public float LookX;
    public float LookY;
    public float Squash;
    public int ActiveTools;
    public int ActiveSubagents;
    public float CacheHitRatio;
    public bool ReducedMotion;
    public int IdleMicroScene;
    public float ScaleX;
    public float ScaleY;
    public float OffsetY;
    public float Tilt;
    public float Brightness;
    public MascotArtStyle ArtStyle;
    public MascotSdfModel? CustomModel;
    public MascotFrameDerived? Derived;
    public uint OutlineRgb;
}

/// <summary>
/// Per-frame trig and layout values shared by every SDF probe of one render.
/// Reused by the renderers so scenes do not recompute MathF.Sin/Cos or build
/// the same Vector3 constants inside the per-pixel, per-step Map loop.
/// </summary>
internal sealed class MascotFrameDerived
{
    public BosunFrame Bosun { get; } = new();
    public int IdleMicroScene;
    public bool IdleBubbleVisible;
    public float IdleBubbleX;
    public float IdleBubbleY;
    public float IdleBubbleRadius;
    public float IdleBubblePop;
    public float IdleGear;
    public float IdleYawn;
}

/// <summary>Precomputed BosunCat frame values (same float expressions as MapBosunCat).</summary>
internal sealed class BosunFrame
{
    public bool Sleep;
    public Vector3 HeadCenter;
    public Vector3 MuzzleCenter;
    public Vector3 EarBaseLeft;
    public Vector3 EarBaseRight;
    public Vector3 EarTipLeft;
    public Vector3 EarTipRight;
    public Vector3 EarInnerBaseLeft;
    public Vector3 EarInnerBaseRight;
    public Vector3 EarInnerTipLeft;
    public Vector3 EarInnerTipRight;
    public Vector3 EarOuterLeftBa;
    public Vector3 EarOuterRightBa;
    public Vector3 EarInnerLeftBa;
    public Vector3 EarInnerRightBa;
    public float EarOuterLeftInvDen;
    public float EarOuterRightInvDen;
    public float EarInnerLeftInvDen;
    public float EarInnerRightInvDen;
    public Vector3 TailBase;
    public Vector3 TailMid;
    public Vector3 TailUp;
    public Vector3 TailTip;
    public Vector3 Tail1Ba;
    public Vector3 Tail2Ba;
    public Vector3 Tail3Ba;
    public float Tail1InvDen;
    public float Tail2InvDen;
    public float Tail3InvDen;
    public Vector3 CapCenter;
    public float CapCos;
    public float CapSin;

    public void Update(MascotSceneParams scene)
    {
        Sleep = scene.State == MascotVisualState.Sleep;
        if (Sleep)
        {
            return;
        }

        float time = scene.Time;
        Vector3 headOffset = new(scene.LookX * 0.038f, scene.LookY * 0.015f, 0f);
        HeadCenter = new Vector3(0f, 0.092f, 0.045f) + headOffset;
        MuzzleCenter = new Vector3(0f, 0.053f, 0.195f) + (headOffset * 0.75f);
        Vector3 earBaseLeft = new((-0.108f) + headOffset.X, 0.205f + headOffset.Y, 0.020f);
        Vector3 earBaseRight = new(0.108f + headOffset.X, 0.205f + headOffset.Y, 0.020f);
        Vector3 earTipLeft = BosunEarTip(time, scene, headOffset, side: -1);
        Vector3 earTipRight = BosunEarTip(time, scene, headOffset, side: 1);
        EarBaseLeft = earBaseLeft;
        EarBaseRight = earBaseRight;
        EarTipLeft = earTipLeft;
        EarTipRight = earTipRight;
        EarInnerBaseLeft = earBaseLeft + new Vector3(0f, 0.014f, 0.028f);
        EarInnerBaseRight = earBaseRight + new Vector3(0f, 0.014f, 0.028f);
        EarInnerTipLeft = new Vector3(earTipLeft.X, earTipLeft.Y - 0.014f, earTipLeft.Z + 0.030f);
        EarInnerTipRight = new Vector3(earTipRight.X, earTipRight.Y - 0.014f, earTipRight.Z + 0.030f);
        EarOuterLeftBa = earTipLeft - earBaseLeft;
        EarOuterRightBa = earTipRight - earBaseRight;
        EarInnerLeftBa = EarInnerTipLeft - EarInnerBaseLeft;
        EarInnerRightBa = EarInnerTipRight - EarInnerBaseRight;
        EarOuterLeftInvDen = MascotScenes.InverseLengthSquared(EarOuterLeftBa);
        EarOuterRightInvDen = MascotScenes.InverseLengthSquared(EarOuterRightBa);
        EarInnerLeftInvDen = MascotScenes.InverseLengthSquared(EarInnerLeftBa);
        EarInnerRightInvDen = MascotScenes.InverseLengthSquared(EarInnerRightBa);

        float tailPhase = time * 2.7f;
        float tailSway = scene.ReducedMotion ? 0f : MathF.Sin(tailPhase) * 0.024f;
        float tailCurl = scene.ReducedMotion ? 0f : MathF.Cos(tailPhase) * 0.020f;
        TailBase = new Vector3(0.185f, -0.225f, -0.050f);
        TailMid = new Vector3(0.300f + tailSway, -0.150f + tailCurl, -0.035f);
        TailUp = new Vector3(0.330f + (tailSway * 0.5f), -0.025f + (tailCurl * 0.6f), 0.005f);
        TailTip = new Vector3(0.275f - (tailSway * 0.4f), 0.055f + (tailCurl * 0.5f), 0.030f);
        Tail1Ba = TailMid - TailBase;
        Tail2Ba = TailUp - TailMid;
        Tail3Ba = TailTip - TailUp;
        Tail1InvDen = MascotScenes.InverseLengthSquared(Tail1Ba);
        Tail2InvDen = MascotScenes.InverseLengthSquared(Tail2Ba);
        Tail3InvDen = MascotScenes.InverseLengthSquared(Tail3Ba);

        bool gearAdjust = MascotBehavior.IsIdleMicro(scene, MascotBehavior.AdjustGearScene);
        float gear = MascotBehavior.GearAdjust(scene);
        float lift = gearAdjust ? 0.026f * gear : 0f;
        float tilt = -0.220f + (scene.ReducedMotion ? 0f : 0.035f * MathF.Sin(time * 1.3f));
        if (gearAdjust)
        {
            tilt += -0.18f * (gear - 0.55f);
        }

        CapCenter = new Vector3(0f, 0.239f + lift, 0.020f);
        CapCos = MathF.Cos(tilt);
        CapSin = MathF.Sin(tilt);
    }

    private static Vector3 BosunEarTip(float time, MascotSceneParams scene, Vector3 headOffset, int side)
    {
        float twitch = scene.ReducedMotion
            ? 0f
            : (0.008f * MathF.Sin((time * 3.1f) + (side * 0.9f)))
                + (scene.State is MascotVisualState.Error or MascotVisualState.Abort or MascotVisualState.ToolBash
                    ? 0.010f * MathF.Abs(MathF.Sin((time * 9f) + side))
                    : 0f);
        return new Vector3(
            (side * 0.146f) + headOffset.X + (side * twitch),
            0.275f + headOffset.Y,
            0.005f);
    }
}

internal static class SdfMath
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Sphere(Vector3 p, Vector3 center, float radius) =>
        (p - center).Length() - radius;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]

    public static float Ellipsoid(Vector3 p, Vector3 center, Vector3 radii)
    {
        Vector3 q = p - center;
        Vector3 scaled = new(q.X / radii.X, q.Y / radii.Y, q.Z / radii.Z);
        float k0 = scaled.Length();
        if (k0 < 1e-6f)
        {
            return -MathF.Min(radii.X, MathF.Min(radii.Y, radii.Z));
        }

        Vector3 scaled2 = new(
            q.X / (radii.X * radii.X),
            q.Y / (radii.Y * radii.Y),
            q.Z / (radii.Z * radii.Z));
        float k1 = scaled2.Length();
        return k0 * (k0 - 1f) / k1;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]

    public static float Capsule(Vector3 p, Vector3 a, Vector3 b, float radius)
    {
        Vector3 pa = p - a;
        Vector3 ba = b - a;
        float denominator = Vector3.Dot(ba, ba);
        float h = denominator <= 1e-6f ? 0f : Math.Clamp(Vector3.Dot(pa, ba) / denominator, 0f, 1f);
        return (pa - (ba * h)).Length() - radius;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]

    public static float TorusZ(Vector3 p, Vector3 center, float majorRadius, float minorRadius)
    {
        Vector3 q = p - center;
        float ring = MathF.Sqrt((q.X * q.X) + (q.Y * q.Y)) - majorRadius;
        return MathF.Sqrt((ring * ring) + (q.Z * q.Z)) - minorRadius;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]

    public static float TorusY(Vector3 p, Vector3 center, float majorRadius, float minorRadius)
    {
        Vector3 q = p - center;
        float ring = MathF.Sqrt((q.X * q.X) + (q.Z * q.Z)) - majorRadius;
        return MathF.Sqrt((ring * ring) + (q.Y * q.Y)) - minorRadius;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]

    public static float CylinderY(Vector3 p, Vector3 center, float radius, float halfHeight)
    {
        Vector3 q = p - center;
        float radial = MathF.Sqrt((q.X * q.X) + (q.Z * q.Z)) - radius;
        float vertical = MathF.Abs(q.Y) - halfHeight;
        float outsideRadial = MathF.Max(radial, 0f);
        float outsideVertical = MathF.Max(vertical, 0f);
        return MathF.Min(MathF.Max(radial, vertical), 0f)
            + MathF.Sqrt((outsideRadial * outsideRadial) + (outsideVertical * outsideVertical));
    }

    /// <summary>Rotates a point into local space for a shape tilted by +angle around center.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector3 RotateZ(Vector3 p, Vector3 center, float angle) =>
        RotateZ(p, center, MathF.Cos(angle), MathF.Sin(angle));

    /// <summary>RotateZ with the angle's cos/sin precomputed once per frame.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector3 RotateZ(Vector3 p, Vector3 center, float c, float s)
    {
        Vector3 q = p - center;
        return new Vector3((q.X * c) + (q.Y * s), (-q.X * s) + (q.Y * c), q.Z);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]

    public static void Union(ref float distance, ref int material, float otherDistance, int otherMaterial)
    {
        if (otherDistance < distance)
        {
            distance = otherDistance;
            material = otherMaterial;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]

    public static void SmoothUnion(
        ref float distance,
        ref int material,
        float otherDistance,
        int otherMaterial,
        float k)
    {
        float blend = MathF.Max(k, 1e-4f);
        bool takeOther = otherDistance < distance;
        float h = Math.Clamp(0.5f + (0.5f * (otherDistance - distance) / blend), 0f, 1f);
        distance = (otherDistance * (1f - h)) + (distance * h) - (blend * h * (1f - h));
        if (takeOther)
        {
            material = otherMaterial;
        }
    }
}

internal static class MascotScenes
{
    public const float WorldHalfWidth = 0.70f;
    public const float WorldPivotY = -0.30f;

    private readonly struct EllipsoidRadii
    {
        public readonly Vector3 Inv;
        public readonly Vector3 InvSq;
        public readonly Vector3 InvR4;
        public readonly float MinRadius;

        public EllipsoidRadii(float rx, float ry, float rz)
        {
            Inv = new Vector3(1f / rx, 1f / ry, 1f / rz);
            InvSq = new Vector3(1f / (rx * rx), 1f / (ry * ry), 1f / (rz * rz));
            InvR4 = new Vector3(InvSq.X * InvSq.X, InvSq.Y * InvSq.Y, InvSq.Z * InvSq.Z);
            MinRadius = MathF.Min(rx, MathF.Min(ry, rz));
        }
    }

    private readonly struct CapsuleShape
    {
        public readonly Vector3 A;
        public readonly Vector3 Ba;
        public readonly float InvDen;
        public readonly float Radius;

        public CapsuleShape(Vector3 a, Vector3 b, float radius)
        {
            A = a;
            Ba = b - a;
            float den = Vector3.Dot(Ba, Ba);
            InvDen = den <= 1e-6f ? 0f : 1f / den;
            Radius = radius;
        }
    }

    private static readonly EllipsoidRadii BosunBodyRadii = new(0.225f, 0.215f, 0.205f);
    private static readonly EllipsoidRadii BosunBellyRadii = new(0.135f, 0.145f, 0.085f);
    private static readonly EllipsoidRadii BosunHeadRadii = new(0.175f, 0.155f, 0.160f);
    private static readonly EllipsoidRadii BosunMuzzleRadii = new(0.082f, 0.055f, 0.070f);
    private static readonly EllipsoidRadii BosunFootRadii = new(0.072f, 0.048f, 0.075f);
    private static readonly EllipsoidRadii BosunCapRadii = new(0.162f, 0.022f, 0.085f);
    private static readonly Vector3 BosunBodyCenter = new(0f, -0.115f, 0f);
    private static readonly Vector3 BosunBellyCenter = new(0f, -0.095f, 0.165f);
    private static readonly Vector3 BosunFootLeftCenter = new(-0.105f, -0.335f, 0.115f);
    private static readonly Vector3 BosunFootRightCenter = new(0.105f, -0.335f, 0.115f);
    private static readonly Vector3 BosunCapEllipsoidCenter = new(0f, -0.038f, 0.105f);
    private static readonly Vector3 BosunAnchorOrigin = new(0f, -0.005f, 0.252f);
    private static readonly Vector3 BosunAnchorTorusCenter = BosunAnchorOrigin + new Vector3(0f, 0.016f, 0f);
    private static readonly CapsuleShape BosunAnchorStem =
        new(BosunAnchorOrigin + new Vector3(0f, 0.010f, 0f), BosunAnchorOrigin + new Vector3(0f, -0.122f, 0f), 0.016f);
    private static readonly CapsuleShape BosunAnchorBar =
        new(BosunAnchorOrigin + new Vector3(-0.070f, -0.050f, 0f), BosunAnchorOrigin + new Vector3(0.070f, -0.050f, 0f), 0.015f);
    private static readonly CapsuleShape BosunAnchorLeft =
        new(BosunAnchorOrigin + new Vector3(0f, -0.122f, 0f), BosunAnchorOrigin + new Vector3(-0.078f, -0.066f, 0f), 0.016f);
    private static readonly CapsuleShape BosunAnchorRight =
        new(BosunAnchorOrigin + new Vector3(0f, -0.122f, 0f), BosunAnchorOrigin + new Vector3(0.078f, -0.066f, 0f), 0.016f);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static float InverseLengthSquared(Vector3 v)
    {
        float denominator = Vector3.Dot(v, v);
        return denominator <= 1e-6f ? 0f : 1f / denominator;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float EvalEllipsoid(Vector3 p, Vector3 center, in EllipsoidRadii radii)
    {
        float dx = p.X - center.X;
        float dy = p.Y - center.Y;
        float dz = p.Z - center.Z;
        float sx = dx * radii.Inv.X;
        float sy = dy * radii.Inv.Y;
        float sz = dz * radii.Inv.Z;
        float k0 = MathF.Sqrt((sx * sx) + (sy * sy) + (sz * sz));
        if (k0 < 1e-6f)
        {
            return -radii.MinRadius;
        }

        float tx = dx * radii.InvSq.X;
        float ty = dy * radii.InvSq.Y;
        float tz = dz * radii.InvSq.Z;
        float k1 = MathF.Sqrt((tx * tx) + (ty * ty) + (tz * tz));
        return k0 * (k0 - 1f) / k1;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float EvalCapsule(Vector3 p, Vector3 a, Vector3 ba, float invDen, float radius)
    {
        Vector3 pa = p - a;
        float h = Math.Clamp(Vector3.Dot(pa, ba) * invDen, 0f, 1f);
        return (pa - (ba * h)).Length() - radius;
    }

    public static void Prepare(ref MascotSceneParams scene)
    {
        float squash = Math.Clamp(scene.Squash, -0.55f, 0.85f);
        float scaleY = 1f - (0.28f * squash);
        scene.ScaleY = MathF.Max(0.55f, scaleY);
        scene.ScaleX = 1f + (0.18f * squash);
        scene.Tilt = 0f;
        scene.Brightness = 1f;
        float time = scene.ReducedMotion ? 0f : scene.Time;
        scene.Time = time;

        float phase = scene.Candidate switch
        {
            MascotCandidateId.Portopus => 0f,
            MascotCandidateId.BeaconBuoy => 1.2f,
            MascotCandidateId.BosunCat => 2.1f,
            MascotCandidateId.HermitShell => 3.0f,
            MascotCandidateId.HarborSeal => 0.5f,
            _ => 0f,
        };

        // Anchor is fixed in X; only subtle vertical breathing moves the silhouette.
        scene.OffsetY = scene.ReducedMotion ? 0f : 0.006f * MathF.Sin((time * 1.8f) + phase);
        scene.LookX = Math.Clamp(scene.LookX, -1f, 1f);
        scene.LookY = Math.Clamp(scene.LookY, -1f, 1f);

        if (scene.State == MascotVisualState.Sleep)
        {
            scene.Brightness = scene.Candidate == MascotCandidateId.BosunCat ? 0.88f : 0.74f;
            scene.OffsetY += 0.004f;
            if (!scene.ReducedMotion)
            {
                scene.ScaleY *= 1f + (0.014f * MathF.Sin(time * 1.4f));
            }
        }
        else if (scene.State is MascotVisualState.Error or MascotVisualState.Abort)
        {
            if (scene.Candidate == MascotCandidateId.HermitShell)
            {
                scene.OffsetY -= scene.ReducedMotion ? 0.004f : 0.004f + (0.003f * MathF.Sin(time * 5f));
            }
            else if (scene.Candidate != MascotCandidateId.HarborSeal)
            {
                scene.OffsetY += scene.ReducedMotion ? 0.004f : 0.004f + (0.004f * MathF.Sin(time * 6f));
            }
        }
        else if (scene.State == MascotVisualState.Compacting)
        {
            scene.ScaleX *= scene.ReducedMotion ? 0.87f : 0.86f + (0.020f * MathF.Sin(time * 5f));
            scene.ScaleY *= 1.03f;
        }
        else if (scene.State == MascotVisualState.CacheJackpot)
        {
            scene.OffsetY -= scene.ReducedMotion ? 0.014f : 0.024f * MathF.Abs(MathF.Sin(time * 5f));
        }
        else if (scene.State == MascotVisualState.UserTyping)
        {
            scene.LookX = Math.Clamp(
                scene.LookX + (scene.ReducedMotion ? 0.35f : 0.35f + (0.15f * MathF.Sin(time * 3f))),
                -1f,
                1f);
        }
        else if (scene.State == MascotVisualState.Undo)
        {
            scene.OffsetY -= 0.010f;
            scene.LookX = Math.Clamp(scene.LookX - 0.55f, -1f, 1f);
        }
        else if (scene.State == MascotVisualState.Boop)
        {
            scene.OffsetY -= scene.ReducedMotion ? 0.012f : 0.016f * MathF.Abs(MathF.Sin(time * 6f));
        }

        if (scene.State == MascotVisualState.Idle && !scene.ReducedMotion)
        {
            float local = MascotBehavior.MicroSceneLocalTime(scene);
            switch (scene.IdleMicroScene)
            {
                case MascotBehavior.LookAroundScene:
                    scene.ScaleY *= 1f + (0.012f * MathF.Sin(time * 1.5f));
                    scene.LookX = Math.Clamp(scene.LookX + (0.95f * MathF.Sin(local * 1.45f)), -1f, 1f);
                    scene.LookY = Math.Clamp(scene.LookY + (0.20f * MathF.Sin(local * 0.9f)), -1f, 1f);
                    break;
                case MascotBehavior.CatchBubbleScene:
                {
                    MascotBehavior.CatchBubble(scene, out float bx, out float by, out _, out _, out _);
                    scene.LookX = Math.Clamp(scene.LookX + ((bx - 0.05f) * 2.4f), -1f, 1f);
                    scene.LookY = Math.Clamp(scene.LookY + ((by - 0.14f) * 2.2f), -1f, 1f);
                    scene.OffsetY += 0.004f * MathF.Sin(time * 2.6f);
                    break;
                }
                case MascotBehavior.AdjustGearScene:
                    scene.OffsetY += 0.005f * MathF.Sin(time * 3.0f);
                    break;
                default:
                {
                    float yawn = MascotBehavior.YawnAmount(scene);
                    scene.ScaleY *= 1.032f + (0.050f * yawn);
                    scene.LookY = Math.Clamp(scene.LookY - (0.22f * yawn), -1f, 1f);
                    break;
                }
            }
        }

        MascotFrameDerived derived = scene.Derived ?? new MascotFrameDerived();
        scene.Derived = derived;
        derived.Bosun.Update(scene);
        derived.IdleMicroScene = scene.IdleMicroScene;
        if (scene.State == MascotVisualState.Idle && !scene.ReducedMotion)
        {
            if (scene.IdleMicroScene == MascotBehavior.CatchBubbleScene)
            {
                MascotBehavior.CatchBubble(
                    scene,
                    out derived.IdleBubbleX,
                    out derived.IdleBubbleY,
                    out derived.IdleBubbleRadius,
                    out derived.IdleBubblePop,
                    out derived.IdleBubbleVisible);
            }

            derived.IdleGear = MascotBehavior.GearAdjust(scene);
            derived.IdleYawn = MascotBehavior.YawnAmount(scene);
        }
        else
        {
            derived.IdleBubbleVisible = false;
            derived.IdleBubblePop = 0f;
            derived.IdleGear = 0f;
            derived.IdleYawn = 0f;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float BoxBound(
        Vector3 p,
        float minX,
        float maxX,
        float minY,
        float maxY,
        float minZ,
        float maxZ)
    {
        float dx = MathF.Max(minX - p.X, p.X - maxX);
        float dy = MathF.Max(minY - p.Y, p.Y - maxY);
        float dz = MathF.Max(minZ - p.Z, p.Z - maxZ);
        return MathF.Max(dx, MathF.Max(dy, dz));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool EllipsoidMayBeat(Vector3 p, Vector3 center, in EllipsoidRadii radii, float distance)
    {
        float dx = p.X - center.X;
        float dy = p.Y - center.Y;
        float dz = p.Z - center.Z;
        float qx2 = dx * dx;
        float qy2 = dy * dy;
        float qz2 = dz * dz;
        float r2 = (qx2 * radii.InvSq.X) + (qy2 * radii.InvSq.Y) + (qz2 * radii.InvSq.Z);
        if (distance <= 0f)
        {
            return r2 <= 1.01f;
        }

        if (r2 <= 1f)
        {
            return true;
        }

        // Compare the squared ellipsoid distance against the current step
        // without the second sqrt; the 0.004 margin and 0.2% slack absorb
        // reciprocal rounding so a skipped ellipsoid is always farther.
        float s2 = (qx2 * radii.InvR4.X) + (qy2 * radii.InvR4.Y) + (qz2 * radii.InvR4.Z);
        float k0 = MathF.Sqrt(r2);
        float delta = k0 - 1f;
        float lhs = r2 * delta * delta;
        float rhs = (distance + 0.004f) * (distance + 0.004f) * s2;
        return lhs < rhs * 1.002f;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector3 ToModel(Vector3 p, MascotSceneParams scene) =>
        ToModelRef(p, ref scene);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Vector3 ToModelRef(Vector3 p, ref MascotSceneParams scene)
    {
        Vector3 q = p;
        q.Y += scene.OffsetY;
        q.X += (q.Y - WorldPivotY) * scene.Tilt;
        q.X /= scene.ScaleX;
        q.Y = ((q.Y - WorldPivotY) / scene.ScaleY) + WorldPivotY;
        return q;
    }

    public static float Map(Vector3 p, MascotSceneParams scene, out int material) =>
        MapCore(p, ref scene, out material);

    internal static float MapRef(Vector3 p, ref MascotSceneParams scene, out int material) =>
        MapCore(p, ref scene, out material);

    private static float MapCore(Vector3 p, ref MascotSceneParams scene, out int material)
    {
        switch (scene.Candidate)
        {
            case MascotCandidateId.Portopus:
                return MapPortopus(p, ref scene, out material);
            case MascotCandidateId.BeaconBuoy:
                return MapBeacon(p, ref scene, out material);
            case MascotCandidateId.BosunCat:
                return MapBosunCat(p, ref scene, out material);
            case MascotCandidateId.HermitShell:
                return MapHermitShell(p, ref scene, out material);
            case MascotCandidateId.HarborSeal:
                return MapSeal(p, ref scene, out material);
        }

        return MapSeal(p, ref scene, out material);
    }

    public static Vector3 BaseColor(int material, MascotSceneParams scene) => material switch
    {
        MascotMaterial.Fur => new Vector3(0.42f, 0.56f, 0.68f),
        MascotMaterial.Belly => new Vector3(0.86f, 0.89f, 0.86f),
        MascotMaterial.Leather => new Vector3(0.90f, 0.54f, 0.10f),
        MascotMaterial.Gold => new Vector3(1.00f, 0.76f, 0.22f),
        MascotMaterial.Brass => new Vector3(0.82f, 0.56f, 0.18f),
        MascotMaterial.Glass => new Vector3(0.02f, 0.07f, 0.12f),
        MascotMaterial.Metal => new Vector3(0.56f, 0.65f, 0.74f),
        MascotMaterial.Tentacle => new Vector3(0.68f, 0.22f, 0.24f),
        MascotMaterial.Tentacle2 => new Vector3(0.99f, 0.56f, 0.20f),
        MascotMaterial.Lamp => scene.State switch
        {
            MascotVisualState.Sleep => new Vector3(0.62f, 0.45f, 0.20f),
            MascotVisualState.Reconnecting or MascotVisualState.Error or MascotVisualState.Abort => new Vector3(1f, 0.20f, 0.16f),
            MascotVisualState.CacheJackpot => new Vector3(1f, 0.88f, 0.42f),
            MascotVisualState.Approval or MascotVisualState.Compacting => new Vector3(1f, 0.72f, 0.28f),
            _ => scene.CacheHitRatio > MascotPalette.CacheBoostThreshold
                ? new Vector3(1f, 0.86f, 0.42f)
                : new Vector3(1f, 0.76f, 0.34f),
        },
        MascotMaterial.Tower => new Vector3(0.88f, 0.90f, 0.91f),
        MascotMaterial.TowerStripe => new Vector3(0.86f, 0.22f, 0.18f),
        MascotMaterial.Base => new Vector3(0.42f, 0.13f, 0.16f),
        MascotMaterial.Helmet => new Vector3(0.08f, 0.21f, 0.27f),
        MascotMaterial.HelmetRim => new Vector3(0.18f, 0.62f, 0.76f),
        MascotMaterial.CatFur => new Vector3(0.94f, 0.54f, 0.18f),
        MascotMaterial.CatBelly => new Vector3(0.99f, 0.92f, 0.78f),
        MascotMaterial.Cap => scene.State == MascotVisualState.Sleep
            ? new Vector3(0.20f, 0.36f, 0.64f)
            : new Vector3(0.09f, 0.16f, 0.32f),
        MascotMaterial.Shell => HermitHidden(scene)
            ? new Vector3(0.21f, 0.15f, 0.13f)
            : new Vector3(0.74f, 0.41f, 0.20f),
        MascotMaterial.ShellRidge => HermitHidden(scene)
            ? new Vector3(0.33f, 0.26f, 0.22f)
            : new Vector3(0.98f, 0.84f, 0.60f),
        MascotMaterial.ShellGroove => HermitHidden(scene)
            ? new Vector3(0.08f, 0.06f, 0.07f)
            : new Vector3(0.24f, 0.13f, 0.09f),
        MascotMaterial.ShellOpening => new Vector3(0.04f, 0.03f, 0.04f),
        MascotMaterial.Face => HermitHidden(scene)
            ? new Vector3(0.80f, 0.68f, 0.54f)
            : new Vector3(0.99f, 0.88f, 0.72f),
        MascotMaterial.Claw => new Vector3(0.93f, 0.38f, 0.22f),
        MascotMaterial.ClawTip => new Vector3(0.99f, 0.68f, 0.42f),
        MascotMaterial.EyeStalk => new Vector3(0.94f, 0.76f, 0.46f),
        MascotMaterial.EyeGlow => scene.State switch
        {
            MascotVisualState.Approval => new Vector3(1f, 0.68f, 0.20f),
            MascotVisualState.Reconnecting or MascotVisualState.Error or MascotVisualState.Abort => new Vector3(1f, 0.27f, 0.24f),
            MascotVisualState.Sleep => new Vector3(0.55f, 0.62f, 0.70f),
            _ => new Vector3(0.78f, 0.97f, 1f),
        },
        MascotMaterial.Orbiter => new Vector3(0.47f, 0.86f, 0.98f),
        MascotMaterial.Drone => new Vector3(1.00f, 0.70f, 0.18f),
        MascotMaterial.Nose => new Vector3(0.08f, 0.06f, 0.09f),
        _ => new Vector3(0.5f, 0.5f, 0.5f),
    };

    private static bool HermitHidden(MascotSceneParams scene) =>
        scene.Candidate == MascotCandidateId.HermitShell
        && (scene.State is MascotVisualState.Approval
            or MascotVisualState.Error
            or MascotVisualState.Abort);

    public static bool IsEmissive(int material) =>
        material is MascotMaterial.Lamp or MascotMaterial.EyeGlow or MascotMaterial.Orbiter or MascotMaterial.Drone;

    public static float Gloss(int material) => material switch
    {
        MascotMaterial.Glass => 64f,
        MascotMaterial.Helmet => 54f,
        MascotMaterial.HelmetRim => 50f,
        MascotMaterial.Shell => 48f,
        MascotMaterial.ShellRidge => 42f,
        MascotMaterial.ShellGroove => 16f,
        MascotMaterial.Gold => 42f,
        MascotMaterial.Brass => 44f,
        MascotMaterial.Metal => 36f,
        MascotMaterial.Drone => 36f,
        MascotMaterial.Tentacle or MascotMaterial.Tentacle2 => 28f,
        MascotMaterial.Claw => 28f,
        MascotMaterial.Lamp => 30f,
        MascotMaterial.Nose => 30f,
        MascotMaterial.ShellOpening => 20f,
        MascotMaterial.Face => 14f,
        MascotMaterial.Leather => 12f,
        MascotMaterial.Belly or MascotMaterial.CatBelly => 9f,
        _ => 7f,
    };

    public static float SpecularStrength(int material) => material switch
    {
        MascotMaterial.Glass => 1.05f,
        MascotMaterial.Helmet => 1.0f,
        MascotMaterial.HelmetRim => 0.9f,
        MascotMaterial.Shell => 0.98f,
        MascotMaterial.ShellRidge => 0.85f,
        MascotMaterial.ShellGroove => 0.25f,
        MascotMaterial.ClawTip => 0.4f,
        MascotMaterial.Gold => 0.9f,
        MascotMaterial.Brass => 0.86f,
        MascotMaterial.Drone => 0.8f,
        MascotMaterial.Metal => 0.7f,
        MascotMaterial.Tentacle or MascotMaterial.Tentacle2 => 0.55f,
        MascotMaterial.Lamp => 0.8f,
        MascotMaterial.Claw => 0.4f,
        MascotMaterial.Nose => 0.55f,
        MascotMaterial.ShellOpening => 0.30f,
        MascotMaterial.Leather => 0.22f,
        MascotMaterial.Face => 0.22f,
        MascotMaterial.Belly or MascotMaterial.CatBelly => 0.18f,
        _ => 0.16f,
    };

    public const float SealAbortTilt = 0.28f;
    public const float SealAbortPivotY = -0.100f;
    public const float SealAbortDive = 0.150f;

    public static Vector3 SealAbortQuery(Vector3 modelPoint, MascotSceneParams scene)
    {
        Vector3 q = SdfMath.RotateZ(modelPoint, new Vector3(0f, SealAbortPivotY, 0f), SealAbortTilt);
        q.Y += SealAbortDive + (scene.ReducedMotion ? 0f : 0.012f * MathF.Sin(scene.Time * 5f));
        return q;
    }

    public const float HermitShellPivotY = 0.100f;
    public const float HermitShellTiltBase = 0.349f;

    public static float HermitShellTilt(MascotSceneParams scene) =>
        HermitShellTiltBase + (scene.ReducedMotion ? 0f : 0.015f * MathF.Sin(scene.Time * 1.2f));

    public static Vector3 HermitShellLocal(Vector3 modelPoint, MascotSceneParams scene) =>
        SdfMath.RotateZ(modelPoint, new Vector3(0f, HermitShellPivotY, 0f), HermitShellTilt(scene));

    private static float MapSeal(Vector3 p, ref MascotSceneParams scene, out int material)
    {
        Vector3 q = ToModel(p, scene);
        float time = scene.Time;
        bool abort = scene.State == MascotVisualState.Abort;
        bool approval = scene.State == MascotVisualState.Approval;
        if (abort)
        {
            q = SealAbortQuery(q, scene);
        }

        Vector3 headOffset = new(scene.LookX * 0.036f, scene.LookY * 0.016f, 0f);
        Vector3 headCenter = new Vector3(0f, 0.100f, 0.04f) + headOffset;
        Vector3 muzzleCenter = new Vector3(0f, 0.067f, 0.205f) + (headOffset * 0.70f);
        float flipperWave = scene.ReducedMotion ? 0f : 0.012f * MathF.Sin((time * 2.2f) + 0.5f);
        float tailWave = scene.ReducedMotion ? 0f : 0.012f * MathF.Sin((time * 2.8f) + 0.4f);
        float gear = MascotBehavior.GearAdjust(scene);
        float harnessReach = gear > 0f ? 0.115f * gear : 0f;

        float d = SdfMath.Ellipsoid(q, new Vector3(0f, -0.130f, 0f), new Vector3(0.30f, 0.248f, 0.225f));
        int mat = MascotMaterial.Fur;
        SdfMath.SmoothUnion(
            ref d,
            ref mat,
            SdfMath.Ellipsoid(q, new Vector3(0f, -0.095f, 0.155f), new Vector3(0.19f, 0.170f, 0.09f)),
            MascotMaterial.Belly,
            0.025f);
        SdfMath.SmoothUnion(
            ref d,
            ref mat,
            SdfMath.Ellipsoid(q, headCenter, new Vector3(0.19f, 0.17f, 0.175f)),
            MascotMaterial.Fur,
            0.035f);
        SdfMath.SmoothUnion(
            ref d,
            ref mat,
            SdfMath.Ellipsoid(q, muzzleCenter, new Vector3(0.108f, 0.068f, 0.09f)),
            MascotMaterial.Belly,
            0.022f);
        SdfMath.Union(
            ref d,
            ref mat,
            SdfMath.Ellipsoid(q, new Vector3(0f, 0.087f, 0.288f) + (headOffset * 0.70f), new Vector3(0.028f, 0.019f, 0.024f)),
            MascotMaterial.Nose);

        // Left flipper (viewer's left) rests low, sweeps, and reaches the harness while adjusting.
        SdfMath.Union(
            ref d,
            ref mat,
            SdfMath.Capsule(
                q,
                new Vector3(-0.245f, -0.13f, 0.035f),
                new Vector3(-0.385f, -0.20f + flipperWave + (harnessReach * 0.4f), 0.05f),
                0.058f),
            MascotMaterial.Fur);
        SdfMath.Union(
            ref d,
            ref mat,
            SdfMath.Capsule(
                q,
                new Vector3(-0.375f, -0.20f + flipperWave + (harnessReach * 0.4f), 0.05f),
                new Vector3(-0.435f, -0.145f + flipperWave + harnessReach, 0.06f),
                0.038f),
            MascotMaterial.Belly);

        // Right flipper raises on Approval to present the stamp.
        if (approval)
        {
            SdfMath.Union(
                ref d,
                ref mat,
                SdfMath.Capsule(
                    q,
                    new Vector3(0.245f, -0.12f, 0.04f),
                    new Vector3(0.375f, 0.035f, 0.095f),
                    0.056f),
                MascotMaterial.Fur);
            SdfMath.Union(
                ref d,
                ref mat,
                SdfMath.Capsule(
                    q,
                    new Vector3(0.375f, 0.035f, 0.095f),
                    new Vector3(0.405f, 0.105f, 0.115f),
                    0.038f),
                MascotMaterial.Belly);
        }
        else
        {
            SdfMath.Union(
                ref d,
                ref mat,
                SdfMath.Capsule(
                    q,
                    new Vector3(0.245f, -0.13f, 0.035f),
                    new Vector3(0.385f, -0.20f - flipperWave, 0.05f),
                    0.058f),
                MascotMaterial.Fur);
            SdfMath.Union(
                ref d,
                ref mat,
                SdfMath.Capsule(
                    q,
                    new Vector3(0.375f, -0.20f - flipperWave, 0.05f),
                    new Vector3(0.435f, -0.145f - flipperWave, 0.06f),
                    0.038f),
                MascotMaterial.Belly);
        }

        // Forked tail flukes curl to one side for a clear silhouette.
        Vector3 tailBase = new(0.18f, -0.300f, -0.09f);
        Vector3 tailMid = new(0.34f, -0.285f + (tailWave * 0.4f), -0.06f);
        SdfMath.Union(ref d, ref mat, SdfMath.Capsule(q, tailBase, tailMid, 0.060f), MascotMaterial.Fur);
        SdfMath.Union(
            ref d,
            ref mat,
            SdfMath.Capsule(q, tailMid, new Vector3(0.47f, -0.245f + tailWave, -0.05f), 0.045f),
            MascotMaterial.Fur);
        SdfMath.Union(
            ref d,
            ref mat,
            SdfMath.Capsule(q, tailMid, new Vector3(0.47f, -0.325f + (tailWave * 0.5f), -0.05f), 0.040f),
            MascotMaterial.Fur);

        // Amber harbor harness belt with a brass ring and buckle.
        SdfMath.Union(
            ref d,
            ref mat,
            SdfMath.Capsule(
                q,
                new Vector3(-0.245f, -0.080f, 0.115f),
                new Vector3(0f, -0.092f, 0.224f),
                0.027f),
            MascotMaterial.Leather);
        SdfMath.Union(
            ref d,
            ref mat,
            SdfMath.Capsule(
                q,
                new Vector3(0f, -0.092f, 0.224f),
                new Vector3(0.245f, -0.080f, 0.115f),
                0.027f),
            MascotMaterial.Leather);
        SdfMath.Union(
            ref d,
            ref mat,
            SdfMath.Capsule(
                q,
                new Vector3(-0.16f, -0.015f, 0.185f),
                new Vector3(0.16f, -0.025f, 0.245f),
                0.024f),
            MascotMaterial.Leather);
        SdfMath.Union(
            ref d,
            ref mat,
            SdfMath.TorusZ(q, new Vector3(0.165f, -0.032f, 0.252f), 0.052f, 0.016f),
            MascotMaterial.Brass);
        SdfMath.Union(
            ref d,
            ref mat,
            SdfMath.Ellipsoid(q, new Vector3(0f, -0.094f, 0.238f), new Vector3(0.034f, 0.030f, 0.020f)),
            MascotMaterial.Gold);

        material = mat;
        return d;
    }

    public static void PortopusTentacle(
        int index,
        MascotSceneParams scene,
        out Vector3 start,
        out Vector3 mid,
        out Vector3 tip,
        out Vector3 curl,
        out Vector3 drone)
    {
        float time = scene.Time;
        bool sleep = scene.State == MascotVisualState.Sleep;
        bool gearAdjust = MascotBehavior.IsIdleMicro(scene, MascotBehavior.AdjustGearScene);
        bool catchBubble = MascotBehavior.IsIdleMicro(scene, MascotBehavior.CatchBubbleScene);
        float toolLift = Math.Clamp(scene.ActiveTools, 0, 6) * 0.011f;
        float baseX = -0.155f + (index * 0.0442857f);
        float phase = (index * 0.78f) + (time * (1.5f + ((index % 3) * 0.18f)));
        float swayScale = sleep ? 0.35f : 1f;
        float swayX = scene.ReducedMotion ? 0f : MathF.Sin(phase) * 0.038f * swayScale;
        float swayCoil = scene.ReducedMotion ? 0f : MathF.Cos(phase) * 0.024f * swayScale;
        start = new Vector3(baseX, -0.148f, 0.040f + ((index & 1) * 0.030f));
        if (gearAdjust && (index == 2 || index == 5))
        {
            int side = index == 2 ? -1 : 1;
            float tap = scene.ReducedMotion ? 0f : 0.012f * MathF.Sin((time * 6f) + index);
            mid = new Vector3(side * 0.300f, -0.190f, 0.100f);
            tip = new Vector3(side * 0.228f, 0.005f + tap, 0.170f);
        }
        else if (catchBubble && index == 7)
        {
            mid = new Vector3(0.290f, -0.215f, 0.105f);
            tip = new Vector3(0.225f, 0.040f, 0.175f);
        }
        else if (sleep)
        {
            mid = new Vector3(
                baseX * 1.18f,
                -0.235f + swayCoil,
                0.060f + (MathF.Cos(phase) * 0.025f));
            tip = new Vector3(
                baseX * 1.45f,
                -0.318f + swayCoil,
                0.050f + (MathF.Sin(phase) * 0.030f));
        }
        else
        {
            float spread = baseX * 2.25f;
            float reach = (index & 1) == 0 ? 1.06f : 0.92f;
            mid = new Vector3(
                (spread * 0.60f) + (swayX * 0.55f),
                -0.240f - (toolLift * 0.45f) + (swayCoil * 0.5f),
                0.095f + (scene.ReducedMotion ? 0f : MathF.Cos(phase) * 0.035f));
            tip = new Vector3(
                (spread * reach) + (scene.ReducedMotion ? 0f : MathF.Sin(phase + 1.15f) * 0.045f),
                -0.342f + (toolLift * 0.35f) + (scene.ReducedMotion ? 0f : MathF.Cos(phase + 1.15f) * 0.022f),
                0.085f + (scene.ReducedMotion ? 0f : MathF.Sin(phase) * 0.040f));
        }

        tip.X = Math.Clamp(tip.X, -0.500f, 0.500f);
        tip.Y = Math.Clamp(tip.Y, -0.372f, 0.080f);

        float curlSign = tip.X > 0.025f ? 1f : tip.X < -0.025f ? -1f : (index < 4 ? -1f : 1f);
        float curlLift = sleep ? 0.020f : 0.052f;
        curl = new Vector3(
            Math.Clamp(tip.X + (curlSign * (sleep ? 0.010f : 0.026f)), -0.520f, 0.520f),
            Math.Clamp(tip.Y + curlLift, -0.365f, 0.150f),
            tip.Z + 0.012f);
        drone = new Vector3(curl.X, curl.Y + (sleep ? 0.050f : 0.075f), curl.Z + 0.055f);
    }

    private static float MapPortopus(Vector3 p, ref MascotSceneParams scene, out int material)
    {
        Vector3 q = ToModel(p, scene);
        bool gearAdjust = MascotBehavior.IsIdleMicro(scene, MascotBehavior.AdjustGearScene);
        float gear = MascotBehavior.GearAdjust(scene);

        float d = SdfMath.Ellipsoid(q, new Vector3(0f, 0.070f, 0.005f), new Vector3(0.262f, 0.228f, 0.232f));
        int mat = MascotMaterial.Helmet;

        // Deep glass face with a brass porthole accent and cyan helmet rim.
        SdfMath.Union(
            ref d,
            ref mat,
            SdfMath.Ellipsoid(q, new Vector3(0f, 0.070f, 0.175f), new Vector3(0.155f, 0.130f, 0.085f)),
            MascotMaterial.Glass);
        SdfMath.Union(
            ref d,
            ref mat,
            SdfMath.TorusZ(q, new Vector3(0f, 0.070f, 0.185f), 0.174f, 0.028f),
            MascotMaterial.Brass);
        SdfMath.Union(
            ref d,
            ref mat,
            SdfMath.TorusZ(q, new Vector3(0f, 0.070f, 0.200f), 0.148f, 0.011f),
            MascotMaterial.Gold);
        SdfMath.Union(
            ref d,
            ref mat,
            SdfMath.TorusZ(q, new Vector3(0f, 0.070f, 0.145f), 0.232f, 0.018f),
            MascotMaterial.HelmetRim);

        for (int i = 0; i < 8; i++)
        {
            float angle = (i * 0.7853982f) + 0.3926991f;
            Vector3 bolt = new(
                MathF.Cos(angle) * 0.176f,
                0.070f + (MathF.Sin(angle) * 0.176f),
                0.205f);
            SdfMath.Union(ref d, ref mat, SdfMath.Sphere(q, bolt, 0.016f), MascotMaterial.Gold);
        }

        // Side valves and the top valve knob (the knob lifts during the gear micro scene).
        for (int side = -1; side <= 1; side += 2)
        {
            SdfMath.Union(
                ref d,
                ref mat,
                SdfMath.Sphere(q, new Vector3(side * 0.270f, 0.070f, 0.012f), 0.032f),
                MascotMaterial.Metal);
            SdfMath.Union(
                ref d,
                ref mat,
                SdfMath.Sphere(q, new Vector3(side * 0.287f, 0.070f, 0.016f), 0.017f),
                MascotMaterial.Gold);
        }

        float knobLift = gearAdjust ? 0.024f * gear : 0f;
        SdfMath.Union(
            ref d,
            ref mat,
            SdfMath.CylinderY(q, new Vector3(0f, 0.298f + (knobLift * 0.5f), 0.005f), 0.014f, 0.016f),
            MascotMaterial.Metal);
        SdfMath.Union(
            ref d,
            ref mat,
            SdfMath.Sphere(q, new Vector3(0f, 0.314f + knobLift, 0.005f), 0.020f),
            MascotMaterial.Gold);

        // Heavy collar into the mantle.
        SdfMath.Union(
            ref d,
            ref mat,
            SdfMath.CylinderY(q, new Vector3(0f, -0.120f, 0.005f), 0.165f, 0.030f),
            MascotMaterial.Metal);
        SdfMath.Union(
            ref d,
            ref mat,
            SdfMath.CylinderY(q, new Vector3(0f, -0.100f, 0.005f), 0.172f, 0.011f),
            MascotMaterial.Gold);

        int drones = scene.State == MascotVisualState.Subagents
            ? Math.Clamp(scene.ActiveSubagents, 0, 8)
            : 0;
        for (int i = 0; i < 8; i++)
        {
            PortopusTentacle(i, scene, out Vector3 start, out Vector3 mid, out Vector3 tip, out Vector3 curl, out Vector3 dronePos);
            int tentacleMat = (i & 1) == 0 ? MascotMaterial.Tentacle : MascotMaterial.Tentacle2;
            SdfMath.Union(ref d, ref mat, SdfMath.Capsule(q, start, mid, 0.030f), tentacleMat);
            SdfMath.Union(ref d, ref mat, SdfMath.Capsule(q, mid, tip, 0.027f), tentacleMat);
            SdfMath.Union(ref d, ref mat, SdfMath.Capsule(q, tip, curl, 0.023f), tentacleMat);
            SdfMath.Union(ref d, ref mat, SdfMath.Sphere(q, curl, 0.022f), tentacleMat);

            if (i < drones)
            {
                SdfMath.Union(ref d, ref mat, SdfMath.Sphere(q, dronePos, 0.043f), MascotMaterial.Drone);
            }
        }

        material = mat;
        return d;
    }

    private static float MapBeacon(Vector3 p, ref MascotSceneParams scene, out int material)
    {
        Vector3 q = ToModel(p, scene);
        float time = scene.Time;
        float gear = MascotBehavior.GearAdjust(scene);

        float d = SdfMath.CylinderY(q, new Vector3(0f, -0.314f, 0f), 0.195f, 0.058f);
        int mat = MascotMaterial.Base;
        SdfMath.Union(ref d, ref mat, SdfMath.CylinderY(q, new Vector3(0f, -0.336f, 0f), 0.199f, 0.016f), MascotMaterial.TowerStripe);
        SdfMath.Union(ref d, ref mat, SdfMath.CylinderY(q, new Vector3(0f, -0.258f, 0f), 0.202f, 0.013f), MascotMaterial.Metal);
        for (int side = -1; side <= 1; side += 2)
        {
            SdfMath.Union(
                ref d,
                ref mat,
                SdfMath.Sphere(q, new Vector3(side * 0.125f, -0.305f, 0.178f), 0.016f),
                MascotMaterial.Gold);
        }

        // Tapered architectural tower with red bands and two dark windows.
        SdfMath.Union(ref d, ref mat, SdfMath.CylinderY(q, new Vector3(0f, -0.140f, 0f), 0.142f, 0.105f), MascotMaterial.Tower);
        SdfMath.Union(ref d, ref mat, SdfMath.CylinderY(q, new Vector3(0f, -0.095f, 0f), 0.148f, 0.022f), MascotMaterial.TowerStripe);
        SdfMath.Union(ref d, ref mat, SdfMath.CylinderY(q, new Vector3(0f, 0.010f, 0f), 0.102f, 0.080f), MascotMaterial.Tower);
        SdfMath.Union(ref d, ref mat, SdfMath.CylinderY(q, new Vector3(0f, 0.045f, 0f), 0.108f, 0.016f), MascotMaterial.TowerStripe);
        SdfMath.Union(ref d, ref mat, SdfMath.CylinderY(q, new Vector3(0f, 0.105f, 0f), 0.072f, 0.036f), MascotMaterial.Tower);
        SdfMath.Union(
            ref d,
            ref mat,
            SdfMath.Ellipsoid(q, new Vector3(0f, -0.155f, 0.128f), new Vector3(0.034f, 0.058f, 0.022f)),
            MascotMaterial.Glass);
        SdfMath.Union(
            ref d,
            ref mat,
            SdfMath.Ellipsoid(q, new Vector3(0f, 0.010f, 0.094f), new Vector3(0.024f, 0.042f, 0.022f)),
            MascotMaterial.Glass);

        // Gallery deck and railing.
        SdfMath.Union(ref d, ref mat, SdfMath.CylinderY(q, new Vector3(0f, 0.148f, 0f), 0.132f, 0.012f), MascotMaterial.Metal);
        SdfMath.Union(ref d, ref mat, SdfMath.TorusY(q, new Vector3(0f, 0.174f, 0f), 0.120f, 0.008f), MascotMaterial.Brass);
        for (int i = 0; i < 4; i++)
        {
            float angle = (i * 1.5707964f) + 0.7853982f;
            Vector3 post = new(MathF.Cos(angle) * 0.120f, 0f, MathF.Sin(angle) * 0.120f);
            SdfMath.Union(
                ref d,
                ref mat,
                SdfMath.Capsule(q, post + new Vector3(0f, 0.160f, 0f), post + new Vector3(0f, 0.176f, 0f), 0.007f),
                MascotMaterial.Brass);
        }

        // Lantern room with a large warm Fresnel lens and brass ribs.
        SdfMath.Union(ref d, ref mat, SdfMath.CylinderY(q, new Vector3(0f, 0.176f, 0f), 0.098f, 0.012f), MascotMaterial.Metal);
        SdfMath.Union(
            ref d,
            ref mat,
            SdfMath.Ellipsoid(q, new Vector3(0f, 0.216f, 0.008f), new Vector3(0.092f, 0.090f, 0.092f)),
            MascotMaterial.Lamp);
        for (int side = -1; side <= 1; side += 2)
        {
            SdfMath.Union(
                ref d,
                ref mat,
                SdfMath.Capsule(
                    q,
                    new Vector3(side * 0.068f, 0.160f, 0.058f),
                    new Vector3(side * 0.060f, 0.296f, 0.048f),
                    0.009f),
                MascotMaterial.Brass);
        }

        SdfMath.Union(ref d, ref mat, SdfMath.CylinderY(q, new Vector3(0f, 0.302f, 0f), 0.102f, 0.009f), MascotMaterial.Brass);

        float roofWobble = gear > 0f ? 0.14f * (gear - 0.5f) : 0f;
        Vector3 roofCenter = new(0f, 0.318f, 0f);
        Vector3 rq = SdfMath.RotateZ(q, roofCenter, roofWobble);
        SdfMath.Union(ref d, ref mat, SdfMath.CylinderY(rq, new Vector3(0f, -0.004f, 0f), 0.094f, 0.010f), MascotMaterial.TowerStripe);
        SdfMath.Union(ref d, ref mat, SdfMath.CylinderY(rq, new Vector3(0f, 0.008f, 0f), 0.052f, 0.007f), MascotMaterial.TowerStripe);
        SdfMath.Union(ref d, ref mat, SdfMath.Sphere(rq, new Vector3(0f, 0.014f, 0f), 0.006f), MascotMaterial.Gold);

        material = mat;
        return d;
    }

    private static readonly float BosunSleepCapCos = MathF.Cos(0.24f);
    private static readonly float BosunSleepCapSin = MathF.Sin(0.24f);

    private static float MapBosunCat(Vector3 p, ref MascotSceneParams scene, out int material)
    {
        Vector3 q = ToModelRef(p, ref scene);
        MascotFrameDerived derived = scene.Derived ?? new MascotFrameDerived();
        BosunFrame f = derived.Bosun;

        if (!f.Sleep)
        {
            Vector3 headCenter = f.HeadCenter;
            Vector3 muzzleCenter = f.MuzzleCenter;

            float d = EvalEllipsoid(q, BosunBodyCenter, BosunBodyRadii);
            int mat = MascotMaterial.CatFur;
            if (EllipsoidMayBeat(q, BosunBellyCenter, BosunBellyRadii, d))
            {
                SdfMath.Union(
                    ref d,
                    ref mat,
                    EvalEllipsoid(q, BosunBellyCenter, BosunBellyRadii),
                    MascotMaterial.CatBelly);
            }

            // Conservative bounds: a group whose bounding volume cannot beat
            // the current minimum distance contributes nothing, so skip its
            // primitives. Bounds carry a margin and never cut a real hit.
            if (EllipsoidMayBeat(q, headCenter, BosunHeadRadii, d))
            {
                SdfMath.Union(
                    ref d,
                    ref mat,
                    EvalEllipsoid(q, headCenter, BosunHeadRadii),
                    MascotMaterial.CatFur);
            }

            if (EllipsoidMayBeat(q, muzzleCenter, BosunMuzzleRadii, d))
            {
                SdfMath.Union(
                    ref d,
                    ref mat,
                    EvalEllipsoid(q, muzzleCenter, BosunMuzzleRadii),
                    MascotMaterial.CatBelly);
            }

            if (EllipsoidMayBeat(q, BosunFootLeftCenter, BosunFootRadii, d))
            {
                SdfMath.Union(
                    ref d,
                    ref mat,
                    EvalEllipsoid(q, BosunFootLeftCenter, BosunFootRadii),
                    MascotMaterial.CatBelly);
            }

            if (EllipsoidMayBeat(q, BosunFootRightCenter, BosunFootRadii, d))
            {
                SdfMath.Union(
                    ref d,
                    ref mat,
                    EvalEllipsoid(q, BosunFootRightCenter, BosunFootRadii),
                    MascotMaterial.CatBelly);
            }

            if (BoxBound(q, -0.242f, 0.242f, 0.150f, 0.330f, -0.040f, 0.080f) < d + 0.002f)
            {
                SdfMath.Union(ref d, ref mat, EvalCapsule(q, f.EarBaseLeft, f.EarOuterLeftBa, f.EarOuterLeftInvDen, 0.036f), MascotMaterial.CatFur);
                SdfMath.Union(ref d, ref mat, EvalCapsule(q, f.EarInnerBaseLeft, f.EarInnerLeftBa, f.EarInnerLeftInvDen, 0.018f), MascotMaterial.CatBelly);
                SdfMath.Union(ref d, ref mat, EvalCapsule(q, f.EarBaseRight, f.EarOuterRightBa, f.EarOuterRightInvDen, 0.036f), MascotMaterial.CatFur);
                SdfMath.Union(ref d, ref mat, EvalCapsule(q, f.EarInnerBaseRight, f.EarInnerRightBa, f.EarInnerRightInvDen, 0.018f), MascotMaterial.CatBelly);
            }

            if (BoxBound(q, 0.135f, 0.385f, -0.275f, 0.100f, -0.100f, 0.065f) < d + 0.002f)
            {
                SdfMath.Union(ref d, ref mat, EvalCapsule(q, f.TailBase, f.Tail1Ba, f.Tail1InvDen, 0.044f), MascotMaterial.CatFur);
                SdfMath.Union(ref d, ref mat, EvalCapsule(q, f.TailMid, f.Tail2Ba, f.Tail2InvDen, 0.036f), MascotMaterial.CatFur);
                SdfMath.Union(ref d, ref mat, EvalCapsule(q, f.TailUp, f.Tail3Ba, f.Tail3InvDen, 0.028f), MascotMaterial.CatFur);
                SdfMath.Union(ref d, ref mat, SdfMath.Sphere(q, f.TailTip, 0.028f), MascotMaterial.CatBelly);
            }

            // Tilted captain cap; lifts and rocks while adjusting.
            Vector3 cq = SdfMath.RotateZ(q, f.CapCenter, f.CapCos, f.CapSin);
            if (BoxBound(cq, -0.132f, 0.132f, -0.036f, 0.036f, -0.132f, 0.132f) < d + 0.002f)
            {
                SdfMath.Union(ref d, ref mat, SdfMath.CylinderY(cq, Vector3.Zero, 0.132f, 0.036f), MascotMaterial.Cap);
            }

            SdfMath.Union(
                ref d,
                ref mat,
                EvalEllipsoid(cq, BosunCapEllipsoidCenter, BosunCapRadii),
                MascotMaterial.Cap);

            if (BoxBound(cq, -0.136f, 0.136f, -0.040f, 0.028f, -0.136f, 0.160f) < d + 0.002f)
            {
                SdfMath.Union(ref d, ref mat, SdfMath.CylinderY(cq, new Vector3(0f, -0.030f, 0f), 0.136f, 0.010f), MascotMaterial.Gold);
                SdfMath.Union(ref d, ref mat, SdfMath.Sphere(cq, new Vector3(0f, 0.004f, 0.136f), 0.024f), MascotMaterial.Gold);
            }

            // Gold anchor on the cream chest.
            if (BoxBound(q, -0.105f, 0.105f, -0.155f, 0.065f, 0.230f, 0.275f) < d + 0.002f)
            {
                SdfMath.Union(ref d, ref mat, SdfMath.TorusZ(q, BosunAnchorTorusCenter, 0.032f, 0.011f), MascotMaterial.Gold);
                SdfMath.Union(
                    ref d,
                    ref mat,
                    EvalCapsule(q, BosunAnchorStem.A, BosunAnchorStem.Ba, BosunAnchorStem.InvDen, BosunAnchorStem.Radius),
                    MascotMaterial.Gold);
                SdfMath.Union(
                    ref d,
                    ref mat,
                    EvalCapsule(q, BosunAnchorBar.A, BosunAnchorBar.Ba, BosunAnchorBar.InvDen, BosunAnchorBar.Radius),
                    MascotMaterial.Gold);
                SdfMath.Union(
                    ref d,
                    ref mat,
                    EvalCapsule(q, BosunAnchorLeft.A, BosunAnchorLeft.Ba, BosunAnchorLeft.InvDen, BosunAnchorLeft.Radius),
                    MascotMaterial.Gold);
                SdfMath.Union(
                    ref d,
                    ref mat,
                    EvalCapsule(q, BosunAnchorRight.A, BosunAnchorRight.Ba, BosunAnchorRight.InvDen, BosunAnchorRight.Radius),
                    MascotMaterial.Gold);
            }

            material = mat;
            return d;
        }

        // Compact tucked sleeping ball resting on the waterline.
        {
            float d = SdfMath.Ellipsoid(q, new Vector3(0f, -0.205f, 0f), new Vector3(0.255f, 0.175f, 0.215f));
            int mat = MascotMaterial.CatFur;
            SdfMath.Union(
                ref d,
                ref mat,
                SdfMath.Ellipsoid(q, new Vector3(0f, -0.225f, 0.150f), new Vector3(0.165f, 0.105f, 0.075f)),
                MascotMaterial.CatBelly);
            SdfMath.SmoothUnion(
                ref d,
                ref mat,
                SdfMath.Ellipsoid(q, new Vector3(0f, -0.105f, 0.135f), new Vector3(0.145f, 0.135f, 0.130f)),
                MascotMaterial.CatFur,
                0.025f);
            SdfMath.Union(
                ref d,
                ref mat,
                SdfMath.Ellipsoid(q, new Vector3(0f, -0.125f, 0.230f), new Vector3(0.070f, 0.050f, 0.055f)),
                MascotMaterial.CatBelly);
            for (int side = -1; side <= 1; side += 2)
            {
                Vector3 earBase = new(side * 0.092f, -0.005f, 0.105f);
                Vector3 earTip = new(side * 0.145f, 0.075f, 0.085f);
                SdfMath.Union(ref d, ref mat, SdfMath.Capsule(q, earBase, earTip, 0.033f), MascotMaterial.CatFur);
                SdfMath.Union(
                    ref d,
                    ref mat,
                    SdfMath.Capsule(
                        q,
                        earBase + new Vector3(0f, 0.010f, 0.020f),
                        earTip + new Vector3(0f, -0.012f, 0.020f),
                        0.016f),
                    MascotMaterial.CatBelly);
                SdfMath.Union(
                    ref d,
                    ref mat,
                    SdfMath.Ellipsoid(q, new Vector3(side * 0.080f, -0.270f, 0.165f), new Vector3(0.062f, 0.036f, 0.050f)),
                    MascotMaterial.CatBelly);
            }

            // Tail wraps around the front of the ball.
            SdfMath.Union(
                ref d,
                ref mat,
                SdfMath.Capsule(q, new Vector3(0.225f, -0.225f, 0.105f), new Vector3(0.105f, -0.285f, 0.185f), 0.046f),
                MascotMaterial.CatFur);
            SdfMath.Union(
                ref d,
                ref mat,
                SdfMath.Capsule(q, new Vector3(0.105f, -0.285f, 0.185f), new Vector3(-0.130f, -0.285f, 0.178f), 0.044f),
                MascotMaterial.CatFur);
            SdfMath.Union(
                ref d,
                ref mat,
                SdfMath.Capsule(q, new Vector3(-0.130f, -0.285f, 0.178f), new Vector3(-0.235f, -0.235f, 0.125f), 0.040f),
                MascotMaterial.CatFur);
            SdfMath.Union(ref d, ref mat, SdfMath.Sphere(q, new Vector3(-0.240f, -0.232f, 0.130f), 0.031f), MascotMaterial.CatBelly);

            Vector3 capCenter = new(0.02f, 0.018f, 0.095f);
            Vector3 cq = SdfMath.RotateZ(q, capCenter, BosunSleepCapCos, BosunSleepCapSin);
            SdfMath.Union(ref d, ref mat, SdfMath.CylinderY(cq, Vector3.Zero, 0.128f, 0.030f), MascotMaterial.Cap);
            SdfMath.Union(
                ref d,
                ref mat,
                SdfMath.Ellipsoid(cq, new Vector3(0f, -0.032f, 0.098f), new Vector3(0.155f, 0.020f, 0.080f)),
                MascotMaterial.Cap);
            SdfMath.Union(ref d, ref mat, SdfMath.CylinderY(cq, new Vector3(0f, -0.026f, 0f), 0.132f, 0.009f), MascotMaterial.Gold);
            SdfMath.Union(ref d, ref mat, SdfMath.Sphere(cq, new Vector3(0f, -0.002f, 0.128f), 0.021f), MascotMaterial.Gold);

            // Gold anchor on the chest; larger and layered forward for the sleeping pose.
            Vector3 anchor = new(0f, -0.180f, 0.258f);
            SdfMath.Union(ref d, ref mat, SdfMath.TorusZ(q, anchor + new Vector3(0f, 0.012f, 0f), 0.027f, 0.010f), MascotMaterial.Gold);
            SdfMath.Union(
                ref d,
                ref mat,
                SdfMath.Capsule(q, anchor + new Vector3(0f, 0.010f, 0f), anchor + new Vector3(0f, -0.072f, 0f), 0.013f),
                MascotMaterial.Gold);
            SdfMath.Union(
                ref d,
                ref mat,
                SdfMath.Capsule(q, anchor + new Vector3(-0.048f, -0.030f, 0f), anchor + new Vector3(0.048f, -0.030f, 0f), 0.012f),
                MascotMaterial.Gold);
            SdfMath.Union(
                ref d,
                ref mat,
                SdfMath.Capsule(q, anchor + new Vector3(0f, -0.072f, 0f), anchor + new Vector3(-0.052f, -0.042f, 0f), 0.013f),
                MascotMaterial.Gold);
            SdfMath.Union(
                ref d,
                ref mat,
                SdfMath.Capsule(q, anchor + new Vector3(0f, -0.072f, 0f), anchor + new Vector3(0.052f, -0.042f, 0f), 0.013f),
                MascotMaterial.Gold);

            material = mat;
            return d;
        }
    }

    private static float MapHermitShell(Vector3 p, ref MascotSceneParams scene, out int material)
    {
        Vector3 q = ToModel(p, scene);
        float time = scene.Time;
        bool hidden = scene.State is MascotVisualState.Approval
            or MascotVisualState.Error
            or MascotVisualState.Abort;
        float breathe = !scene.ReducedMotion ? 0.006f * MathF.Sin(time * 2.2f) : 0f;
        float gear = MascotBehavior.GearAdjust(scene);

        // Three smoothly blended nautilus coils tilted ~20 degrees over a dark swirl field.
        Vector3 s = HermitShellLocal(q, scene);
        float d = SdfMath.Ellipsoid(
            s,
            new Vector3(0f, 0.065f, -0.020f),
            new Vector3(0.225f + breathe, 0.170f + breathe, 0.185f));
        int mat = MascotMaterial.Shell;
        SdfMath.SmoothUnion(
            ref d,
            ref mat,
            SdfMath.Ellipsoid(q, new Vector3(0f, -0.190f, 0.015f), new Vector3(0.215f, 0.185f + breathe, 0.165f)),
            MascotMaterial.Shell,
            0.050f);

        SdfMath.SmoothUnion(
            ref d,
            ref mat,
            SdfMath.Ellipsoid(s, new Vector3(0.015f, 0.075f, 0.125f), new Vector3(0.160f, 0.125f, 0.055f)),
            MascotMaterial.ShellGroove,
            0.020f);
        SdfMath.Union(
            ref d,
            ref mat,
            SdfMath.TorusZ(s, new Vector3(-0.015f, 0.055f, 0.145f), 0.125f, 0.042f),
            MascotMaterial.ShellGroove);
        SdfMath.Union(
            ref d,
            ref mat,
            SdfMath.TorusZ(s, new Vector3(0.040f, 0.080f, 0.158f), 0.080f, 0.038f),
            MascotMaterial.ShellGroove);
        SdfMath.Union(
            ref d,
            ref mat,
            SdfMath.TorusZ(s, new Vector3(0.062f, 0.098f, 0.166f), 0.040f, 0.032f),
            MascotMaterial.ShellGroove);
        SdfMath.SmoothUnion(
            ref d,
            ref mat,
            SdfMath.TorusZ(s, new Vector3(-0.015f, 0.055f, 0.172f), 0.125f, 0.028f),
            MascotMaterial.ShellRidge,
            0.012f);
        SdfMath.SmoothUnion(
            ref d,
            ref mat,
            SdfMath.TorusZ(s, new Vector3(0.040f, 0.080f, 0.185f), 0.080f, 0.024f),
            MascotMaterial.ShellRidge,
            0.012f);
        SdfMath.SmoothUnion(
            ref d,
            ref mat,
            SdfMath.TorusZ(s, new Vector3(0.062f, 0.098f, 0.192f), 0.040f, 0.020f),
            MascotMaterial.ShellRidge,
            0.010f);

        // Cream brim arches over the dark visor and opening; wobbles during the gear micro scene.
        Vector3 qb = q;
        if (gear > 0f)
        {
            qb.Y -= 0.020f * gear;
            qb.X += 0.008f * (gear - 0.55f);
        }

        SdfMath.SmoothUnion(
            ref d,
            ref mat,
            SdfMath.Ellipsoid(qb, new Vector3(0f, 0.035f, 0.170f), new Vector3(0.248f, 0.052f, 0.095f)),
            MascotMaterial.ShellRidge,
            0.030f);
        SdfMath.Union(
            ref d,
            ref mat,
            SdfMath.Ellipsoid(q, new Vector3(0f, 0.038f, 0.242f), new Vector3(0.140f, 0.046f, 0.032f)),
            MascotMaterial.ShellOpening);

        // Cream rim ring and dark shell opening under the brim.
        SdfMath.SmoothUnion(
            ref d,
            ref mat,
            SdfMath.Ellipsoid(q, new Vector3(0f, -0.115f, 0.060f), new Vector3(0.200f, 0.150f, 0.125f)),
            MascotMaterial.ShellRidge,
            0.035f);
        SdfMath.Union(
            ref d,
            ref mat,
            SdfMath.Ellipsoid(q, new Vector3(0f, -0.120f, 0.115f), new Vector3(0.172f, 0.128f, 0.108f)),
            MascotMaterial.ShellOpening);

        float faceY = hidden ? -0.138f : -0.122f;
        float faceRx = hidden ? 0.104f : 0.135f;
        float faceRy = hidden ? 0.085f : 0.112f;
        float faceZ = hidden ? 0.190f : 0.212f;
        SdfMath.SmoothUnion(
            ref d,
            ref mat,
            SdfMath.Ellipsoid(q, new Vector3(0f, faceY, faceZ), new Vector3(faceRx, faceRy, 0.060f)),
            MascotMaterial.Face,
            0.015f);

        // Two chubby rounded pincer claws near the waterline at front.
        for (int side = -1; side <= 1; side += 2)
        {
            float snap = scene.ReducedMotion ? 0f : 0.014f * MathF.Sin((time * 4.4f) + (side * 1.3f));
            if (hidden)
            {
                Vector3 shoulder = new(side * 0.165f, -0.165f, 0.100f);
                Vector3 elbow = new(side * 0.215f, -0.190f, 0.140f);
                SdfMath.Union(ref d, ref mat, SdfMath.Capsule(q, shoulder, elbow, 0.050f), MascotMaterial.Claw);
                SdfMath.Union(
                    ref d,
                    ref mat,
                    SdfMath.Ellipsoid(q, new Vector3(side * 0.285f, -0.195f, 0.185f), new Vector3(0.082f, 0.070f, 0.078f)),
                    MascotMaterial.Claw);
                SdfMath.Union(
                    ref d,
                    ref mat,
                    SdfMath.Capsule(
                        q,
                        new Vector3(side * 0.270f, -0.155f, 0.200f),
                        new Vector3(side * 0.208f, -0.122f + snap, 0.215f),
                        0.028f),
                    MascotMaterial.ClawTip);
                SdfMath.Union(
                    ref d,
                    ref mat,
                    SdfMath.Capsule(
                        q,
                        new Vector3(side * 0.265f, -0.215f, 0.200f),
                        new Vector3(side * 0.212f, -0.205f - snap, 0.215f),
                        0.030f),
                    MascotMaterial.Claw);
            }
            else
            {
                Vector3 shoulder = new(side * 0.170f, -0.200f, 0.100f);
                Vector3 elbow = new(side * 0.225f, -0.270f, 0.135f);
                SdfMath.Union(ref d, ref mat, SdfMath.Capsule(q, shoulder, elbow, 0.052f), MascotMaterial.Claw);
                SdfMath.Union(
                    ref d,
                    ref mat,
                    SdfMath.Ellipsoid(q, new Vector3(side * 0.292f, -0.300f, 0.180f), new Vector3(0.084f, 0.078f, 0.080f)),
                    MascotMaterial.Claw);
                SdfMath.Union(
                    ref d,
                    ref mat,
                    SdfMath.Capsule(
                        q,
                        new Vector3(side * 0.272f, -0.268f, 0.200f),
                        new Vector3(side * 0.365f, -0.225f + snap, 0.205f),
                        0.028f),
                    MascotMaterial.ClawTip);
                SdfMath.Union(ref d, ref mat, SdfMath.Sphere(q, new Vector3(side * 0.368f, -0.221f + snap, 0.205f), 0.026f), MascotMaterial.ClawTip);
                SdfMath.Union(
                    ref d,
                    ref mat,
                    SdfMath.Capsule(
                        q,
                        new Vector3(side * 0.275f, -0.320f, 0.200f),
                        new Vector3(side * 0.372f, -0.300f - snap, 0.205f),
                        0.030f),
                    MascotMaterial.Claw);
                SdfMath.Union(ref d, ref mat, SdfMath.Sphere(q, new Vector3(side * 0.376f, -0.296f - snap, 0.205f), 0.028f), MascotMaterial.Claw);
            }
        }

        material = mat;
        return d;
    }
}
