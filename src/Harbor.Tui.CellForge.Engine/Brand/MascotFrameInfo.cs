using System;

namespace Harbor.Tui.CellForge.Brand;

/// <summary>Pixel-space bounding box of rendered figure content (right/bottom exclusive).</summary>
public readonly record struct MascotBounds(int Left, int Top, int Right, int Bottom)
{
    /// <summary>Empty bounds at the origin.</summary>
    public static MascotBounds Empty => new(0, 0, 0, 0);

    /// <summary>Width in pixels, or 0 when empty.</summary>
    public int Width => Right > Left ? Right - Left : 0;

    /// <summary>Height in pixels, or 0 when empty.</summary>
    public int Height => Bottom > Top ? Bottom - Top : 0;

    /// <summary>True when the box has no area.</summary>
    public bool IsEmpty => Right <= Left || Bottom <= Top;
}

/// <summary>
/// Render diagnostics for the last frame: figure bounds plus the normalized
/// horizontal/vertical centroid (0..1 across the full canvas).
/// </summary>
public readonly record struct MascotFrameInfo(MascotBounds FigureBounds, float CentroidX, float CentroidY)
{
    /// <summary>Empty diagnostics.</summary>
    public static MascotFrameInfo Empty => new(MascotBounds.Empty, 0f, 0f);
}

/// <summary>Internal frame-mask analysis shared by hybrid and RGBA renderers.</summary>
internal static class MascotFrameAnalyzerCore
{
    public static MascotFrameInfo Analyze(
        ReadOnlySpan<byte> hitMask,
        int width,
        int height,
        int stride,
        int sceneHeight,
        int padding = 1)
    {
        if (width <= 0 || height <= 0 || stride <= 0)
        {
            return MascotFrameInfo.Empty;
        }

        int limit = Math.Min(height, hitMask.Length / stride);
        int minX = int.MaxValue;
        int minY = int.MaxValue;
        int maxX = int.MinValue;
        int maxY = int.MinValue;
        long sumX = 0;
        long sumY = 0;
        long count = 0;
        for (int y = 0; y < limit; y++)
        {
            int row = y * stride;
            for (int x = 0; x < width; x++)
            {
                if (hitMask[row + x] == 0)
                {
                    continue;
                }

                if (x < minX)
                {
                    minX = x;
                }

                if (x > maxX)
                {
                    maxX = x;
                }

                if (y < minY)
                {
                    minY = y;
                }

                if (y > maxY)
                {
                    maxY = y;
                }

                sumX += x;
                sumY += y;
                count++;
            }
        }

        if (count == 0)
        {
            return MascotFrameInfo.Empty;
        }

        int pad = Math.Max(0, padding);
        int left = Math.Max(0, minX - pad);
        int top = Math.Max(0, minY - pad);
        int right = Math.Min(width, maxX + pad + 1);
        int bottom = Math.Min(Math.Min(height, sceneHeight), maxY + pad + 1);
        if (right <= left || bottom <= top)
        {
            right = Math.Min(width, maxX + 1);
            bottom = Math.Min(height, maxY + 1);
        }

        float centroidX = (sumX / (float)count) / width;
        float centroidY = (sumY / (float)count) / height;
        return new MascotFrameInfo(new MascotBounds(left, top, right, bottom), centroidX, centroidY);
    }
}
