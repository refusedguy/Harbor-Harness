using System;

namespace Harbor.Tui.CellForge.Brand;

/// <summary>
/// Deterministic idle micro-scene timing shared by geometry, overlays and
/// braille layers. Pure functions only so the render path stays allocation-free.
/// </summary>
internal static class MascotBehavior
{
    public const int LookAroundScene = 0;
    public const int CatchBubbleScene = 1;
    public const int AdjustGearScene = 2;
    public const int YawnScene = 3;

    public static float MicroSceneLocalTime(MascotSceneParams scene)
    {
        int micro = Math.Clamp(scene.IdleMicroScene, 0, 3);
        float start;
        float duration;
        switch (micro)
        {
            case 0:
                start = 0f;
                duration = 18f;
                break;
            case 1:
                start = 18f;
                duration = 22f;
                break;
            case 2:
                start = 40f;
                duration = 16f;
                break;
            default:
                start = 56f;
                duration = 24f;
                break;
        }

        float raw = scene.Time - start;
        if (duration <= 0f || float.IsNaN(raw) || float.IsInfinity(raw))
        {
            return 0f;
        }

        if (scene.Time <= 0f)
        {
            raw = 0f;
        }
        else
        {
            raw %= duration;
            if (raw < 0f)
            {
                raw += duration;
            }
        }

        return raw;
    }

    public static bool IsIdleMicro(MascotSceneParams scene, int micro) =>
        scene.State == MascotVisualState.Idle
        && scene.IdleMicroScene == micro
        && !scene.ReducedMotion;

    /// <summary>Headgear adjustment progress in [0,1], never zero so the scene reads immediately.</summary>
    public static float GearAdjust(MascotSceneParams scene)
    {
        if (!IsIdleMicro(scene, AdjustGearScene))
        {
            return 0f;
        }

        float local = MicroSceneLocalTime(scene);
        return Math.Clamp(0.50f + (0.45f * MathF.Sin(local * 1.9f)), 0f, 1f);
    }

    /// <summary>Yawn envelope in [0,1] cycling every five seconds inside the yawn micro scene.</summary>
    public static float YawnAmount(MascotSceneParams scene)
    {
        if (!IsIdleMicro(scene, YawnScene))
        {
            return 0f;
        }

        float local = MicroSceneLocalTime(scene) % 5f;
        if (local >= 2.1f)
        {
            return 0f;
        }

        float t = local / 2.1f;
        float wave = MathF.Sin(t * 3.1415927f);
        return Math.Clamp(wave, 0f, 1f);
    }

    /// <summary>
    /// Bubble position in model coordinates for the catch-bubble micro
    /// scene. Either the drifting bubble or its pop burst is visible at any time.
    /// </summary>
    public static void CatchBubble(
        MascotSceneParams scene,
        out float x,
        out float y,
        out float radius,
        out float pop,
        out bool bubbleVisible)
    {
        pop = 0f;
        radius = 0.034f;
        bubbleVisible = true;
        x = 0.34f;
        y = 0.27f;
        if (!IsIdleMicro(scene, CatchBubbleScene))
        {
            return;
        }

        float local = MicroSceneLocalTime(scene);
        float p = local % 4f;
        float bob = 0.012f * MathF.Sin(local * 5.1f);
        if (p < 1.8f)
        {
            float t = p / 1.8f;
            float ease = t * t * (3f - (2f * t));
            x = 0.34f + ((0.13f - 0.34f) * ease) + bob;
            y = 0.29f + ((0.16f - 0.29f) * ease) + (0.010f * MathF.Cos(local * 4.3f));
            radius = 0.034f + (0.005f * MathF.Sin(local * 6.4f));
            bubbleVisible = true;
        }
        else if (p < 2.3f)
        {
            pop = Math.Clamp((p - 1.8f) / 0.5f, 0f, 1f);
            x = 0.13f;
            y = 0.16f;
            bubbleVisible = false;
        }
        else
        {
            float t = (p - 2.3f) / 1.7f;
            x = 0.37f + ((0.29f - 0.37f) * t) + bob;
            y = 0.30f + ((0.24f - 0.30f) * t) + (0.008f * MathF.Cos(local * 4.3f));
            radius = 0.030f;
            bubbleVisible = true;
        }
    }
}
