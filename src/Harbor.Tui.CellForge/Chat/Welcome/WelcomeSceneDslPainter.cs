using System;
using System.Collections.Generic;
using Harbor.Tui.CellForge.Capabilities;
using Harbor.Tui.CellForge.Raster;
using Harbor.Tui.CellForge.Raster.Drawing;
using Harbor.Tui.CellForge.Raster.Welcome;
using EngineRect = Harbor.Tui.CellForge.Rendering.Rect;

namespace Harbor.Tui.CellForge.Welcome;

/// <summary>
///     Draws declarative scene layers over a rendered scene while masking out
///     the scene keep-out rectangles, mascot region and document keep-outs.
///     The compositor reuses its mask buffer and allocates nothing per frame.
/// </summary>
internal sealed class WelcomeSceneDslCompositor
{
    private byte[]? _mask;
    private int _maskWidth;
    private int _maskHeight;
    private WelcomeSceneId _maskScene;
    private int _maskGeneration = -1;

    public void Paint(Canvas canvas, in WelcomeSceneFrame frame, IWelcomeScene scene, WelcomeSceneDslScene dsl)
    {
        if (!dsl.HasDeclarativeContent)
        {
            return;
        }

        EnsureMask(canvas, scene, dsl);
        byte[] mask = _mask!;
        WelcomeSceneDslCel cel = dsl.Cel ?? WelcomeSceneDslCel.Default;
        PaintElements(canvas, frame, dsl, cel, mask, dsl.Background);
        PaintElements(canvas, frame, dsl, cel, mask, dsl.Elements);
    }

    private void EnsureMask(Canvas canvas, IWelcomeScene scene, WelcomeSceneDslScene dsl)
    {
        int width = canvas.Width;
        int height = canvas.Height;
        int needed = width * height;
        if (_mask is null || _mask.Length < needed)
        {
            _mask = new byte[needed];
            _maskGeneration = -1;
        }

        if (_maskScene == scene.Id
            && _maskWidth == width
            && _maskHeight == height
            && _maskGeneration == WelcomeSceneDsls.Generation)
        {
            return;
        }

        Array.Clear(_mask, 0, needed);
        _maskWidth = width;
        _maskHeight = height;
        _maskScene = scene.Id;

        float baseWidth = scene.Id == WelcomeSceneId.HermitSignal ? 747f : 150f;
        float baseHeight = scene.Id == WelcomeSceneId.HermitSignal ? 412f : 40f;
        var keepOuts = scene.KeepOutRects;
        for (int i = 0; i < keepOuts.Count; i++)
        {
            EngineRect rect = keepOuts[i];
            MarkRect(
                rect.X / baseWidth * width,
                rect.Y / baseHeight * height,
                rect.Width / baseWidth * width,
                rect.Height / baseHeight * height);
        }

        if (scene is IWelcomeMascotProtection protection)
        {
            EngineRect mascot = protection.GetMascotCellRect(1000, 1000);
            MarkRect(
                mascot.X / 1000f * width,
                mascot.Y / 1000f * height,
                mascot.Width / 1000f * width,
                mascot.Height / 1000f * height);
        }

        if (dsl.KeepOut is { } extra)
        {
            for (int i = 0; i < extra.Count; i++)
            {
                WelcomeSceneDslKeepOut rect = extra[i];
                MarkRect(
                    ScaleX(rect.X, rect.Space, width),
                    ScaleY(rect.Y, rect.Space, height),
                    ScaleX(rect.Width, rect.Space, width),
                    ScaleY(rect.Height, rect.Space, height));
            }
        }

        _maskGeneration = WelcomeSceneDsls.Generation;
    }

    private void MarkRect(float x, float y, float width, float height)
    {
        if (_mask is null || width <= 0f || height <= 0f)
        {
            return;
        }

        int w = _maskWidth;
        int h = _maskHeight;
        int x0 = Math.Clamp((int)MathF.Floor(x), 0, w);
        int y0 = Math.Clamp((int)MathF.Floor(y), 0, h);
        int x1 = Math.Clamp((int)MathF.Ceiling(x + width), 0, w);
        int y1 = Math.Clamp((int)MathF.Ceiling(y + height), 0, h);
        for (int py = y0; py < y1; py++)
        {
            int row = py * w;
            for (int px = x0; px < x1; px++)
            {
                _mask[row + px] = 1;
            }
        }
    }

