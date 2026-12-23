using System;

namespace Harbor.Tui.CellForge.Brand;

/// <summary>Scene-space fit transform computed from a model bounding box.</summary>
internal readonly struct MascotFrameFit
{
    public readonly float Scale;
    public readonly float TranslateY;
    public readonly bool Valid;

    public MascotFrameFit(float scale, float translateY, bool valid)
    {
        Scale = scale;
        TranslateY = translateY;
        Valid = valid;
    }

    public static MascotFrameFit Identity => new(1f, 0f, false);
}

/// <summary>
/// Fits either the cached custom SDF bounds or the conservative built-in
/// model bounds into the scene with 20% horizontal/top margins, aligning the
/// bottom edge to the waterline. Same transform feeds hybrid, Kitty and metrics.
/// </summary>
internal static class MascotFrameFitter
{
    // Conservative built-in model-space bounds covering all five candidates,
    // including animation offsets, squash and tool lifts.
    private const float BuiltInHalfWidth = 0.60f;
    private const float BuiltInMinY = -0.40f;
    private const float BuiltInMaxY = 0.38f;

    public const float MarginFraction = 0.20f;

    public static MascotFrameFit Compute(
        MascotSdfModel? model,
        float sceneHalfWidth,
        float sceneHalfHeight,
        MascotCandidateId candidate = MascotCandidateId.Portopus,
        MascotVisualState state = MascotVisualState.Idle)
    {
        bool hasBounds;
        float minX;
        float maxX;
        float minY;
        float maxY;
        if (model is not null)
        {
            hasBounds = model.TryGetWorldBounds(out minX, out minY, out _, out maxX, out maxY, out _);
        }
        else if (candidate == MascotCandidateId.BosunCat && state == MascotVisualState.Sleep)
        {
            // Tucked loaf is much shorter than the awake cat; tighter bounds zoom it to fill the frame.
            hasBounds = true;
            minX = -0.34f;
            maxX = 0.34f;
            minY = -0.39f;
            maxY = 0.13f;
        }
        else
        {
            hasBounds = true;
            minX = -BuiltInHalfWidth;
            maxX = BuiltInHalfWidth;
            minY = BuiltInMinY;
            maxY = BuiltInMaxY;
        }

        if (!hasBounds || sceneHalfWidth <= 0f || sceneHalfHeight <= 0f)
        {
            return MascotFrameFit.Identity;
        }

        float maxAbsX = MathF.Max(MathF.Abs(minX), MathF.Abs(maxX));
        if (maxAbsX < 1e-4f)
        {
            maxAbsX = 1e-4f;
        }

        float height = maxY - minY;
        if (height < 1e-4f)
        {
            height = 1e-4f;
        }

        float targetHalfWidth = sceneHalfWidth * (1f - (2f * MarginFraction));
        float topLimit = sceneHalfHeight * (1f - (2f * MarginFraction));
        float waterline = -sceneHalfHeight;
        float availableHeight = topLimit - waterline;
        float scale = MathF.Min(targetHalfWidth / maxAbsX, availableHeight / height);
        if (float.IsNaN(scale) || float.IsInfinity(scale) || scale <= 0f)
        {
            return MascotFrameFit.Identity;
        }

        float translateY = waterline - (scale * minY);
        return new MascotFrameFit(scale, translateY, true);
    }

    public static MascotFrameFit ApplyStyleAndFraming(
        ref MascotSceneParams scene,
        float sceneHalfWidth,
        float sceneHalfHeight)
    {
        MascotStyleTransform styleTransform = MascotStyleKernel.Transform(scene.ArtStyle, scene);
        scene.Tilt += styleTransform.Tilt;
        scene.ScaleX *= styleTransform.ScaleX;
        scene.ScaleY *= styleTransform.ScaleY;
        MascotFrameFit fit = Compute(scene.CustomModel, sceneHalfWidth, sceneHalfHeight, scene.Candidate, scene.State);
        ApplyToScene(ref scene, fit);
        return fit;
    }

    public static void ApplyToScene(ref MascotSceneParams scene, MascotFrameFit fit)
    {
        if (!fit.Valid)
        {
            return;
        }

        float scale = fit.Scale;
        float oldOffset = scene.OffsetY;
        scene.ScaleX *= scale;
        scene.ScaleY *= scale;
        scene.OffsetY = (MascotScenes.WorldPivotY * (1f - scale)) + (scale * oldOffset) - fit.TranslateY;
    }
}
