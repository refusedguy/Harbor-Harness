using System;
using System.Numerics;

namespace Harbor.Tui.CellForge.Brand;

/// <summary>Primitive shape kinds accepted by the custom SDF mascot constructor.</summary>
public enum MascotSdfPrimitiveKind : byte
{
    /// <summary>Sphere centered at (X, Y, Z) with radius R1.</summary>
    Sphere = 0,

    /// <summary>Rounded capsule from (X, Y, Z) to (X2, Y2, Z2) with radius R1.</summary>
    Capsule = 1,

    /// <summary>Axis-aligned ellipsoid at (X, Y, Z) with radii (R1, R2, R3).</summary>
    Ellipsoid = 2,

    /// <summary>Rounded box at (X, Y, Z) with half-extents (R1, R2, R3).</summary>
    Box = 3,

    /// <summary>Torus around Z at (X, Y, Z) with major radius R1 and tube R2.</summary>
    Torus = 4,

    /// <summary>Tapered capsule/cone from (X, Y, Z) radius R1 to (X2, Y2, Z2) radius R2.</summary>
    Cone = 5,
}

/// <summary>One bounded 3D primitive in a custom SDF mascot model.</summary>
public sealed class MascotSdfPrimitive
{
    /// <summary>Shape kind.</summary>
    public MascotSdfPrimitiveKind Kind { get; init; }

    /// <summary>Primary center X.</summary>
    public float X { get; init; }

    /// <summary>Primary center Y.</summary>
    public float Y { get; init; }

    /// <summary>Primary center Z.</summary>
    public float Z { get; init; }

    /// <summary>Secondary point X (capsule/cone end).</summary>
    public float X2 { get; init; }

    /// <summary>Secondary point Y (capsule/cone end).</summary>
    public float Y2 { get; init; }

    /// <summary>Secondary point Z (capsule/cone end).</summary>
    public float Z2 { get; init; }

    /// <summary>Primary radius or half-extent X.</summary>
    public float R1 { get; init; } = 0.1f;

    /// <summary>Secondary radius or half-extent Y.</summary>
    public float R2 { get; init; } = 0.1f;

    /// <summary>Tertiary radius or half-extent Z (or cone end radius).</summary>
    public float R3 { get; init; } = 0.1f;

    /// <summary>Smooth-union blend radius against the accumulated model (0 = hard union).</summary>
    public float SmoothK { get; init; }

    /// <summary>Base red channel in [0, 1].</summary>
    public float ColorR { get; init; } = 0.5f;

    /// <summary>Base green channel in [0, 1].</summary>
    public float ColorG { get; init; } = 0.5f;

    /// <summary>Base blue channel in [0, 1].</summary>
    public float ColorB { get; init; } = 0.5f;

    /// <summary>True for self-lit primitives such as eyes, lamps or sparks.</summary>
    public bool Emissive { get; init; }

    /// <summary>Phong gloss exponent used by the renderer.</summary>
    public float Gloss { get; init; } = 16f;

    /// <summary>Optional visual state this primitive is visible in; null means every state.</summary>
    public MascotVisualState? VisibleInState { get; init; }

    /// <summary>Optional time pulse amplitude added to the SDF for animated accessories.</summary>
    public float Pulse { get; init; }
}

/// <summary>Result of evaluating a custom SDF model at one world point.</summary>
public readonly struct MascotSdfSample
{
    /// <summary>Signed distance to the union of primitives.</summary>
    public readonly float Distance;

    /// <summary>Base red channel of the closest/winning primitive.</summary>
    public readonly float R;

    /// <summary>Base green channel of the closest/winning primitive.</summary>
    public readonly float G;

    /// <summary>Base blue channel of the closest/winning primitive.</summary>
    public readonly float B;

    /// <summary>True when the winning primitive is emissive.</summary>
    public readonly bool Emissive;

    /// <summary>Gloss exponent of the winning primitive.</summary>
    public readonly float Gloss;

    /// <summary>True when at least one primitive was visible for the state.</summary>
    public readonly bool Valid;

    /// <summary>Creates a sample.</summary>
    public MascotSdfSample(
        float distance,
        float r,
        float g,
        float b,
        bool emissive,
        float gloss,
        bool valid)
    {
        Distance = distance;
        R = r;
        G = g;
        B = b;
        Emissive = emissive;
        Gloss = gloss;
        Valid = valid;
    }

    /// <summary>Empty sample far from every primitive.</summary>
    public static MascotSdfSample Empty => new(4f, 0f, 0f, 0f, false, 8f, false);
}