    private static void PaintElements(
        Canvas canvas,
        in WelcomeSceneFrame frame,
        WelcomeSceneDslScene dsl,
        WelcomeSceneDslCel cel,
        byte[] mask,
        IReadOnlyList<WelcomeSceneDslElement>? elements)
    {
        if (elements is null)
        {
            return;
        }

        for (int i = 0; i < elements.Count; i++)
        {
            PaintElement(canvas, frame, dsl, cel, mask, elements[i]);
        }
    }

    private static void PaintElement(
        Canvas canvas,
        in WelcomeSceneFrame frame,
        WelcomeSceneDslScene dsl,
        WelcomeSceneDslCel cel,
        byte[] mask,
        WelcomeSceneDslElement element)
    {
        if (!TryResolveMotion(frame, dsl, element, out _, out float dxUnits, out float dyUnits, out float motionAlpha))
        {
            return;
        }

        float opacity = element.Opacity * motionAlpha;
        if (opacity <= 0f)
        {
            return;
        }

        int width = canvas.Width;
        int height = canvas.Height;
        float dx = dxUnits * ScaleX(1f, element.Space, width);
        float dy = dyUnits * ScaleY(1f, element.Space, height);
        bool clip = element.ClipToKeepOut;
        Span<uint> pixels = canvas.Pixels;

        switch (element.Kind)
        {
            case WelcomeSceneDslElementKind.Rect:
            {
                uint color = PaintColor(element.Color, dsl.Palette, frame, opacity);
                if ((color >> 24) == 0u)
                {
                    return;
                }

                int x = (int)MathF.Round(ScaleX(element.X, element.Space, width) + dx);
                int y = (int)MathF.Round(ScaleY(element.Y, element.Space, height) + dy);
                int w = Math.Max(1, (int)MathF.Round(ScaleX(element.Width, element.Space, width)));
                int h = Math.Max(1, (int)MathF.Round(ScaleY(element.Height, element.Space, height)));
                if (element.StrokeWidth > 0f)
                {
                    StrokeRect(canvas, pixels, mask, clip, x, y, w, h, Math.Max(1, (int)MathF.Round(element.StrokeWidth)), color);
                }
                else if (element.CornerRadius > 0f)
                {
                    FillRoundedRect(canvas, pixels, mask, clip, x, y, w, h, (int)MathF.Round(element.CornerRadius), color);
                }
                else
                {
                    FillRect(canvas, pixels, mask, clip, x, y, w, h, color);
                }

                break;
            }

            case WelcomeSceneDslElementKind.Ellipse:
            {
                uint color = PaintColor(element.Color, dsl.Palette, frame, opacity);
                if ((color >> 24) == 0u)
                {
                    return;
                }

                float cx = ScaleX(element.Cx, element.Space, width) + dx;
                float cy = ScaleY(element.Cy, element.Space, height) + dy;
                float rx = Math.Max(0.5f, ScaleX(element.Rx, element.Space, width));
                float ry = Math.Max(0.5f, ScaleY(element.Ry, element.Space, height));
                PaintEllipse(canvas, pixels, mask, clip, cx, cy, rx, ry, color, element.StrokeWidth > 0f, element.StrokeWidth);
                break;
            }

            case WelcomeSceneDslElementKind.Circle:
            {
                uint color = PaintColor(element.Color, dsl.Palette, frame, opacity);
                if ((color >> 24) == 0u)
                {
                    return;
                }

                float cx = ScaleX(element.Cx, element.Space, width) + dx;
                float cy = ScaleY(element.Cy, element.Space, height) + dy;
                float r = Math.Max(0.5f, element.R * RadiusScale(element.Space, width, height));
                PaintEllipse(canvas, pixels, mask, clip, cx, cy, r, r, color, element.StrokeWidth > 0f, element.StrokeWidth);
                break;
            }

            case WelcomeSceneDslElementKind.Polygon:
            case WelcomeSceneDslElementKind.Polyline:
            {
                if (element.Points is null)
                {
                    return;
                }

                int count = Math.Min(element.Points.Count, WelcomeSceneDslParser.MaxPointsPerElement);
                if (count < (element.Kind == WelcomeSceneDslElementKind.Polygon ? 3 : 2))
                {
                    return;
                }

                uint color = PaintColor(element.Color, dsl.Palette, frame, opacity);
                if ((color >> 24) == 0u)
                {
                    return;
                }

                Span<ShapePoint> points = stackalloc ShapePoint[WelcomeSceneDslParser.MaxPointsPerElement + 1];
                for (int i = 0; i < count; i++)
                {
                    ShapePoint point = element.Points[i];
                    points[i] = new ShapePoint(
                        ScaleX(point.X, element.Space, width) + dx,
                        ScaleY(point.Y, element.Space, height) + dy);
                }

                if (element.Kind == WelcomeSceneDslElementKind.Polygon && element.StrokeWidth <= 0f)
                {
                    FillPolygon(canvas, pixels, mask, clip, points[..count], color);
                }
                else if (element.Kind == WelcomeSceneDslElementKind.Polygon)
                {
                    points[count] = points[0];
                    StrokePolyline(canvas, pixels, mask, clip, points[..(count + 1)], color, element.StrokeWidth);
                }
                else
                {
                    float stroke = element.StrokeWidth > 0f ? element.StrokeWidth : 1f;
                    StrokePolyline(canvas, pixels, mask, clip, points[..count], color, stroke);
                }

                break;
            }

            case WelcomeSceneDslElementKind.Line:
            {
                uint color = PaintColor(element.Color, dsl.Palette, frame, opacity);
                if ((color >> 24) == 0u)
                {
                    return;
                }

                Span<ShapePoint> pair = stackalloc ShapePoint[2];
                pair[0] = new ShapePoint(
                    ScaleX(element.X, element.Space, width) + dx,
                    ScaleY(element.Y, element.Space, height) + dy);
                pair[1] = new ShapePoint(
                    ScaleX(element.X2, element.Space, width) + dx,
                    ScaleY(element.Y2, element.Space, height) + dy);
                float stroke = element.StrokeWidth > 0f ? element.StrokeWidth : 1f;
                StrokePolyline(canvas, pixels, mask, clip, pair, color, stroke);
                break;
            }

            case WelcomeSceneDslElementKind.Stipple:
            {
                uint color = PaintColor(element.Color, dsl.Palette, frame, opacity);
                if ((color >> 24) == 0u || element.Density <= 0f)
                {
                    return;
                }

                int x = (int)MathF.Round(ScaleX(element.X, element.Space, width) + dx);
                int y = (int)MathF.Round(ScaleY(element.Y, element.Space, height) + dy);
                int w = Math.Max(1, (int)MathF.Round(ScaleX(element.Width, element.Space, width)));
                int h = Math.Max(1, (int)MathF.Round(ScaleY(element.Height, element.Space, height)));
                FillStipple(canvas, pixels, mask, clip, x, y, w, h, color, element.Density);
                break;
            }

            case WelcomeSceneDslElementKind.DitherBand:
            {
                PaintDitherBand(
                    canvas,
                    pixels,
                    mask,
                    clip,
                    element,
                    dsl,
                    cel,
                    frame,
                    opacity,
                    dx,
                    dy);
                break;
            }
        }
    }

