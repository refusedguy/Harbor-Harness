using System;
using System.Numerics;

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
}

internal static class SdfMath
{
    public static float Sphere(Vector3 p, Vector3 center, float radius) =>
        (p - center).Length() - radius;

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

    public static float Capsule(Vector3 p, Vector3 a, Vector3 b, float radius)
    {
        Vector3 pa = p - a;
        Vector3 ba = b - a;
        float denominator = Vector3.Dot(ba, ba);
        float h = denominator <= 1e-6f ? 0f : Math.Clamp(Vector3.Dot(pa, ba) / denominator, 0f, 1f);
        return (pa - (ba * h)).Length() - radius;
    }

    public static float TorusZ(Vector3 p, Vector3 center, float majorRadius, float minorRadius)
    {
        Vector3 q = p - center;
        float ring = MathF.Sqrt((q.X * q.X) + (q.Y * q.Y)) - majorRadius;
        return MathF.Sqrt((ring * ring) + (q.Z * q.Z)) - minorRadius;
    }

    public static float TorusY(Vector3 p, Vector3 center, float majorRadius, float minorRadius)
    {
        Vector3 q = p - center;
        float ring = MathF.Sqrt((q.X * q.X) + (q.Z * q.Z)) - majorRadius;
        return MathF.Sqrt((ring * ring) + (q.Y * q.Y)) - minorRadius;
    }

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
    public static Vector3 RotateZ(Vector3 p, Vector3 center, float angle)
    {
        Vector3 q = p - center;
        float c = MathF.Cos(angle);
        float s = MathF.Sin(angle);
        return new Vector3((q.X * c) + (q.Y * s), (-q.X * s) + (q.Y * c), q.Z);
    }