/// <summary>
/// Bounded, immutable custom SDF mascot description rendered by the same
/// raymarcher as the built-in characters. Steady-state evaluation allocates
/// nothing; limits are enforced by the pack parser before construction.
/// </summary>
public sealed class MascotSdfModel
{
    /// <summary>Hard cap on declared primitives per custom mascot.</summary>
    public const int MaxPrimitives = 24;

    private static readonly MascotSdfPrimitive[] EmptyPrimitives = [];

    private bool _boundsComputed;
    private bool _boundsValid;
    private float _minX;
    private float _minY;
    private float _minZ;
    private float _maxX;
    private float _maxY;
    private float _maxZ;

    /// <summary>Primitive array (bounded by <see cref="MaxPrimitives" />).</summary>
    public MascotSdfPrimitive[] Primitives { get; init; } = EmptyPrimitives;

    /// <summary>Whether the scene draws the shared water strip.</summary>
    public bool Water { get; init; } = true;

    /// <summary>Whether the scene emits shared particles.</summary>
    public bool Particles { get; init; } = true;

    /// <summary>Uniform model scale applied before primitive evaluation.</summary>
    public float Scale { get; init; } = 1f;

    /// <summary>Vertical offset applied to the model.</summary>
    public float OffsetY { get; init; }

    /// <summary>
    /// Returns the cached world-space bounding box of every primitive including
    /// scale, offsetY and pulse amplitude. Allocation-free after first call.
    /// </summary>
    internal bool TryGetWorldBounds(
        out float minX,
        out float minY,
        out float minZ,
        out float maxX,
        out float maxY,
        out float maxZ)
    {
        if (!_boundsComputed)
        {
            ComputeWorldBounds();
        }

        minX = _minX;
        minY = _minY;
        minZ = _minZ;
        maxX = _maxX;
        maxY = _maxY;
        maxZ = _maxZ;
        return _boundsValid;
    }