    private static bool TryResolveMotion(
        in WelcomeSceneFrame frame,
        WelcomeSceneDslScene dsl,
        WelcomeSceneDslElement element,
        out float timeSeconds,
        out float dxUnits,
        out float dyUnits,
        out float alpha)
    {
        timeSeconds = 0f;
        dxUnits = 0f;
        dyUnits = 0f;
        alpha = 1f;

        WelcomeSceneDslElementReducedMotion policy = element.ReducedMotion;
        if (policy == WelcomeSceneDslElementReducedMotion.Inherit)
        {
            policy = dsl.ReducedMotion == WelcomeSceneDslReducedMotion.Animate
                ? WelcomeSceneDslElementReducedMotion.Animate
                : WelcomeSceneDslElementReducedMotion.Freeze;
        }

        if (frame.ReducedMotion && policy == WelcomeSceneDslElementReducedMotion.Hide)
        {
            return false;
        }

        bool frozen = frame.ReducedMotion && policy == WelcomeSceneDslElementReducedMotion.Freeze;
        if (!frozen)
        {
            timeSeconds = frame.TimeMs / 1000f;
        }

        if (element.Motion is { Kind: not WelcomeSceneDslMotionKind.None } motion)
        {
            float angle = (MathF.Tau * motion.FrequencyHz * timeSeconds) + motion.Phase;
            if (motion.Kind == WelcomeSceneDslMotionKind.Drift)
            {
                dxUnits = motion.AmplitudeX * MathF.Sin(angle);
                dyUnits = motion.AmplitudeY * MathF.Cos(angle);
            }
            else
            {
                float wave = 0.5f + (0.5f * MathF.Sin(angle));
                alpha = Math.Clamp(1f - (motion.PulseDepth * wave), 0f, 1f);
            }
        }

        return true;
    }