    public static void Union(ref float distance, ref int material, float otherDistance, int otherMaterial)
    {
        if (otherDistance < distance)
        {
            distance = otherDistance;
            material = otherMaterial;
        }
    }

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
            scene.Brightness = 0.62f;
            scene.OffsetY += 0.010f;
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
            scene.ScaleX *= scene.ReducedMotion ? 0.78f : 0.77f + (0.025f * MathF.Sin(time * 5f));
            scene.ScaleY *= 1.04f;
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
                    scene.ScaleY *= 1f + (0.010f * MathF.Sin(time * 1.5f));
                    scene.LookX = Math.Clamp(scene.LookX + (0.78f * MathF.Sin(local * 1.35f)), -1f, 1f);
                    scene.LookY = Math.Clamp(scene.LookY + (0.12f * MathF.Sin(local * 0.9f)), -1f, 1f);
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
                    scene.ScaleY *= 1.028f + (0.036f * yawn);
                    scene.LookY = Math.Clamp(scene.LookY - (0.16f * yawn), -1f, 1f);
                    break;
                }
            }
        }
    }

    public static Vector3 ToModel(Vector3 p, MascotSceneParams scene)
    {
        Vector3 q = p;
        q.Y += scene.OffsetY;
        q.X += (q.Y - WorldPivotY) * scene.Tilt;
        q.X /= scene.ScaleX;
        q.Y = ((q.Y - WorldPivotY) / scene.ScaleY) + WorldPivotY;
        return q;
    }

    public static float Map(Vector3 p, MascotSceneParams scene, out int material)
    {
        switch (scene.Candidate)
        {
            case MascotCandidateId.Portopus:
                return MapPortopus(p, scene, out material);
            case MascotCandidateId.BeaconBuoy:
                return MapBeacon(p, scene, out material);
            case MascotCandidateId.BosunCat:
                return MapBosunCat(p, scene, out material);
            case MascotCandidateId.HermitShell:
                return MapHermitShell(p, scene, out material);
            case MascotCandidateId.HarborSeal:
                return MapSeal(p, scene, out material);
        }

        return MapSeal(p, scene, out material);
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
        MascotMaterial.Tentacle => new Vector3(0.74f, 0.27f, 0.20f),
        MascotMaterial.Tentacle2 => new Vector3(0.96f, 0.50f, 0.24f),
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
        MascotMaterial.Helmet => new Vector3(0.12f, 0.30f, 0.36f),
        MascotMaterial.CatFur => new Vector3(0.94f, 0.54f, 0.18f),
        MascotMaterial.CatBelly => new Vector3(0.99f, 0.92f, 0.78f),
        MascotMaterial.Cap => new Vector3(0.09f, 0.16f, 0.32f),
        MascotMaterial.Shell => new Vector3(0.86f, 0.56f, 0.32f),
        MascotMaterial.ShellRidge => new Vector3(0.99f, 0.84f, 0.62f),
        MascotMaterial.ShellOpening => new Vector3(0.06f, 0.04f, 0.06f),
        MascotMaterial.Face => new Vector3(0.99f, 0.88f, 0.72f),
        MascotMaterial.Claw => new Vector3(0.94f, 0.34f, 0.20f),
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

    public static bool IsEmissive(int material) =>
        material is MascotMaterial.Lamp or MascotMaterial.EyeGlow or MascotMaterial.Orbiter or MascotMaterial.Drone;

    public static float Gloss(int material) => material switch
    {
        MascotMaterial.Glass => 64f,
        MascotMaterial.Helmet => 54f,
        MascotMaterial.Shell => 48f,
        MascotMaterial.ShellRidge => 42f,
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
        MascotMaterial.Shell => 0.98f,
        MascotMaterial.ShellRidge => 0.85f,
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

    private static float MapSeal(Vector3 p, MascotSceneParams scene, out int material)
    {
        Vector3 q = ToModel(p, scene);
        float time = scene.Time;
        bool abort = scene.State == MascotVisualState.Abort;
        bool approval = scene.State == MascotVisualState.Approval;
        if (abort)
        {
            float dive = 0.34f + (scene.ReducedMotion ? 0f : 0.014f * MathF.Sin(time * 5f));
            q.Y += dive;
        }

        Vector3 headOffset = new(scene.LookX * 0.026f, scene.LookY * 0.011f, 0f);
        Vector3 headCenter = new Vector3(0f, 0.105f, 0.04f) + headOffset;
        Vector3 muzzleCenter = new Vector3(0f, 0.072f, 0.205f) + (headOffset * 0.70f);
        float flipperWave = scene.ReducedMotion ? 0f : 0.012f * MathF.Sin((time * 2.2f) + 0.5f);
        float tailWave = scene.ReducedMotion ? 0f : 0.012f * MathF.Sin((time * 2.8f) + 0.4f);
        float gear = MascotBehavior.GearAdjust(scene);
        float harnessReach = gear > 0f ? 0.085f * gear : 0f;

        float d = SdfMath.Ellipsoid(q, new Vector3(0f, -0.105f, 0f), new Vector3(0.30f, 0.235f, 0.225f));
        int mat = MascotMaterial.Fur;
        SdfMath.SmoothUnion(
            ref d,
            ref mat,
            SdfMath.Ellipsoid(q, new Vector3(0f, -0.075f, 0.155f), new Vector3(0.19f, 0.165f, 0.09f)),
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
            SdfMath.Ellipsoid(q, new Vector3(0f, 0.092f, 0.288f) + (headOffset * 0.70f), new Vector3(0.028f, 0.019f, 0.024f)),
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
        Vector3 tailBase = new(0.18f, -0.275f, -0.09f);
        Vector3 tailMid = new(0.34f, -0.255f + (tailWave * 0.4f), -0.06f);
        SdfMath.Union(ref d, ref mat, SdfMath.Capsule(q, tailBase, tailMid, 0.060f), MascotMaterial.Fur);
        SdfMath.Union(
            ref d,
            ref mat,
            SdfMath.Capsule(q, tailMid, new Vector3(0.47f, -0.21f + tailWave, -0.05f), 0.045f),
            MascotMaterial.Fur);
        SdfMath.Union(
            ref d,
            ref mat,
            SdfMath.Capsule(q, tailMid, new Vector3(0.47f, -0.30f + (tailWave * 0.5f), -0.05f), 0.040f),
            MascotMaterial.Fur);

        // Amber harbor harness belt with a brass ring and buckle.
        SdfMath.Union(
            ref d,
            ref mat,
            SdfMath.Capsule(
                q,
                new Vector3(-0.245f, -0.060f, 0.115f),
                new Vector3(0f, -0.072f, 0.224f),
                0.027f),
            MascotMaterial.Leather);
        SdfMath.Union(
            ref d,
            ref mat,
            SdfMath.Capsule(
                q,
                new Vector3(0f, -0.072f, 0.224f),
                new Vector3(0.245f, -0.060f, 0.115f),
                0.027f),
            MascotMaterial.Leather);
        SdfMath.Union(
            ref d,
            ref mat,
            SdfMath.Capsule(
                q,
                new Vector3(-0.16f, 0.005f, 0.185f),
                new Vector3(0.16f, -0.005f, 0.245f),
                0.024f),
            MascotMaterial.Leather);
        SdfMath.Union(
            ref d,
            ref mat,
            SdfMath.TorusZ(q, new Vector3(0.165f, -0.012f, 0.252f), 0.052f, 0.016f),
            MascotMaterial.Brass);
        SdfMath.Union(
            ref d,
            ref mat,
            SdfMath.Ellipsoid(q, new Vector3(0f, -0.074f, 0.238f), new Vector3(0.034f, 0.030f, 0.020f)),
            MascotMaterial.Gold);

        material = mat;
        return d;
    }

    private static float MapPortopus(Vector3 p, MascotSceneParams scene, out int material)
    {
        Vector3 q = ToModel(p, scene);
        float time = scene.Time;
        bool sleep = scene.State == MascotVisualState.Sleep;
        bool gearAdjust = MascotBehavior.IsIdleMicro(scene, MascotBehavior.AdjustGearScene);
        float gear = MascotBehavior.GearAdjust(scene);
        bool catchBubble = MascotBehavior.IsIdleMicro(scene, MascotBehavior.CatchBubbleScene);

        float d = SdfMath.Ellipsoid(q, new Vector3(0f, 0.075f, 0.01f), new Vector3(0.225f, 0.215f, 0.215f));
        int mat = MascotMaterial.Helmet;

        // Deep glass face with a strong brass porthole boundary.
        SdfMath.Union(
            ref d,
            ref mat,
            SdfMath.Ellipsoid(q, new Vector3(0f, 0.062f, 0.155f), new Vector3(0.150f, 0.125f, 0.085f)),
            MascotMaterial.Glass);
        SdfMath.Union(
            ref d,
            ref mat,
            SdfMath.TorusZ(q, new Vector3(0f, 0.062f, 0.158f), 0.176f, 0.030f),
            MascotMaterial.Brass);
        SdfMath.Union(
            ref d,
            ref mat,
            SdfMath.TorusZ(q, new Vector3(0f, 0.062f, 0.180f), 0.150f, 0.012f),
            MascotMaterial.Gold);

        for (int i = 0; i < 8; i++)
        {
            float angle = i * 0.7853982f;
            Vector3 bolt = new(
                MathF.Cos(angle) * 0.176f,
                0.062f + (MathF.Sin(angle) * 0.176f),
                0.186f);
            SdfMath.Union(ref d, ref mat, SdfMath.Sphere(q, bolt, 0.017f), MascotMaterial.Gold);
        }

        // Side valves and the top valve knob (the knob lifts during the gear micro scene).
        for (int side = -1; side <= 1; side += 2)
        {
            SdfMath.Union(
                ref d,
                ref mat,
                SdfMath.Sphere(q, new Vector3(side * 0.222f, 0.078f, 0.015f), 0.034f),
                MascotMaterial.Metal);
            SdfMath.Union(
                ref d,
                ref mat,
                SdfMath.Sphere(q, new Vector3(side * 0.238f, 0.078f, 0.020f), 0.018f),
                MascotMaterial.Gold);
        }

        float knobLift = gearAdjust ? 0.024f * gear : 0f;
        SdfMath.Union(
            ref d,
            ref mat,
            SdfMath.CylinderY(q, new Vector3(0f, 0.290f + (knobLift * 0.5f), 0.01f), 0.014f, 0.016f),
            MascotMaterial.Metal);
        SdfMath.Union(
            ref d,
            ref mat,
            SdfMath.Sphere(q, new Vector3(0f, 0.305f + knobLift, 0.01f), 0.022f),
            MascotMaterial.Gold);

        // Heavy collar into the mantle.
        SdfMath.Union(
            ref d,
            ref mat,
            SdfMath.CylinderY(q, new Vector3(0f, -0.125f, 0.01f), 0.145f, 0.032f),
            MascotMaterial.Metal);
        SdfMath.Union(
            ref d,
            ref mat,
            SdfMath.CylinderY(q, new Vector3(0f, -0.102f, 0.01f), 0.150f, 0.011f),
            MascotMaterial.Gold);

        float toolLift = Math.Clamp(scene.ActiveTools, 0, 6) * 0.011f;
        int drones = scene.State == MascotVisualState.Subagents
            ? Math.Clamp(scene.ActiveSubagents, 0, 8)
            : 0;
        for (int i = 0; i < 8; i++)
        {
            float baseX = -0.28f + (i * 0.08f);
            float phase = (i * 0.78f) + (time * (1.5f + ((i % 3) * 0.18f)));
            float swayScale = sleep ? 0.35f : 1f;
            float swayX = scene.ReducedMotion ? 0f : MathF.Sin(phase) * (0.046f * swayScale);
            float swayCoil = scene.ReducedMotion ? 0f : MathF.Cos(phase) * (0.026f * swayScale);
            Vector3 start = new(baseX * 0.88f, -0.135f, 0.03f + ((i & 1) * 0.03f));
            Vector3 mid;
            Vector3 tip;
            if (gearAdjust && (i == 2 || i == 5))
            {
                int side = i == 2 ? -1 : 1;
                float tap = 0.012f * MathF.Sin((time * 6f) + i);
                mid = new Vector3(side * 0.30f, -0.12f, 0.09f);
                tip = new Vector3(side * (0.218f + (tap * 0.4f)), 0.03f + tap, 0.165f);
            }
            else if (catchBubble && i == 7)
            {
                mid = new Vector3(0.26f, -0.16f, 0.11f);
                tip = new Vector3(0.20f, 0.02f, 0.16f);
            }
            else if (sleep)
            {
                mid = new Vector3(
                    baseX * 1.15f,
                    -0.225f + swayCoil,
                    0.045f + (MathF.Cos(phase) * 0.025f));
                tip = new Vector3(
                    baseX * 1.45f,
                    -0.295f + swayCoil,
                    0.035f + (MathF.Sin(phase) * 0.03f));
            }
            else
            {
                mid = new Vector3(
                    (baseX * 1.42f) + swayX,
                    -0.232f - (toolLift * 0.45f) + (swayCoil * 0.5f),
                    0.06f + (MathF.Cos(phase) * 0.035f));
                tip = new Vector3(
                    (baseX * 1.95f) + (scene.ReducedMotion ? 0f : MathF.Sin(phase + 1.15f) * 0.060f),
                    -0.312f + (toolLift * 0.35f) + (scene.ReducedMotion ? 0f : MathF.Cos(phase + 1.15f) * 0.026f),
                    0.04f + (MathF.Sin(phase) * 0.045f));
            }

            tip.X = Math.Clamp(tip.X, -0.56f, 0.56f);
            tip.Y = Math.Max(tip.Y, -0.325f);
            int tentacleMat = (i & 1) == 0 ? MascotMaterial.Tentacle : MascotMaterial.Tentacle2;
            SdfMath.Union(ref d, ref mat, SdfMath.Capsule(q, start, mid, 0.028f), tentacleMat);
            SdfMath.Union(ref d, ref mat, SdfMath.Capsule(q, mid, tip, 0.025f), tentacleMat);
            SdfMath.Union(ref d, ref mat, SdfMath.Sphere(q, tip, 0.022f), tentacleMat);

            if (i < drones)
            {
                Vector3 dronePos = new(tip.X, tip.Y + 0.020f, tip.Z + 0.050f);
                SdfMath.Union(ref d, ref mat, SdfMath.Sphere(q, dronePos, 0.029f), MascotMaterial.Drone);
            }
        }

        material = mat;
        return d;
    }

    private static float MapBeacon(Vector3 p, MascotSceneParams scene, out int material)
    {
        Vector3 q = ToModel(p, scene);
        float time = scene.Time;
        float gear = MascotBehavior.GearAdjust(scene);

        float d = SdfMath.CylinderY(q, new Vector3(0f, -0.262f, 0f), 0.195f, 0.052f);
        int mat = MascotMaterial.Base;
        SdfMath.Union(ref d, ref mat, SdfMath.CylinderY(q, new Vector3(0f, -0.283f, 0f), 0.199f, 0.016f), MascotMaterial.TowerStripe);
        SdfMath.Union(ref d, ref mat, SdfMath.CylinderY(q, new Vector3(0f, -0.212f, 0f), 0.202f, 0.013f), MascotMaterial.Metal);
        for (int side = -1; side <= 1; side += 2)
        {
            SdfMath.Union(
                ref d,
                ref mat,
                SdfMath.Sphere(q, new Vector3(side * 0.125f, -0.258f, 0.178f), 0.016f),
                MascotMaterial.Gold);
        }

        // Tapered architectural tower with red bands and two dark windows.
        SdfMath.Union(ref d, ref mat, SdfMath.CylinderY(q, new Vector3(0f, -0.120f, 0f), 0.140f, 0.085f), MascotMaterial.Tower);
        SdfMath.Union(ref d, ref mat, SdfMath.CylinderY(q, new Vector3(0f, -0.085f, 0f), 0.147f, 0.022f), MascotMaterial.TowerStripe);
        SdfMath.Union(ref d, ref mat, SdfMath.CylinderY(q, new Vector3(0f, 0.020f, 0f), 0.100f, 0.075f), MascotMaterial.Tower);
        SdfMath.Union(ref d, ref mat, SdfMath.CylinderY(q, new Vector3(0f, 0.052f, 0f), 0.106f, 0.016f), MascotMaterial.TowerStripe);
        SdfMath.Union(ref d, ref mat, SdfMath.CylinderY(q, new Vector3(0f, 0.115f, 0f), 0.070f, 0.032f), MascotMaterial.Tower);
        SdfMath.Union(
            ref d,
            ref mat,
            SdfMath.Ellipsoid(q, new Vector3(0f, -0.135f, 0.126f), new Vector3(0.034f, 0.058f, 0.022f)),
            MascotMaterial.Glass);
        SdfMath.Union(
            ref d,
            ref mat,
            SdfMath.Ellipsoid(q, new Vector3(0f, 0.018f, 0.092f), new Vector3(0.024f, 0.042f, 0.022f)),
            MascotMaterial.Glass);

        // Gallery deck and railing.
        SdfMath.Union(ref d, ref mat, SdfMath.CylinderY(q, new Vector3(0f, 0.150f, 0f), 0.125f, 0.012f), MascotMaterial.Metal);
        SdfMath.Union(ref d, ref mat, SdfMath.TorusY(q, new Vector3(0f, 0.175f, 0f), 0.112f, 0.007f), MascotMaterial.Brass);
        for (int i = 0; i < 4; i++)
        {
            float angle = (i * 1.5707964f) + 0.7853982f;
            Vector3 post = new(MathF.Cos(angle) * 0.112f, 0f, MathF.Sin(angle) * 0.112f);
            SdfMath.Union(
                ref d,
                ref mat,
                SdfMath.Capsule(q, post + new Vector3(0f, 0.162f, 0f), post + new Vector3(0f, 0.176f, 0f), 0.006f),
                MascotMaterial.Brass);
        }

        // Lantern room with warm Fresnel lens and dark ribs.
        SdfMath.Union(ref d, ref mat, SdfMath.CylinderY(q, new Vector3(0f, 0.172f, 0f), 0.084f, 0.011f), MascotMaterial.Metal);
        SdfMath.Union(ref d, ref mat, SdfMath.Sphere(q, new Vector3(0f, 0.225f, 0.004f), 0.066f), MascotMaterial.Lamp);
        for (int side = -1; side <= 1; side += 2)
        {
            SdfMath.Union(
                ref d,
                ref mat,
                SdfMath.Capsule(
                    q,
                    new Vector3(side * 0.055f, 0.168f, 0.042f),
                    new Vector3(side * 0.049f, 0.282f, 0.036f),
                    0.008f),
                MascotMaterial.Brass);
        }

        SdfMath.Union(ref d, ref mat, SdfMath.CylinderY(q, new Vector3(0f, 0.281f, 0f), 0.084f, 0.009f), MascotMaterial.Brass);

        float roofWobble = gear > 0f ? 0.10f * (gear - 0.5f) : 0f;
        Vector3 roofCenter = new(0f, 0.292f, 0f);
        Vector3 rq = SdfMath.RotateZ(q, roofCenter, roofWobble);
        SdfMath.Union(ref d, ref mat, SdfMath.CylinderY(rq, new Vector3(0f, 0.006f, 0f), 0.078f, 0.012f), MascotMaterial.TowerStripe);
        SdfMath.Union(ref d, ref mat, SdfMath.CylinderY(rq, new Vector3(0f, 0.022f, 0f), 0.044f, 0.010f), MascotMaterial.TowerStripe);
        SdfMath.Union(ref d, ref mat, SdfMath.Sphere(rq, new Vector3(0f, 0.026f, 0f), 0.007f), MascotMaterial.Gold);

        material = mat;
        return d;
    }

    private static float MapBosunCat(Vector3 p, MascotSceneParams scene, out int material)
    {
        Vector3 q = ToModel(p, scene);
        float time = scene.Time;
        bool sleep = scene.State == MascotVisualState.Sleep;
        bool gearAdjust = MascotBehavior.IsIdleMicro(scene, MascotBehavior.AdjustGearScene);
        float gear = MascotBehavior.GearAdjust(scene);

        if (!sleep)
        {
            Vector3 headOffset = new(scene.LookX * 0.022f, scene.LookY * 0.009f, 0f);
            Vector3 headCenter = new Vector3(0f, 0.105f, 0.045f) + headOffset;
            Vector3 muzzleCenter = new Vector3(0f, 0.066f, 0.195f) + (headOffset * 0.75f);

            float d = SdfMath.Ellipsoid(q, new Vector3(0f, -0.080f, 0f), new Vector3(0.225f, 0.205f, 0.205f));
            int mat = MascotMaterial.CatFur;
            SdfMath.Union(
                ref d,
                ref mat,
                SdfMath.Ellipsoid(q, new Vector3(0f, -0.055f, 0.165f), new Vector3(0.135f, 0.140f, 0.085f)),
                MascotMaterial.CatBelly);
            SdfMath.Union(
                ref d,
                ref mat,
                SdfMath.Ellipsoid(q, headCenter, new Vector3(0.175f, 0.155f, 0.160f)),
                MascotMaterial.CatFur);
            SdfMath.Union(
                ref d,
                ref mat,
                SdfMath.Ellipsoid(q, muzzleCenter, new Vector3(0.082f, 0.055f, 0.070f)),
                MascotMaterial.CatBelly);
            SdfMath.Union(
                ref d,
                ref mat,
                SdfMath.Ellipsoid(q, new Vector3(-0.105f, -0.245f, 0.115f), new Vector3(0.072f, 0.044f, 0.075f)),
                MascotMaterial.CatBelly);
            SdfMath.Union(
                ref d,
                ref mat,
                SdfMath.Ellipsoid(q, new Vector3(0.105f, -0.245f, 0.115f), new Vector3(0.072f, 0.044f, 0.075f)),
                MascotMaterial.CatBelly);

            for (int side = -1; side <= 1; side += 2)
            {
                float twitch = scene.ReducedMotion
                    ? 0f
                    : (0.008f * MathF.Sin((time * 3.1f) + (side * 0.9f)))
                        + (scene.State is MascotVisualState.Error or MascotVisualState.Abort or MascotVisualState.ToolBash
                            ? 0.010f * MathF.Abs(MathF.Sin((time * 9f) + side))
                            : 0f);
                Vector3 earBase = new((side * 0.108f) + headOffset.X, 0.218f + headOffset.Y, 0.020f);
                Vector3 earTip = new(
                    (side * 0.146f) + headOffset.X + (side * twitch),
                    0.288f + headOffset.Y,
                    0.005f);
                SdfMath.Union(ref d, ref mat, SdfMath.Capsule(q, earBase, earTip, 0.036f), MascotMaterial.CatFur);
                SdfMath.Union(
                    ref d,
                    ref mat,
                    SdfMath.Capsule(
                        q,
                        earBase + new Vector3(0f, 0.014f, 0.028f),
                        new Vector3(earTip.X, earTip.Y - 0.014f, earTip.Z + 0.030f),
                        0.018f),
                    MascotMaterial.CatBelly);
            }

            float tailPhase = time * 2.7f;
            Vector3 tailBase = new(0.17f, -0.20f, -0.06f);
            Vector3 tailMid = new(
                0.36f + (scene.ReducedMotion ? 0f : MathF.Sin(tailPhase) * 0.050f),
                -0.12f + (scene.ReducedMotion ? 0f : MathF.Cos(tailPhase) * 0.028f),
                -0.03f);
            Vector3 tailTip = new(
                0.50f + (scene.ReducedMotion ? 0f : MathF.Sin(tailPhase + 0.8f) * 0.040f),
                -0.01f + (scene.ReducedMotion ? 0f : MathF.Sin(tailPhase + 0.8f) * 0.045f),
                0.01f);
            SdfMath.Union(ref d, ref mat, SdfMath.Capsule(q, tailBase, tailMid, 0.048f), MascotMaterial.CatFur);
            SdfMath.Union(ref d, ref mat, SdfMath.Capsule(q, tailMid, tailTip, 0.032f), MascotMaterial.CatFur);
            SdfMath.Union(ref d, ref mat, SdfMath.Sphere(q, tailTip, 0.030f), MascotMaterial.CatBelly);

            // Tilted captain cap; lifts and rocks while adjusting.
            float lift = gearAdjust ? 0.020f * gear : 0f;
            float tilt = -0.22f + (scene.ReducedMotion ? 0f : 0.035f * MathF.Sin(time * 1.3f));
            if (gearAdjust)
            {
                tilt += -0.12f * (gear - 0.55f);
            }

            Vector3 capCenter = new(0f, 0.252f + lift, 0.02f);
            Vector3 cq = SdfMath.RotateZ(q, capCenter, tilt);
            SdfMath.Union(ref d, ref mat, SdfMath.CylinderY(cq, Vector3.Zero, 0.132f, 0.036f), MascotMaterial.Cap);
            SdfMath.Union(
                ref d,
                ref mat,
                SdfMath.Ellipsoid(cq, new Vector3(0f, -0.038f, 0.105f), new Vector3(0.162f, 0.022f, 0.085f)),
                MascotMaterial.Cap);
            SdfMath.Union(ref d, ref mat, SdfMath.CylinderY(cq, new Vector3(0f, -0.030f, 0f), 0.136f, 0.010f), MascotMaterial.Gold);
            SdfMath.Union(ref d, ref mat, SdfMath.Sphere(cq, new Vector3(0f, 0.004f, 0.136f), 0.024f), MascotMaterial.Gold);

            // Gold anchor on the cream chest.
            Vector3 anchor = new(0f, -0.018f, 0.252f);
            SdfMath.Union(ref d, ref mat, SdfMath.TorusZ(q, anchor + new Vector3(0f, 0.012f, 0f), 0.024f, 0.010f), MascotMaterial.Gold);
            SdfMath.Union(
                ref d,
                ref mat,
                SdfMath.Capsule(q, anchor + new Vector3(0f, 0.010f, 0f), anchor + new Vector3(0f, -0.108f, 0f), 0.014f),
                MascotMaterial.Gold);
            SdfMath.Union(
                ref d,
                ref mat,
                SdfMath.Capsule(q, anchor + new Vector3(-0.058f, -0.044f, 0f), anchor + new Vector3(0.058f, -0.044f, 0f), 0.013f),
                MascotMaterial.Gold);
            SdfMath.Union(
                ref d,
                ref mat,
                SdfMath.Capsule(q, anchor + new Vector3(0f, -0.108f, 0f), anchor + new Vector3(-0.066f, -0.060f, 0f), 0.014f),
                MascotMaterial.Gold);
            SdfMath.Union(
                ref d,
                ref mat,
                SdfMath.Capsule(q, anchor + new Vector3(0f, -0.108f, 0f), anchor + new Vector3(0.066f, -0.060f, 0f), 0.014f),
                MascotMaterial.Gold);

            material = mat;
            return d;
        }

        // Compact tucked sleeping ball.
        {
            float d = SdfMath.Ellipsoid(q, new Vector3(0f, -0.160f, 0f), new Vector3(0.245f, 0.175f, 0.210f));
            int mat = MascotMaterial.CatFur;
            SdfMath.Union(
                ref d,
                ref mat,
                SdfMath.Ellipsoid(q, new Vector3(0f, -0.185f, 0.160f), new Vector3(0.150f, 0.100f, 0.070f)),
                MascotMaterial.CatBelly);
            SdfMath.Union(
                ref d,
                ref mat,
                SdfMath.Ellipsoid(q, new Vector3(0f, -0.110f, 0.115f), new Vector3(0.125f, 0.115f, 0.120f)),
                MascotMaterial.CatFur);
            SdfMath.Union(
                ref d,
                ref mat,
                SdfMath.Ellipsoid(q, new Vector3(0f, -0.135f, 0.200f), new Vector3(0.062f, 0.045f, 0.055f)),
                MascotMaterial.CatBelly);
            for (int side = -1; side <= 1; side += 2)
            {
                Vector3 earBase = new(side * 0.085f, -0.028f, 0.10f);
                Vector3 earTip = new(side * 0.135f, -0.004f, 0.09f);
                SdfMath.Union(ref d, ref mat, SdfMath.Capsule(q, earBase, earTip, 0.030f), MascotMaterial.CatFur);
                SdfMath.Union(
                    ref d,
                    ref mat,
                    SdfMath.Capsule(
                        q,
                        earBase + new Vector3(0f, 0f, 0.020f),
                        earTip + new Vector3(0f, -0.006f, 0.020f),
                        0.015f),
                    MascotMaterial.CatBelly);
                SdfMath.Union(
                    ref d,
                    ref mat,
                    SdfMath.Ellipsoid(q, new Vector3(side * 0.080f, -0.230f, 0.160f), new Vector3(0.060f, 0.035f, 0.050f)),
                    MascotMaterial.CatBelly);
            }

            // Tail wraps around the front of the ball.
            SdfMath.Union(
                ref d,
                ref mat,
                SdfMath.Capsule(q, new Vector3(0.210f, -0.190f, 0.120f), new Vector3(0.100f, -0.245f, 0.190f), 0.045f),
                MascotMaterial.CatFur);
            SdfMath.Union(
                ref d,
                ref mat,
                SdfMath.Capsule(q, new Vector3(0.100f, -0.245f, 0.190f), new Vector3(-0.120f, -0.245f, 0.180f), 0.043f),
                MascotMaterial.CatFur);
            SdfMath.Union(
                ref d,
                ref mat,
                SdfMath.Capsule(q, new Vector3(-0.120f, -0.245f, 0.180f), new Vector3(-0.220f, -0.200f, 0.125f), 0.040f),
                MascotMaterial.CatFur);
            SdfMath.Union(ref d, ref mat, SdfMath.Sphere(q, new Vector3(-0.222f, -0.198f, 0.130f), 0.030f), MascotMaterial.CatBelly);

            Vector3 capCenter = new(0.03f, 0.004f, 0.04f);
            Vector3 cq = SdfMath.RotateZ(q, capCenter, 0.24f);
            SdfMath.Union(ref d, ref mat, SdfMath.CylinderY(cq, Vector3.Zero, 0.130f, 0.032f), MascotMaterial.Cap);
            SdfMath.Union(
                ref d,
                ref mat,
                SdfMath.Ellipsoid(cq, new Vector3(0f, -0.032f, 0.100f), new Vector3(0.158f, 0.020f, 0.082f)),
                MascotMaterial.Cap);
            SdfMath.Union(ref d, ref mat, SdfMath.CylinderY(cq, new Vector3(0f, -0.026f, 0f), 0.134f, 0.009f), MascotMaterial.Gold);

            material = mat;
            return d;
        }
    }

    private static float MapHermitShell(Vector3 p, MascotSceneParams scene, out int material)
    {
        Vector3 q = ToModel(p, scene);
        float time = scene.Time;
        bool hidden = scene.State is MascotVisualState.Approval
            or MascotVisualState.Error
            or MascotVisualState.Abort;
        float breathe = !scene.ReducedMotion ? 0.006f * MathF.Sin(time * 2.2f) : 0f;
        float gear = MascotBehavior.GearAdjust(scene);

        // Four smoothly blended rounded nautilus coils tilted ~20 degrees.
        Vector3 shellPivot = new(0.02f, 0.075f, 0f);
        float tilt = 0.349f + (!scene.ReducedMotion ? 0.015f * MathF.Sin(time * 1.2f) : 0f);
        Vector3 s = SdfMath.RotateZ(q, shellPivot, tilt);

        float d = SdfMath.Ellipsoid(
            s,
            new Vector3(-0.035f, -0.035f, -0.020f),
            new Vector3(0.225f + breathe, 0.205f + breathe, 0.190f));
        int mat = MascotMaterial.Shell;
        SdfMath.SmoothUnion(
            ref d,
            ref mat,
            SdfMath.Ellipsoid(s, new Vector3(0.085f, 0.035f, 0.010f), new Vector3(0.170f, 0.155f, 0.160f)),
            MascotMaterial.Shell,
            0.045f);
        SdfMath.SmoothUnion(
            ref d,
            ref mat,
            SdfMath.Ellipsoid(s, new Vector3(0.000f, 0.125f, 0.030f), new Vector3(0.120f, 0.105f, 0.130f)),
            MascotMaterial.Shell,
            0.040f);
        SdfMath.SmoothUnion(
            ref d,
            ref mat,
            SdfMath.Ellipsoid(s, new Vector3(0.070f, 0.075f, 0.055f), new Vector3(0.085f, 0.080f, 0.100f)),
            MascotMaterial.ShellRidge,
            0.032f);

        // Cream brim arches over the dark opening; wobbles during the gear micro scene.
        Vector3 sb = s;
        if (gear > 0f)
        {
            sb.Y -= 0.022f * gear;
            sb.X += 0.010f * (gear - 0.55f);
        }

        SdfMath.SmoothUnion(
            ref d,
            ref mat,
            SdfMath.Ellipsoid(sb, new Vector3(0f, -0.035f, 0.155f), new Vector3(0.235f, 0.070f, 0.105f)),
            MascotMaterial.ShellRidge,
            0.034f);

        // Rim ring and dark shell opening under the brim.
        SdfMath.Union(
            ref d,
            ref mat,
            SdfMath.Ellipsoid(q, new Vector3(0f, -0.110f, 0.075f), new Vector3(0.195f, 0.140f, 0.115f)),
            MascotMaterial.ShellRidge);
        SdfMath.Union(
            ref d,
            ref mat,
            SdfMath.Ellipsoid(q, new Vector3(0f, -0.110f, 0.130f), new Vector3(0.158f, 0.105f, 0.095f)),
            MascotMaterial.ShellOpening);

        if (!hidden)
        {
            SdfMath.SmoothUnion(
                ref d,
                ref mat,
                SdfMath.Ellipsoid(q, new Vector3(0f, -0.100f, 0.190f), new Vector3(0.110f, 0.098f, 0.085f)),
                MascotMaterial.Face,
                0.015f);

            for (int side = -1; side <= 1; side += 2)
            {
                float snap = scene.ReducedMotion ? 0f : 0.014f * MathF.Sin((time * 4.4f) + (side * 1.3f));
                Vector3 shoulder = new(side * 0.170f, -0.165f, 0.090f);
                Vector3 elbow = new(side * 0.205f, -0.205f, 0.120f);
                SdfMath.Union(ref d, ref mat, SdfMath.Capsule(q, shoulder, elbow, 0.046f), MascotMaterial.Claw);
                SdfMath.Union(
                    ref d,
                    ref mat,
                    SdfMath.Ellipsoid(q, new Vector3(side * 0.255f, -0.245f, 0.155f), new Vector3(0.082f, 0.070f, 0.078f)),
                    MascotMaterial.Claw);
                SdfMath.Union(
                    ref d,
                    ref mat,
                    SdfMath.Capsule(
                        q,
                        new Vector3(side * 0.225f, -0.225f, 0.165f),
                        new Vector3(side * 0.305f, -0.200f + snap, 0.170f),
                        0.030f),
                    MascotMaterial.Claw);
                SdfMath.Union(
                    ref d,
                    ref mat,
                    SdfMath.Capsule(
                        q,
                        new Vector3(side * 0.225f, -0.265f, 0.165f),
                        new Vector3(side * 0.300f, -0.278f - snap, 0.170f),
                        0.028f),
                    MascotMaterial.Claw);
            }
        }

        material = mat;
        return d;
    }
}