    private void ComputeWorldBounds()
    {
        MascotSdfPrimitive[] primitives = Primitives;
        if (primitives is null || primitives.Length == 0)
        {
            _boundsComputed = true;
            _boundsValid = false;
            return;
        }

        float loX = float.MaxValue;
        float loY = float.MaxValue;
        float loZ = float.MaxValue;
        float hiX = float.MinValue;
        float hiY = float.MinValue;
        float hiZ = float.MinValue;
        for (int i = 0; i < primitives.Length; i++)
        {
            MascotSdfPrimitive primitive = primitives[i];
            if (primitive is null)
            {
                continue;
            }

            float r1 = MathF.Max(0.001f, primitive.R1);
            float r2 = MathF.Max(0.001f, primitive.R2);
            float r3 = MathF.Max(0.001f, primitive.R3);
            float pulse = MathF.Max(0f, primitive.Pulse);
            float ax = primitive.X;
            float ay = primitive.Y;
            float az = primitive.Z;
            float bx = primitive.X2;
            float by = primitive.Y2;
            float bz = primitive.Z2;
            float minLocalX;
            float minLocalY;
            float minLocalZ;
            float maxLocalX;
            float maxLocalY;
            float maxLocalZ;
            switch (primitive.Kind)
            {
                case MascotSdfPrimitiveKind.Capsule:
                case MascotSdfPrimitiveKind.Cone:
                {
                    float ra = r1;
                    float rb = primitive.Kind == MascotSdfPrimitiveKind.Capsule ? r1 : MathF.Max(0.001f, primitive.R2);
                    minLocalX = MathF.Min(ax - ra, bx - rb);
                    minLocalY = MathF.Min(ay - ra, by - rb);
                    minLocalZ = MathF.Min(az - ra, bz - rb);
                    maxLocalX = MathF.Max(ax + ra, bx + rb);
                    maxLocalY = MathF.Max(ay + ra, by + rb);
                    maxLocalZ = MathF.Max(az + ra, bz + rb);
                    break;
                }
                case MascotSdfPrimitiveKind.Ellipsoid:
                case MascotSdfPrimitiveKind.Box:
                    minLocalX = ax - r1;
                    minLocalY = ay - r2;
                    minLocalZ = az - r3;
                    maxLocalX = ax + r1;
                    maxLocalY = ay + r2;
                    maxLocalZ = az + r3;
                    break;
                case MascotSdfPrimitiveKind.Torus:
                {
                    float major = r1;
                    float minor = MathF.Max(0.001f, primitive.R2);
                    minLocalX = ax - major - minor;
                    minLocalY = ay - major - minor;
                    minLocalZ = az - minor;
                    maxLocalX = ax + major + minor;
                    maxLocalY = ay + major + minor;
                    maxLocalZ = az + minor;
                    break;
                }
                default:
                    minLocalX = ax - r1;
                    minLocalY = ay - r1;
                    minLocalZ = az - r1;
                    maxLocalX = ax + r1;
                    maxLocalY = ay + r1;
                    maxLocalZ = az + r1;
                    break;
            }

            minLocalY -= pulse;
            maxLocalY += pulse;
            if (minLocalX < loX)
            {
                loX = minLocalX;
            }

            if (minLocalY < loY)
            {
                loY = minLocalY;
            }

            if (minLocalZ < loZ)
            {
                loZ = minLocalZ;
            }

            if (maxLocalX > hiX)
            {
                hiX = maxLocalX;
            }

            if (maxLocalY > hiY)
            {
                hiY = maxLocalY;
            }

            if (maxLocalZ > hiZ)
            {
                hiZ = maxLocalZ;
            }
        }

        if (loX > hiX)
        {
            _boundsComputed = true;
            _boundsValid = false;
            return;
        }

        float scale = Scale > 0.01f ? Scale : 1f;
        float offsetY = OffsetY;
        _minX = loX * scale;
        _maxX = hiX * scale;
        _minY = (loY * scale) + offsetY;
        _maxY = (hiY * scale) + offsetY;
        _minZ = loZ * scale;
        _maxZ = hiZ * scale;
        _boundsValid = true;
        _boundsComputed = true;
    }

    /// <summary>Evaluates all visible primitives with smooth union.</summary>
    public MascotSdfSample Evaluate(Vector3 p, MascotVisualState state, float time, bool reducedMotion)
    {
        MascotSdfPrimitive[] primitives = Primitives;
        float scale = Scale > 0.01f ? Scale : 1f;
        Vector3 q = new(p.X / scale, (p.Y - OffsetY) / scale, p.Z / scale);
        float closest = 4f;
        int winner = -1;
        float ancestor = 4f;
        int ancestorWinner = -1;
        for (int i = 0; i < primitives.Length; i++)
        {
            MascotSdfPrimitive primitive = primitives[i];
            if (primitive.VisibleInState is { } only && only != state)
            {
                continue;
            }

            float d = Distance(q, primitive, time, reducedMotion);
            if (d < closest)
            {
                closest = d;
                winner = i;
            }

            if (ancestorWinner < 0)
            {
                ancestor = d;
                ancestorWinner = i;
                continue;
            }

            float k = MathF.Max(0f, primitive.SmoothK);
            if (k > 0f)
            {
                float h = Math.Clamp(0.5f + (0.5f * (ancestor - d) / k), 0f, 1f);
                float blended = (d * (1f - h)) + (ancestor * h) - (k * h * (1f - h));
                if (blended < ancestor)
                {
                    ancestor = blended;
                }
            }
            else if (d < ancestor)
            {
                ancestor = d;
            }
        }

        if (winner < 0)
        {
            return MascotSdfSample.Empty;
        }

        MascotSdfPrimitive hitPrimitive = primitives[winner];
        return new MascotSdfSample(
            ancestor * scale,
            hitPrimitive.ColorR,
            hitPrimitive.ColorG,
            hitPrimitive.ColorB,
            hitPrimitive.Emissive,
            hitPrimitive.Gloss,
            true);
    }