    private static void PaintDitherBand(
        Canvas canvas,
        Span<uint> pixels,
        byte[] mask,
        bool clip,
        WelcomeSceneDslElement element,
        WelcomeSceneDslScene dsl,
        WelcomeSceneDslCel cel,
        in WelcomeSceneFrame frame,
        float opacity,
        float dx,
        float dy)
    {
        int width = canvas.Width;
        int height = canvas.Height;
        int left = (int)MathF.Round(ScaleX(element.X, element.Space, width) + dx);
        int top = (int)MathF.Round(ScaleY(element.Y, element.Space, height) + dy);
        int bandWidth = Math.Max(1, (int)MathF.Round(ScaleX(element.Width, element.Space, width)));
        int bandHeight = Math.Max(1, (int)MathF.Round(ScaleY(element.Height, element.Space, height)));
        int x0 = Math.Max(0, left);
        int y0 = Math.Max(0, top);
        int x1 = Math.Min(width, left + bandWidth);
        int y1 = Math.Min(height, top + bandHeight);
        if (x0 >= x1 || y0 >= y1)
        {
            return;
        }

        WelcomeSceneDslDither dither = element.Dither ?? cel.Dither;
        float strength = Math.Clamp(element.DitherStrength ?? cel.DitherStrength, 0f, 1f);

        Span<uint> resolved = stackalloc uint[WelcomeSceneDslParser.MaxBandColors];
        int colorCount = 0;
        uint fromColor = 0u;
        uint toColor = 0u;
        int bands = 0;
        if (element.UsesGradient)
        {
            fromColor = ResolveColor(element.From, dsl.Palette, frame);
            toColor = ResolveColor(element.To, dsl.Palette, frame);
            bands = element.Bands > 0 ? element.Bands : cel.Bands;
            bands = Math.Clamp(bands, 2, WelcomeSceneDslParser.MaxBandColors);
        }
        else if (element.Colors is { } colors)
        {
            colorCount = Math.Min(colors.Count, WelcomeSceneDslParser.MaxBandColors);
            if (colorCount < 2)
            {
                return;
            }

            for (int i = 0; i < colorCount; i++)
            {
                resolved[i] = ResolveColor(colors[i], dsl.Palette, frame);
            }
        }
        else
        {
            return;
        }

        bool vertical = element.Direction == WelcomeSceneDslBandDirection.Vertical;
        for (int y = y0; y < y1; y++)
        {
            float ty = (y - top + 0.5f) / bandHeight;
            for (int x = x0; x < x1; x++)
            {
                float t = vertical ? ty : (x - left + 0.5f) / bandWidth;
                t = Math.Clamp(t, 0f, 1f);
                uint color;
                if (element.UsesGradient)
                {
                    float f = t * (bands - 1);
                    int index = Math.Clamp((int)MathF.Floor(f), 0, bands - 1);
                    if (index < bands - 1)
                    {
                        float frac = f - index;
                        bool advance = ShouldAdvance(dither, strength, frac, x, y);
                        if (advance)
                        {
                            index++;
                        }

                        color = Blend.Lerp(fromColor, toColor, index / (float)(bands - 1));
                    }
                    else
                    {
                        color = toColor;
                    }
                }
                else
                {
                    float f = t * (colorCount - 1);
                    int index = Math.Clamp((int)MathF.Floor(f), 0, colorCount - 1);
                    if (index < colorCount - 1 && ShouldAdvance(dither, strength, f - index, x, y))
                    {
                        index++;
                    }

                    color = resolved[index];
                }

                uint paint = Blend.WithAlphaScale(color, opacity);
                if ((paint >> 24) != 0u)
                {
                    Plot(canvas, pixels, mask, clip, x, y, paint);
                }
            }
        }
    }

