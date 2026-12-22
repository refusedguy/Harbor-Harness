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
    public float ScaleX;
    public float ScaleY;
    public float OffsetY;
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
        float time = scene.ReducedMotion ? 0f : scene.Time;

        if (scene.Candidate == MascotCandidateId.HarborSeal)
        {
            scene.OffsetY = scene.State == MascotVisualState.Error
                ? (scene.ReducedMotion ? 0.12f : 0.10f + (0.025f * MathF.Sin(time * 4f)))
                : 0f;
            if (scene.State == MascotVisualState.Sleep && !scene.ReducedMotion)
            {
                scene.ScaleY *= 1f + (0.012f * MathF.Sin(time * 1.6f));
            }
        }
        else
        {
            scene.OffsetY = scene.ReducedMotion
                ? 0f
                : 0.012f * MathF.Sin((time * 1.7f) + (scene.Candidate == MascotCandidateId.Portopus ? 0f : 1.2f));
        }
    }

    public static Vector3 ToModel(Vector3 p, in MascotSceneParams scene)
    {
        Vector3 q = p;
        q.Y += scene.OffsetY;
        q.X /= scene.ScaleX;
        q.Y = ((q.Y - WorldPivotY) / scene.ScaleY) + WorldPivotY;
        return q;
    }

    public static float Map(Vector3 p, in MascotSceneParams scene, out int material)
    {
        switch (scene.Candidate)
        {
            case MascotCandidateId.Portopus:
                return MapPortopus(p, in scene, out material);
            case MascotCandidateId.BeaconBuoy:
                return MapBeacon(p, in scene, out material);
            default:
                return MapSeal(p, in scene, out material);
        }
    }

    public static Vector3 BaseColor(int material, in MascotSceneParams scene) => material switch
    {
        MascotMaterial.Fur => new Vector3(0.46f, 0.58f, 0.69f),
        MascotMaterial.Belly => new Vector3(0.86f, 0.83f, 0.72f),
        MascotMaterial.Leather => new Vector3(0.58f, 0.26f, 0.06f),
        MascotMaterial.Gold => new Vector3(0.98f, 0.68f, 0.12f),
        MascotMaterial.Glass => new Vector3(0.08f, 0.28f, 0.44f),
        MascotMaterial.Metal => new Vector3(0.55f, 0.63f, 0.72f),
        MascotMaterial.Tentacle => new Vector3(0.34f, 0.52f, 0.80f),
        MascotMaterial.Lamp => MascotVisualStateInfo.IsAlert(scene.State)
            ? new Vector3(1f, 0.20f, 0.16f)
            : new Vector3(1f, 0.82f, 0.36f),
        MascotMaterial.Tower => new Vector3(0.62f, 0.68f, 0.76f),
        MascotMaterial.Base => new Vector3(0.35f, 0.22f, 0.12f),
        _ => new Vector3(0.5f, 0.5f, 0.5f),
    };

    public static float Gloss(int material) => material switch
    {
        MascotMaterial.Glass => 64f,
        MascotMaterial.Gold => 42f,
        MascotMaterial.Metal => 36f,
        MascotMaterial.Tentacle => 22f,
        MascotMaterial.Lamp => 30f,
        MascotMaterial.Leather => 12f,
        MascotMaterial.Belly => 9f,
        _ => 7f,
    };

    public static float SpecularStrength(int material) => material switch
    {
        MascotMaterial.Glass => 1.05f,
        MascotMaterial.Gold => 0.9f,
        MascotMaterial.Metal => 0.7f,
        MascotMaterial.Tentacle => 0.45f,
        MascotMaterial.Lamp => 0.8f,
        MascotMaterial.Leather => 0.22f,
        MascotMaterial.Belly => 0.18f,
        _ => 0.16f,
    };

    private static float MapSeal(Vector3 p, in MascotSceneParams scene, out int material)
    {
        Vector3 q = ToModel(p, in scene);
        Vector3 headOffset = new(scene.LookX * 0.026f, scene.LookY * 0.012f, 0f);
        Vector3 headCenter = new Vector3(0f, 0.14f, 0.04f) + headOffset;
        Vector3 muzzleCenter = new Vector3(0f, 0.09f, 0.20f) + (headOffset * 0.75f);

        float d = SdfMath.Ellipsoid(q, new Vector3(0f, -0.065f, 0f), new Vector3(0.32f, 0.25f, 0.24f));
        int mat = MascotMaterial.Fur;
        SdfMath.Union(ref d, ref mat, SdfMath.Sphere(q, headCenter, 0.19f), MascotMaterial.Fur);
        SdfMath.Union(ref d, ref mat, SdfMath.Ellipsoid(q, muzzleCenter, new Vector3(0.095f, 0.062f, 0.08f)), MascotMaterial.Belly);
        SdfMath.Union(ref d, ref mat, SdfMath.Ellipsoid(q, new Vector3(-0.30f, -0.20f, 0.04f), new Vector3(0.095f, 0.055f, 0.12f)), MascotMaterial.Fur);
        SdfMath.Union(ref d, ref mat, SdfMath.Ellipsoid(q, new Vector3(0.30f, -0.20f, 0.04f), new Vector3(0.095f, 0.055f, 0.12f)), MascotMaterial.Fur);
        SdfMath.Union(
            ref d,
            ref mat,
            SdfMath.Capsule(q, new Vector3(0.20f, -0.28f, -0.13f), new Vector3(0.52f, -0.15f, -0.08f), 0.06f),
            MascotMaterial.Fur);
        SdfMath.Union(
            ref d,
            ref mat,
            SdfMath.TorusZ(q, new Vector3(0.21f, -0.01f, 0.25f), 0.045f, 0.014f),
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

    private static float MapPortopus(Vector3 p, in MascotSceneParams scene, out int material)
    {
        Vector3 q = ToModel(p, in scene);
        float d = SdfMath.Sphere(q, new Vector3(0f, 0.09f, 0.01f), 0.24f);
        int mat = MascotMaterial.Glass;
        SdfMath.Union(
            ref d,
            ref mat,
            SdfMath.TorusZ(q, new Vector3(0f, 0.09f, 0.18f), 0.195f, 0.026f),
            MascotMaterial.Metal);

        float time = scene.ReducedMotion ? 0f : scene.Time;
        float toolLift = Math.Clamp(scene.ActiveTools, 0, 4) * 0.018f;
        float subWave = Math.Clamp(scene.ActiveSubagents, 0, 4) * 0.010f;
        for (int i = 0; i < 6; i++)
        {
            float baseX = -0.15f + (i * 0.06f);
            float phase = (i * 1.1f) + (time * (1.6f + (i * 0.12f)));
            Vector3 start = new(baseX, -0.10f, 0.02f + ((i & 1) * 0.03f));
            Vector3 mid = new(
                baseX + (MathF.Sin(phase) * (0.07f + subWave)),
                -0.22f - toolLift,
                0.05f + (MathF.Cos(phase) * 0.05f));
            Vector3 tip = new(
                (baseX * 1.8f) + (MathF.Sin(phase + 1.2f) * 0.09f),
                -0.30f - toolLift + (MathF.Cos(phase) * 0.03f),
                0.02f + (MathF.Sin(phase) * 0.06f));
            SdfMath.Union(ref d, ref mat, SdfMath.Capsule(q, start, mid, 0.042f), MascotMaterial.Tentacle);
            SdfMath.Union(ref d, ref mat, SdfMath.Capsule(q, mid, tip, 0.034f), MascotMaterial.Tentacle);
        }

        material = mat;
        return d;
    }

    private static float MapBeacon(Vector3 p, in MascotSceneParams scene, out int material)
    {
        Vector3 q = ToModel(p, in scene);
        float d = SdfMath.CylinderY(q, new Vector3(0f, -0.24f, 0f), 0.23f, 0.055f);
        int mat = MascotMaterial.Base;
        SdfMath.Union(ref d, ref mat, SdfMath.CylinderY(q, new Vector3(0f, -0.04f, 0f), 0.125f, 0.16f), MascotMaterial.Tower);
        SdfMath.Union(ref d, ref mat, SdfMath.Sphere(q, new Vector3(0f, 0.20f, 0f), 0.105f), MascotMaterial.Lamp);
        SdfMath.Union(ref d, ref mat, SdfMath.CylinderY(q, new Vector3(0f, 0.315f, 0f), 0.055f, 0.02f), MascotMaterial.Metal);
        material = mat;
        return d;
    }
}
