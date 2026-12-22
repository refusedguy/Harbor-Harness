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

    public static float Box(Vector3 p, Vector3 center, Vector3 halfExtents)
    {
        Vector3 q = new(
            MathF.Abs(p.X - center.X) - halfExtents.X,
            MathF.Abs(p.Y - center.Y) - halfExtents.Y,
            MathF.Abs(p.Z - center.Z) - halfExtents.Z);
        Vector3 outside = new(MathF.Max(q.X, 0f), MathF.Max(q.Y, 0f), MathF.Max(q.Z, 0f));
        return outside.Length() + MathF.Min(MathF.Max(q.X, MathF.Max(q.Y, q.Z)), 0f);
    }

    public static float Octahedron(Vector3 p, Vector3 center, float radius)
    {
        Vector3 q = p - center;
        float sum = MathF.Abs(q.X) + MathF.Abs(q.Y) + MathF.Abs(q.Z);
        return (sum - radius) * 0.57735026f;
    }

    public static void Union(ref float distance, ref int material, float otherDistance, int otherMaterial)
    {
        if (otherDistance < distance)
        {
            distance = otherDistance;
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
        scene.OffsetY = scene.ReducedMotion ? 0f : 0.010f * MathF.Sin((time * 1.7f) + phase);

        if (scene.State == MascotVisualState.Sleep)
        {
            scene.Brightness = 0.55f;
            scene.OffsetY += 0.025f;
            scene.Tilt = 0.05f;
            if (!scene.ReducedMotion)
            {
                scene.ScaleY *= 1f + (0.014f * MathF.Sin(time * 1.4f));
            }
        }
        else if (scene.State is MascotVisualState.Error or MascotVisualState.Abort)
        {
            if (scene.Candidate != MascotCandidateId.HermitShell)
            {
                scene.OffsetY += scene.ReducedMotion ? 0.10f : 0.10f + (0.025f * MathF.Sin(time * 4f));
            }
        }
        else if (scene.State == MascotVisualState.Compacting)
        {
            scene.ScaleX *= scene.ReducedMotion ? 0.74f : 0.72f + (0.03f * MathF.Sin(time * 5f));
            scene.ScaleY *= 1.05f;
        }
        else if (scene.State == MascotVisualState.CacheJackpot)
        {
            scene.OffsetY -= scene.ReducedMotion ? 0.025f : 0.045f * MathF.Abs(MathF.Sin(time * 6f));
        }
        else if (scene.State == MascotVisualState.UserTyping)
        {
            scene.Tilt = scene.ReducedMotion ? 0.08f : 0.10f + (0.07f * MathF.Sin(time * 2.4f));
            scene.LookX = Math.Clamp(
                scene.LookX + (scene.ReducedMotion ? 0.35f : 0.35f + (0.15f * MathF.Sin(time * 3f))),
                -1f,
                1f);
        }
        else if (scene.State == MascotVisualState.Undo)
        {
            scene.OffsetY -= 0.018f;
            scene.Tilt = -0.04f;
        }

        if (scene.State == MascotVisualState.Idle && !scene.ReducedMotion)
        {
            switch (scene.IdleMicroScene)
            {
                case 0:
                    scene.ScaleY *= 1f + (0.012f * MathF.Sin(time * 1.5f));
                    break;
                case 1:
                    scene.LookX = Math.Clamp(scene.LookX + (0.75f * MathF.Sin(time * 0.8f)), -1f, 1f);
                    break;
                case 2:
                    scene.OffsetY += 0.006f * MathF.Sin(time * 2.6f);
                    break;
                default:
                    scene.ScaleY *= 1f + (0.020f * MathF.Abs(MathF.Sin(time * 1.1f)));
                    break;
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
        MascotMaterial.Fur => new Vector3(0.46f, 0.58f, 0.69f),
        MascotMaterial.Belly => new Vector3(0.86f, 0.83f, 0.72f),
        MascotMaterial.Leather => new Vector3(0.58f, 0.26f, 0.06f),
        MascotMaterial.Gold => new Vector3(0.98f, 0.68f, 0.12f),
        MascotMaterial.Glass => new Vector3(0.06f, 0.20f, 0.34f),
        MascotMaterial.Metal => new Vector3(0.55f, 0.63f, 0.72f),
        MascotMaterial.Tentacle => new Vector3(0.82f, 0.30f, 0.95f),
        MascotMaterial.Tentacle2 => new Vector3(0.98f, 0.36f, 0.58f),
        MascotMaterial.Lamp => scene.State switch
        {
            MascotVisualState.Sleep => new Vector3(0.62f, 0.45f, 0.20f),
            MascotVisualState.Reconnecting or MascotVisualState.Error or MascotVisualState.Abort => new Vector3(1f, 0.20f, 0.16f),
            MascotVisualState.CacheJackpot => new Vector3(1f, 0.88f, 0.42f),
            MascotVisualState.Approval or MascotVisualState.Compacting => new Vector3(1f, 0.72f, 0.28f),
            MascotVisualState.Idle
                or MascotVisualState.Thinking
                or MascotVisualState.Working
                or MascotVisualState.Subagents
                or MascotVisualState.UserTyping
                or MascotVisualState.Streaming
                or MascotVisualState.ToolRead
                or MascotVisualState.ToolEdit
                or MascotVisualState.ToolBash
                or MascotVisualState.HighContext
                or MascotVisualState.Success
                or MascotVisualState.Boop
                or MascotVisualState.Restored
                or MascotVisualState.Undo => scene.CacheHitRatio > MascotPalette.CacheBoostThreshold
                    ? new Vector3(1f, 0.86f, 0.42f)
                    : new Vector3(1f, 0.78f, 0.34f),
            _ => scene.CacheHitRatio > MascotPalette.CacheBoostThreshold
                ? new Vector3(1f, 0.86f, 0.42f)
                : new Vector3(1f, 0.78f, 0.34f),
        },
        MascotMaterial.Tower => new Vector3(0.78f, 0.82f, 0.88f),
        MascotMaterial.TowerStripe => new Vector3(0.84f, 0.24f, 0.20f),
        MascotMaterial.Base => new Vector3(0.40f, 0.13f, 0.16f),
        MascotMaterial.Helmet => new Vector3(0.30f, 0.76f, 0.90f),
        MascotMaterial.CatFur => new Vector3(0.78f, 0.56f, 0.34f),
        MascotMaterial.CatBelly => new Vector3(0.95f, 0.90f, 0.80f),
        MascotMaterial.Cap => new Vector3(0.10f, 0.18f, 0.32f),
        MascotMaterial.Shell => new Vector3(0.52f, 0.58f, 0.76f),
        MascotMaterial.ShellRidge => new Vector3(0.74f, 0.82f, 0.94f),
        MascotMaterial.Claw => new Vector3(0.96f, 0.46f, 0.24f),
        MascotMaterial.EyeStalk => new Vector3(0.92f, 0.78f, 0.45f),
        MascotMaterial.EyeGlow => scene.State switch
        {
            MascotVisualState.Approval => new Vector3(1f, 0.68f, 0.20f),
            MascotVisualState.Reconnecting or MascotVisualState.Error or MascotVisualState.Abort => new Vector3(1f, 0.27f, 0.24f),
            MascotVisualState.Sleep => new Vector3(0.55f, 0.62f, 0.70f),
            MascotVisualState.Idle
                or MascotVisualState.Thinking
                or MascotVisualState.Working
                or MascotVisualState.Subagents
                or MascotVisualState.Boop
                or MascotVisualState.UserTyping
                or MascotVisualState.Streaming
                or MascotVisualState.ToolRead
                or MascotVisualState.ToolEdit
                or MascotVisualState.ToolBash
                or MascotVisualState.CacheJackpot
                or MascotVisualState.HighContext
                or MascotVisualState.Compacting
                or MascotVisualState.Success
                or MascotVisualState.Restored
                or MascotVisualState.Undo => new Vector3(0.78f, 0.97f, 1f),
            _ => new Vector3(0.78f, 0.97f, 1f),
        },
        MascotMaterial.Orbiter => new Vector3(0.47f, 0.86f, 0.98f),
        _ => new Vector3(0.5f, 0.5f, 0.5f),
    };

    public static bool IsEmissive(int material) =>
        material is MascotMaterial.Lamp or MascotMaterial.EyeGlow or MascotMaterial.Orbiter;

    public static float Gloss(int material) => material switch
    {
        MascotMaterial.Glass => 64f,
        MascotMaterial.Helmet => 54f,
        MascotMaterial.Shell => 48f,
        MascotMaterial.Gold => 42f,
        MascotMaterial.Metal => 36f,
        MascotMaterial.ShellRidge => 42f,
        MascotMaterial.Tentacle or MascotMaterial.Tentacle2 => 28f,
        MascotMaterial.Lamp => 30f,
        MascotMaterial.Claw => 24f,
        MascotMaterial.Leather => 12f,
        MascotMaterial.Belly or MascotMaterial.CatBelly => 9f,
        _ => 7f,
    };

    public static float SpecularStrength(int material) => material switch
    {
        MascotMaterial.Glass => 1.05f,
        MascotMaterial.Helmet => 1.0f,
        MascotMaterial.Shell => 0.98f,
        MascotMaterial.Gold => 0.9f,
        MascotMaterial.Metal => 0.7f,
        MascotMaterial.ShellRidge => 0.85f,
        MascotMaterial.Tentacle or MascotMaterial.Tentacle2 => 0.55f,
        MascotMaterial.Lamp => 0.8f,
        MascotMaterial.Claw => 0.4f,
        MascotMaterial.Leather => 0.22f,
        MascotMaterial.Belly or MascotMaterial.CatBelly => 0.18f,
        _ => 0.16f,
    };

    private static float MapSeal(Vector3 p, MascotSceneParams scene, out int material)
    {
        Vector3 q = ToModel(p, scene);
        Vector3 headOffset = new(scene.LookX * 0.026f, scene.LookY * 0.012f, 0f);
        Vector3 headCenter = new Vector3(0f, 0.14f, 0.04f) + headOffset;
        Vector3 muzzleCenter = new Vector3(0f, 0.09f, 0.20f) + (headOffset * 0.75f);

        float d = SdfMath.Ellipsoid(q, new Vector3(0f, -0.065f, 0f), new Vector3(0.32f, 0.25f, 0.24f));
        int mat = MascotMaterial.Fur;
        SdfMath.Union(ref d, ref mat, SdfMath.Sphere(q, headCenter, 0.19f), MascotMaterial.Fur);
        SdfMath.Union(ref d, ref mat, SdfMath.Ellipsoid(q, muzzleCenter, new Vector3(0.10f, 0.064f, 0.085f)), MascotMaterial.Belly);
        SdfMath.Union(ref d, ref mat, SdfMath.Ellipsoid(q, new Vector3(-0.30f, -0.20f, 0.04f), new Vector3(0.095f, 0.055f, 0.12f)), MascotMaterial.Fur);
        SdfMath.Union(ref d, ref mat, SdfMath.Ellipsoid(q, new Vector3(0.30f, -0.20f, 0.04f), new Vector3(0.095f, 0.055f, 0.12f)), MascotMaterial.Fur);
        SdfMath.Union(
            ref d,
            ref mat,
            SdfMath.Capsule(q, new Vector3(0.20f, -0.28f, -0.13f), new Vector3(0.52f, -0.14f, -0.08f), 0.06f),
            MascotMaterial.Fur);
        SdfMath.Union(
            ref d,
            ref mat,
            SdfMath.Sphere(q, new Vector3(0.52f, -0.14f, -0.08f), 0.055f),
            MascotMaterial.Belly);
        SdfMath.Union(
            ref d,
            ref mat,
            SdfMath.TorusZ(q, new Vector3(0.21f, -0.01f, 0.25f), 0.045f, 0.014f),
            MascotMaterial.Gold);
        SdfMath.Union(
            ref d,
            ref mat,
            SdfMath.Capsule(q, new Vector3(-0.22f, 0.015f, 0.22f), new Vector3(0.24f, -0.125f, 0.20f), 0.024f),
            MascotMaterial.Leather);
        SdfMath.Union(
            ref d,
            ref mat,
            SdfMath.Sphere(q, new Vector3(0.04f, -0.065f, 0.225f), 0.030f),
            MascotMaterial.Gold);

        if ((mat == MascotMaterial.Fur || mat == MascotMaterial.Belly)
            && q.Z > -0.08f
            && MathF.Abs(q.Y + 0.045f + (q.X * 0.20f)) < 0.045f)
        {
            mat = MascotMaterial.Leather;
        }

        material = mat;
        return d;
    }

    private static float MapPortopus(Vector3 p, MascotSceneParams scene, out int material)
    {
        Vector3 q = ToModel(p, scene);
        float time = scene.Time;
        float d = SdfMath.Sphere(q, new Vector3(0f, 0.10f, 0.02f), 0.235f);
        int mat = MascotMaterial.Helmet;

        SdfMath.Union(
            ref d,
            ref mat,
            SdfMath.Ellipsoid(q, new Vector3(0f, 0.05f, 0.19f), new Vector3(0.155f, 0.115f, 0.070f)),
            MascotMaterial.Glass);
        SdfMath.Union(
            ref d,
            ref mat,
            SdfMath.TorusZ(q, new Vector3(0f, 0.10f, 0.175f), 0.200f, 0.026f),
            MascotMaterial.Metal);
        SdfMath.Union(
            ref d,
            ref mat,
            SdfMath.CylinderY(q, new Vector3(0f, -0.135f, 0.01f), 0.135f, 0.035f),
            MascotMaterial.Metal);
        SdfMath.Union(
            ref d,
            ref mat,
            SdfMath.Sphere(q, new Vector3(0f, 0.315f, 0.02f), 0.034f),
            MascotMaterial.Gold);

        for (int i = 0; i < 4; i++)
        {
            float angle = (i * 1.5707964f) + 0.7853982f;
            Vector3 bolt = new(MathF.Cos(angle) * 0.200f, 0.10f + (MathF.Sin(angle) * 0.200f), 0.178f);
            SdfMath.Union(ref d, ref mat, SdfMath.Sphere(q, bolt, 0.021f), MascotMaterial.Gold);
        }

        float toolLift = Math.Clamp(scene.ActiveTools, 0, 6) * 0.015f;
        float subSpread = Math.Clamp(scene.ActiveSubagents, 0, 8) * 0.009f;
        int litTips = Math.Clamp(scene.ActiveSubagents, 0, 8);
        for (int i = 0; i < 8; i++)
        {
            float baseX = -0.19f + (i * 0.0542857f);
            float phase = (i * 0.78f) + (time * (1.5f + ((i % 3) * 0.18f)));
            Vector3 start = new(baseX, -0.12f, 0.02f + ((i & 1) * 0.03f));
            float droop = scene.State == MascotVisualState.Sleep ? -0.025f : 0f;
            Vector3 mid = new(
                baseX + (MathF.Sin(phase) * (0.055f + subSpread)),
                -0.22f - toolLift + (MathF.Cos(phase) * 0.020f) + (droop * 0.5f),
                0.05f + (MathF.Cos(phase) * 0.04f));
            Vector3 tip = new(
                (baseX * 1.55f) + (MathF.Sin(phase + 1.15f) * (0.075f + subSpread)),
                -0.305f - toolLift + (MathF.Cos(phase + 1.15f) * 0.035f) + droop,
                0.02f + (MathF.Sin(phase) * 0.055f));
            int tentacleMat = (i & 1) == 0 ? MascotMaterial.Tentacle : MascotMaterial.Tentacle2;
            SdfMath.Union(ref d, ref mat, SdfMath.Capsule(q, start, mid, 0.039f), tentacleMat);
            SdfMath.Union(ref d, ref mat, SdfMath.Capsule(q, mid, tip, 0.031f), tentacleMat);
            if (i < litTips)
            {
                Vector3 light = new(tip.X, tip.Y - 0.012f, tip.Z + 0.028f);
                SdfMath.Union(ref d, ref mat, SdfMath.Sphere(q, light, 0.024f), MascotMaterial.Orbiter);
            }
        }

        material = mat;
        return d;
    }

    private static float MapBeacon(Vector3 p, MascotSceneParams scene, out int material)
    {
        Vector3 q = ToModel(p, scene);
        float d = SdfMath.CylinderY(q, new Vector3(0f, -0.235f, 0f), 0.195f, 0.050f);
        int mat = MascotMaterial.Base;
        SdfMath.Union(ref d, ref mat, SdfMath.CylinderY(q, new Vector3(0f, -0.205f, 0f), 0.198f, 0.018f), MascotMaterial.TowerStripe);
        SdfMath.Union(ref d, ref mat, SdfMath.CylinderY(q, new Vector3(0f, -0.170f, 0f), 0.150f, 0.030f), MascotMaterial.Tower);
        SdfMath.Union(ref d, ref mat, SdfMath.CylinderY(q, new Vector3(0f, 0.010f, 0f), 0.064f, 0.150f), MascotMaterial.Tower);
        SdfMath.Union(ref d, ref mat, SdfMath.CylinderY(q, new Vector3(0f, -0.045f, 0f), 0.068f, 0.024f), MascotMaterial.TowerStripe);
        SdfMath.Union(ref d, ref mat, SdfMath.CylinderY(q, new Vector3(0f, 0.075f, 0f), 0.112f, 0.014f), MascotMaterial.Metal);
        SdfMath.Union(ref d, ref mat, SdfMath.CylinderY(q, new Vector3(0f, 0.130f, 0f), 0.100f, 0.046f), MascotMaterial.Tower);
        SdfMath.Union(ref d, ref mat, SdfMath.CylinderY(q, new Vector3(0f, 0.195f, 0f), 0.082f, 0.024f), MascotMaterial.Metal);
        SdfMath.Union(ref d, ref mat, SdfMath.Sphere(q, new Vector3(0f, 0.242f, 0f), 0.076f), MascotMaterial.Lamp);
        SdfMath.Union(ref d, ref mat, SdfMath.CylinderY(q, new Vector3(0f, 0.312f, 0f), 0.024f, 0.016f), MascotMaterial.Gold);
        SdfMath.Union(ref d, ref mat, SdfMath.Sphere(q, new Vector3(0f, 0.332f, 0f), 0.014f), MascotMaterial.Gold);

        material = mat;
        return d;
    }

    private static float MapBosunCat(Vector3 p, MascotSceneParams scene, out int material)
    {
        Vector3 q = ToModel(p, scene);
        float time = scene.Time;
        Vector3 headOffset = new(scene.LookX * 0.022f, scene.LookY * 0.008f, 0f);
        Vector3 headCenter = new Vector3(0f, 0.13f, 0.04f) + headOffset;
        Vector3 capShift = new(-0.045f, 0f, 0f);

        float d = SdfMath.Ellipsoid(q, new Vector3(0f, -0.08f, 0f), new Vector3(0.22f, 0.20f, 0.20f));
        int mat = MascotMaterial.CatFur;
        SdfMath.Union(ref d, ref mat, SdfMath.Ellipsoid(q, new Vector3(0f, -0.06f, 0.17f), new Vector3(0.13f, 0.13f, 0.08f)), MascotMaterial.CatBelly);
        SdfMath.Union(ref d, ref mat, SdfMath.Ellipsoid(q, headCenter, new Vector3(0.17f, 0.155f, 0.16f)), MascotMaterial.CatFur);
        SdfMath.Union(
            ref d,
            ref mat,
            SdfMath.Ellipsoid(q, new Vector3(0f, 0.075f, 0.185f) + (headOffset * 0.75f), new Vector3(0.078f, 0.052f, 0.068f)),
            MascotMaterial.CatBelly);
        SdfMath.Union(ref d, ref mat, SdfMath.Ellipsoid(q, new Vector3(-0.10f, -0.245f, 0.12f), new Vector3(0.07f, 0.042f, 0.07f)), MascotMaterial.CatBelly);
        SdfMath.Union(ref d, ref mat, SdfMath.Ellipsoid(q, new Vector3(0.10f, -0.245f, 0.12f), new Vector3(0.07f, 0.042f, 0.07f)), MascotMaterial.CatBelly);

        for (int side = -1; side <= 1; side += 2)
        {
            Vector3 earBase = new((side * 0.105f) + headOffset.X, 0.235f + headOffset.Y, 0.02f);
            Vector3 earTip = new((side * 0.145f) + headOffset.X, 0.308f + headOffset.Y, 0f);
            SdfMath.Union(ref d, ref mat, SdfMath.Capsule(q, earBase, earTip, 0.035f), MascotMaterial.CatFur);
            Vector3 innerTip = new(earTip.X, earTip.Y - 0.015f, earTip.Z + 0.030f);
            SdfMath.Union(ref d, ref mat, SdfMath.Capsule(q, earBase + new Vector3(0f, 0.015f, 0.025f), innerTip, 0.018f), MascotMaterial.CatBelly);
        }

        float tailPhase = time * 2.0f;
        Vector3 tailBase = new(0.17f, -0.20f, -0.05f);
        Vector3 tailMid = new(0.36f + (MathF.Sin(tailPhase) * 0.045f), -0.12f + (MathF.Cos(tailPhase) * 0.025f), -0.02f);
        Vector3 tailTip = new(0.50f, -0.01f + (MathF.Sin(tailPhase + 0.8f) * 0.045f), 0.02f);
        SdfMath.Union(ref d, ref mat, SdfMath.Capsule(q, tailBase, tailMid, 0.045f), MascotMaterial.CatFur);
        SdfMath.Union(ref d, ref mat, SdfMath.Capsule(q, tailMid, tailTip, 0.032f), MascotMaterial.CatFur);

        Vector3 capCenter = new Vector3(0f, 0.285f, 0.02f) + capShift + (headOffset * 0.35f);
        SdfMath.Union(ref d, ref mat, SdfMath.CylinderY(q, capCenter, 0.130f, 0.034f), MascotMaterial.Cap);
        SdfMath.Union(
            ref d,
            ref mat,
            SdfMath.Ellipsoid(q, new Vector3(-0.04f, 0.256f, 0.125f) + (headOffset * 0.35f), new Vector3(0.160f, 0.022f, 0.085f)),
            MascotMaterial.Cap);
        SdfMath.Union(
            ref d,
            ref mat,
            SdfMath.CylinderY(q, new Vector3(capCenter.X, 0.258f, capCenter.Z), 0.134f, 0.010f),
            MascotMaterial.Gold);
        SdfMath.Union(
            ref d,
            ref mat,
            SdfMath.Sphere(q, new Vector3(-0.012f, 0.285f, 0.136f) + (headOffset * 0.35f), 0.025f),
            MascotMaterial.Gold);

        Vector3 anchor = new(0f, 0f, 0.252f);
        SdfMath.Union(ref d, ref mat, SdfMath.Capsule(q, anchor + new Vector3(0f, -0.015f, 0f), anchor + new Vector3(0f, -0.125f, 0f), 0.012f), MascotMaterial.Gold);
        SdfMath.Union(ref d, ref mat, SdfMath.Capsule(q, anchor + new Vector3(-0.045f, -0.045f, 0f), anchor + new Vector3(0.045f, -0.045f, 0f), 0.010f), MascotMaterial.Gold);
        SdfMath.Union(ref d, ref mat, SdfMath.Capsule(q, anchor + new Vector3(0f, -0.125f, 0f), anchor + new Vector3(-0.055f, -0.080f, 0f), 0.012f), MascotMaterial.Gold);
        SdfMath.Union(ref d, ref mat, SdfMath.Capsule(q, anchor + new Vector3(0f, -0.125f, 0f), anchor + new Vector3(0.055f, -0.080f, 0f), 0.012f), MascotMaterial.Gold);
        SdfMath.Union(ref d, ref mat, SdfMath.TorusZ(q, anchor + new Vector3(0f, 0.002f, 0f), 0.022f, 0.009f), MascotMaterial.Gold);

        material = mat;
        return d;
    }

    private static float MapHermitShell(Vector3 p, MascotSceneParams scene, out int material)
    {
        Vector3 q = ToModel(p, scene);
        float time = scene.Time;
        bool hidden = scene.State is MascotVisualState.Approval
            or MascotVisualState.Error
            or MascotVisualState.Abort;
        float breathe = !scene.ReducedMotion && !hidden ? 0.006f * MathF.Sin(time * 2.2f) : 0f;

        float d = SdfMath.Octahedron(q, new Vector3(0f, -0.04f, 0f), 0.270f + breathe);
        int mat = MascotMaterial.Shell;
        SdfMath.Union(ref d, ref mat, SdfMath.Box(q, new Vector3(0f, -0.04f, 0f), new Vector3(0.19f, 0.17f, 0.18f)), MascotMaterial.Shell);
        SdfMath.Union(ref d, ref mat, SdfMath.TorusZ(q, new Vector3(0f, -0.04f, 0.145f), 0.145f, 0.018f), MascotMaterial.ShellRidge);

        if (!hidden)
        {
            for (int side = -1; side <= 1; side += 2)
            {
                Vector3 stalkBase = new(side * 0.075f, 0.10f, 0.10f);
                Vector3 stalkTip = new(side * 0.105f, 0.265f, 0.145f);
                SdfMath.Union(ref d, ref mat, SdfMath.Capsule(q, stalkBase, stalkTip, 0.017f), MascotMaterial.EyeStalk);
                SdfMath.Union(ref d, ref mat, SdfMath.Sphere(q, stalkTip, 0.032f), MascotMaterial.EyeGlow);

                float snap = scene.ReducedMotion ? 0f : 0.010f * MathF.Sin(time * 4f + side);
                Vector3 shoulder = new(side * 0.17f, -0.10f, 0.06f);
                Vector3 elbow = new(side * 0.30f, -0.04f, 0.12f);
                Vector3 wrist = new(side * (0.33f + snap), 0.02f, 0.15f);
                SdfMath.Union(ref d, ref mat, SdfMath.Capsule(q, shoulder, elbow, 0.038f), MascotMaterial.Claw);
                SdfMath.Union(ref d, ref mat, SdfMath.Capsule(q, elbow, wrist, 0.032f), MascotMaterial.Claw);
                SdfMath.Union(
                    ref d,
                    ref mat,
                    SdfMath.Capsule(q, wrist, new Vector3(side * (0.37f + snap), 0.075f, 0.17f), 0.022f),
                    MascotMaterial.Claw);
                SdfMath.Union(
                    ref d,
                    ref mat,
                    SdfMath.Capsule(q, wrist, new Vector3(side * 0.30f, 0.085f, 0.18f), 0.020f),
                    MascotMaterial.Claw);
            }
        }
        else
        {
            for (int side = -1; side <= 1; side += 2)
            {
                Vector3 eye = new(side * 0.075f, 0.145f, 0.175f);
                SdfMath.Union(ref d, ref mat, SdfMath.Sphere(q, eye, 0.030f), MascotMaterial.EyeGlow);
            }
        }

        material = mat;
        return d;
    }
}