    private static bool ShouldAdvance(WelcomeSceneDslDither dither, float strength, float frac, int x, int y)
    {
        if (dither != WelcomeSceneDslDither.Bayer4 || strength <= 0f)
        {
            return false;
        }

        float threshold = 1f - strength;
        if (frac <= threshold)
        {
            return false;
        }

        float d = (frac - threshold) / strength;
        int b = Dither.Bayer4(x, y);
        return d > ((b + 0.5f) / 16f);
    }

    private static uint PaintColor(
        in WelcomeSceneDslColor color,
        WelcomeSceneDslPalette? palette,
        in WelcomeSceneFrame frame,
        float opacity) =>
        Blend.WithAlphaScale(ResolveColor(color, palette, frame), opacity);

    private static uint ResolveColor(
        in WelcomeSceneDslColor color,
        WelcomeSceneDslPalette? palette,
        in WelcomeSceneFrame frame)
    {
        if (color.PaletteToken is not { Length: > 0 } token)
        {
            return color.Argb;
        }

        if (token.Equals("ink", StringComparison.OrdinalIgnoreCase))
        {
            return palette?.Ink ?? Pack(frame.Ink);
        }

        if (token.Equals("paper", StringComparison.OrdinalIgnoreCase))
        {
            return palette?.Paper ?? Pack(frame.Paper);
        }

        if (token.Equals("accent", StringComparison.OrdinalIgnoreCase))
        {
            return palette?.Accent ?? Pack(frame.Accent);
        }

        if (palette?.Colors is { } colors && colors.TryGetValue(token, out uint colorValue))
        {
            return colorValue;
        }

        return 0u;
    }

    private static uint Pack(RgbColor color) =>
        0xFF000000u | ((uint)color.R << 16) | ((uint)color.G << 8) | color.B;

    private static float ScaleX(float value, WelcomeSceneDslSpace space, int width) => space switch
    {
        WelcomeSceneDslSpace.Normalized => value * width,
        WelcomeSceneDslSpace.ReferenceCells => value * width / 150f,
        _ => value,
    };

    private static float ScaleY(float value, WelcomeSceneDslSpace space, int height) => space switch
    {
        WelcomeSceneDslSpace.Normalized => value * height,
        WelcomeSceneDslSpace.ReferenceCells => value * height / 40f,
        _ => value,
    };

    private static float RadiusScale(WelcomeSceneDslSpace space, int width, int height) => space switch
    {
        WelcomeSceneDslSpace.Normalized => Math.Min(width, height),
        WelcomeSceneDslSpace.ReferenceCells => Math.Min(width / 150f, height / 40f),
        _ => 1f,
    };

    private static void Plot(
        Canvas canvas,
        Span<uint> pixels,
        byte[] mask,
        bool clip,
        int x,
        int y,
        uint color)
    {
        if ((uint)x >= (uint)canvas.Width || (uint)y >= (uint)canvas.Height)
        {
            return;
        }

        int index = (y * canvas.Width) + x;
        if (clip && mask[index] != 0)
        {
            return;
        }

        pixels[index] = (color >> 24) == 0xFFu ? color : Blend.Over(pixels[index], color);
    }

    private static void FillRect(
        Canvas canvas,
        Span<uint> pixels,
        byte[] mask,
        bool clip,
        int x,
        int y,
        int width,
        int height,
        uint color)
    {
        int x0 = Math.Max(0, x);
        int y0 = Math.Max(0, y);
        int x1 = Math.Min(canvas.Width, x + width);
        int y1 = Math.Min(canvas.Height, y + height);
        for (int py = y0; py < y1; py++)
        {
            for (int px = x0; px < x1; px++)
            {
                Plot(canvas, pixels, mask, clip, px, py, color);
            }
        }
    }