    private static float Distance(Vector3 p, MascotSdfPrimitive primitive, float time, bool reducedMotion)
    {
        Vector3 a = new(primitive.X, primitive.Y, primitive.Z);
        float pulse = primitive.Pulse;
        if (pulse > 0f && !reducedMotion)
        {
            a.Y += MathF.Sin(time * 2.6f) * pulse;
        }

        float d = primitive.Kind switch
        {
            MascotSdfPrimitiveKind.Capsule => Capsule(
                p,
                a,
                new Vector3(primitive.X2, primitive.Y2, primitive.Z2),
                MathF.Max(0.001f, primitive.R1)),
            MascotSdfPrimitiveKind.Ellipsoid => Ellipsoid(
                p,
                a,
                new Vector3(
                    MathF.Max(0.001f, primitive.R1),
                    MathF.Max(0.001f, primitive.R2),
                    MathF.Max(0.001f, primitive.R3))),
            MascotSdfPrimitiveKind.Box => Box(
                p,
                a,
                new Vector3(
                    MathF.Max(0.001f, primitive.R1),
                    MathF.Max(0.001f, primitive.R2),
                    MathF.Max(0.001f, primitive.R3))),
            MascotSdfPrimitiveKind.Torus => TorusZ(
                p,
                a,
                MathF.Max(0.001f, primitive.R1),
                MathF.Max(0.001f, primitive.R2)),
            MascotSdfPrimitiveKind.Cone => TaperedCapsule(
                p,
                a,
                new Vector3(primitive.X2, primitive.Y2, primitive.Z2),
                MathF.Max(0.001f, primitive.R1),
                MathF.Max(0.001f, primitive.R2)),
            _ => (p - a).Length() - MathF.Max(0.001f, primitive.R1),
        };
        return d;
    }

    private static float Capsule(Vector3 p, Vector3 a, Vector3 b, float radius)
    {
        Vector3 pa = p - a;
        Vector3 ba = b - a;
        float denominator = Vector3.Dot(ba, ba);
        float h = denominator <= 1e-6f ? 0f : Math.Clamp(Vector3.Dot(pa, ba) / denominator, 0f, 1f);
        return (pa - (ba * h)).Length() - radius;
    }

    private static float TaperedCapsule(Vector3 p, Vector3 a, Vector3 b, float radiusA, float radiusB)
    {
        Vector3 pa = p - a;
        Vector3 ba = b - a;
        float denominator = Vector3.Dot(ba, ba);
        float h = denominator <= 1e-6f ? 0f : Math.Clamp(Vector3.Dot(pa, ba) / denominator, 0f, 1f);
        float radius = radiusA + ((radiusB - radiusA) * h);
        return (pa - (ba * h)).Length() - radius;
    }

    private static float Ellipsoid(Vector3 p, Vector3 center, Vector3 radii)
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

    private static float Box(Vector3 p, Vector3 center, Vector3 halfExtents)
    {
        Vector3 q = new(
            MathF.Abs(p.X - center.X) - halfExtents.X,
            MathF.Abs(p.Y - center.Y) - halfExtents.Y,
            MathF.Abs(p.Z - center.Z) - halfExtents.Z);
        Vector3 outside = new(MathF.Max(q.X, 0f), MathF.Max(q.Y, 0f), MathF.Max(q.Z, 0f));
        return outside.Length() + MathF.Min(MathF.Max(q.X, MathF.Max(q.Y, q.Z)), 0f);
    }

    private static float TorusZ(Vector3 p, Vector3 center, float majorRadius, float minorRadius)
    {
        Vector3 q = p - center;
        float ring = MathF.Sqrt((q.X * q.X) + (q.Y * q.Y)) - majorRadius;
        return MathF.Sqrt((ring * ring) + (q.Z * q.Z)) - minorRadius;
    }
}