    private static void StrokeRect(
        Canvas canvas,
        Span<uint> pixels,
        byte[] mask,
        bool clip,
        int x,
        int y,
        int width,
        int height,
        int thickness,
        uint color)
    {
        int t = Math.Max(1, thickness);
        FillRect(canvas, pixels, mask, clip, x, y, width, t, color);
        FillRect(canvas, pixels, mask, clip, x, y + height - t, width, t, color);
        FillRect(canvas, pixels, mask, clip, x, y, t, height, color);
        FillRect(canvas, pixels, mask, clip, x + width - t, y, t, height, color);
    }

    private static void FillRoundedRect(
        Canvas canvas,
        Span<uint> pixels,
        byte[] mask,
        bool clip,
        int x,
        int y,
        int width,
        int height,
        int radius,
        uint color)
    {
        if (width <= 0 || height <= 0)
        {
            return;
        }

        int r = Math.Clamp(radius, 0, Math.Min(width, height) / 2);
        int x0 = Math.Max(0, x);
        int y0 = Math.Max(0, y);
        int x1 = Math.Min(canvas.Width, x + width);
        int y1 = Math.Min(canvas.Height, y + height);
        for (int py = y0; py < y1; py++)
        {
            for (int px = x0; px < x1; px++)
            {
                if (InsideRounded(px, py, x, y, x + width, y + height, r))
                {
                    Plot(canvas, pixels, mask, clip, px, py, color);
                }
            }
        }
    }

    private static bool InsideRounded(int x, int y, int left, int top, int right, int bottom, int radius)
    {
        if (radius <= 0)
        {
            return true;
        }

        float fx = x + 0.5f;
        float fy = y + 0.5f;
        float l = left + radius;
        float r = right - radius;
        float t = top + radius;
        float b = bottom - radius;
        float cx = fx < l ? l : fx > r ? r : fx;
        float cy = fy < t ? t : fy > b ? b : fy;
        float dx = fx - cx;
        float dy = fy - cy;
        return (dx * dx) + (dy * dy) <= (float)radius * radius;
    }

    private static void PaintEllipse(
        Canvas canvas,
        Span<uint> pixels,
        byte[] mask,
        bool clip,
        float cx,
        float cy,
        float rx,
        float ry,
        uint color,
        bool stroke,
        float strokeWidth)
    {
        int x0 = Math.Max(0, (int)MathF.Floor(cx - rx));
        int x1 = Math.Min(canvas.Width - 1, (int)MathF.Ceiling(cx + rx));
        int y0 = Math.Max(0, (int)MathF.Floor(cy - ry));
        int y1 = Math.Min(canvas.Height - 1, (int)MathF.Ceiling(cy + ry));
        float thickness = Math.Max(1f, strokeWidth);
        float innerRx = rx - thickness;
        float innerRy = ry - thickness;
        bool hasInner = innerRx > 0f && innerRy > 0f;
        for (int y = y0; y <= y1; y++)
        {
            float py = y + 0.5f;
            float ndy = (py - cy) / ry;
            float ndy2 = ndy * ndy;
            for (int x = x0; x <= x1; x++)
            {
                float px = x + 0.5f;
                float ndx = (px - cx) / rx;
                if ((ndx * ndx) + ndy2 > 1f)
                {
                    continue;
                }

                if (stroke)
                {
                    if (hasInner)
                    {
                        float idx = (px - cx) / innerRx;
                        float idy = (py - cy) / innerRy;
                        if ((idx * idx) + (idy * idy) <= 1f)
                        {
                            continue;
                        }
                    }
                }

                Plot(canvas, pixels, mask, clip, x, y, color);
            }
        }
    }

    private static void FillPolygon(
        Canvas canvas,
        Span<uint> pixels,
        byte[] mask,
        bool clip,
        ReadOnlySpan<ShapePoint> points,
        uint color)
    {
        if (points.Length < 3)
        {
            return;
        }

        float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
        for (int i = 0; i < points.Length; i++)
        {
            ShapePoint p = points[i];
            minX = Math.Min(minX, p.X);
            minY = Math.Min(minY, p.Y);
            maxX = Math.Max(maxX, p.X);
            maxY = Math.Max(maxY, p.Y);
        }

        int x0 = Math.Max(0, (int)MathF.Floor(minX));
        int x1 = Math.Min(canvas.Width - 1, (int)MathF.Ceiling(maxX));
        int y0 = Math.Max(0, (int)MathF.Floor(minY));
        int y1 = Math.Min(canvas.Height - 1, (int)MathF.Ceiling(maxY));
        for (int y = y0; y <= y1; y++)
        {
            for (int x = x0; x <= x1; x++)
            {
                if (PointInPolygon(x + 0.5f, y + 0.5f, points))
                {
                    Plot(canvas, pixels, mask, clip, x, y, color);
                }
            }
        }
    }

    private static void StrokePolyline(
        Canvas canvas,
        Span<uint> pixels,
        byte[] mask,
        bool clip,
        ReadOnlySpan<ShapePoint> points,
        uint color,
        float width)
    {
        if (points.Length == 0)
        {
            return;
        }

        float half = Math.Max(0.5f, width) * 0.5f;
        if (points.Length == 1)
        {
            Plot(
                canvas,
                pixels,
                mask,
                clip,
                (int)MathF.Round(points[0].X),
                (int)MathF.Round(points[0].Y),
                color);
            return;
        }

        float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
        for (int i = 0; i < points.Length; i++)
        {
            ShapePoint p = points[i];
            minX = Math.Min(minX, p.X);
            minY = Math.Min(minY, p.Y);
            maxX = Math.Max(maxX, p.X);
            maxY = Math.Max(maxY, p.Y);
        }

        int x0 = Math.Max(0, (int)MathF.Floor(minX - half));
        int x1 = Math.Min(canvas.Width - 1, (int)MathF.Ceiling(maxX + half));
        int y0 = Math.Max(0, (int)MathF.Floor(minY - half));
        int y1 = Math.Min(canvas.Height - 1, (int)MathF.Ceiling(maxY + half));
        for (int y = y0; y <= y1; y++)
        {
            float py = y + 0.5f;
            for (int x = x0; x <= x1; x++)
            {
                float px = x + 0.5f;
                for (int i = 1; i < points.Length; i++)
                {
                    if (DistanceToSegment(px, py, points[i - 1], points[i]) <= half)
                    {
                        Plot(canvas, pixels, mask, clip, x, y, color);
                        break;
                    }
                }
            }
        }
    }

    private static void FillStipple(
        Canvas canvas,
        Span<uint> pixels,
        byte[] mask,
        bool clip,
        int x,
        int y,
        int width,
        int height,
        uint color,
        float density)
    {
        int level = Math.Clamp((int)MathF.Round(density * 16f), 1, 16);
        int x0 = Math.Max(0, x);
        int y0 = Math.Max(0, y);
        int x1 = Math.Min(canvas.Width, x + width);
        int y1 = Math.Min(canvas.Height, y + height);
        for (int py = y0; py < y1; py++)
        {
            for (int px = x0; px < x1; px++)
            {
                if (Dither.Bayer4(px, py) < level)
                {
                    Plot(canvas, pixels, mask, clip, px, py, color);
                }
            }
        }
    }

    private static bool PointInPolygon(float px, float py, ReadOnlySpan<ShapePoint> points)
    {
        bool inside = false;
        for (int i = 0, j = points.Length - 1; i < points.Length; j = i++)
        {
            ShapePoint a = points[i];
            ShapePoint b = points[j];
            bool crosses = (a.Y > py) != (b.Y > py);
            if (crosses)
            {
                float xAtY = a.X + (((py - a.Y) / (b.Y - a.Y)) * (b.X - a.X));
                if (px < xAtY)
                {
                    inside = !inside;
                }
            }
        }

        return inside;
    }

    private static float DistanceToSegment(float px, float py, ShapePoint a, ShapePoint b)
    {
        float dx = b.X - a.X;
        float dy = b.Y - a.Y;
        float len2 = (dx * dx) + (dy * dy);
        float t = len2 <= 0f ? 0f : Math.Clamp((((px - a.X) * dx) + ((py - a.Y) * dy)) / len2, 0f, 1f);
        float cx = a.X + (t * dx);
        float cy = a.Y + (t * dy);
        float ox = px - cx;
        float oy = py - cy;
        return MathF.Sqrt((ox * ox) + (oy * oy));
    }
}
