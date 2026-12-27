using System.Globalization;
using System.Text.Json;

namespace Harbor.App.Cli.Commands;

internal sealed class MascotFrameSample
{
    public MascotFrameSample(
        uint[] pixels,
        float left,
        float top,
        float right,
        float bottom,
        float centroidX,
        float centroidY,
        bool stateSample,
        bool hasBounds)
    {
        Pixels = pixels;
        Left = left;
        Top = top;
        Right = right;
        Bottom = bottom;
        CentroidX = centroidX;
        CentroidY = centroidY;
        StateSample = stateSample;
        HasBounds = hasBounds;
    }

    public uint[] Pixels { get; }
    public float Left { get; }
    public float Top { get; }
    public float Right { get; }
    public float Bottom { get; }
    public float CentroidX { get; }
    public float CentroidY { get; }
    public bool StateSample { get; }
    public bool HasBounds { get; }
}

internal sealed class MascotStyleMetrics
{
    public string Style { get; set; } = string.Empty;
    public string Mode { get; set; } = string.Empty;
    public string Pack { get; set; } = string.Empty;
    public string PackName { get; set; } = string.Empty;
    public int StatesCount { get; set; } = 21;
    public int Frames { get; set; }
    public int ThumbWidth { get; set; }
    public int ThumbHeight { get; set; }
    public int GridCols { get; set; }
    public int GridRows { get; set; }
    public string BackgroundRgb { get; set; } = "#070B12";
    public bool Clipped { get; set; }
    public int AlphaFringe { get; set; }
    public bool BackgroundEdgeMatch { get; set; } = true;
    public int BackgroundMaxDelta { get; set; }
    public double MaxJitterPx { get; set; }
    public double MaxVerticalJitterPx { get; set; }
    public double RenderMs { get; set; }
    public int BboxX { get; set; }
    public int BboxY { get; set; }
    public int BboxWidth { get; set; }
    public int BboxHeight { get; set; }
    public double MarginLeft { get; set; }
    public double MarginTop { get; set; }
    public double MarginRight { get; set; }
    public double MarginBottom { get; set; }
    public int SheetWidth { get; set; }
    public int SheetHeight { get; set; }
}

internal static class MascotSheetMetrics
{
    internal static MascotStyleMetrics Analyze(List<MascotFrameSample> frames)
    {
        var metrics = new MascotStyleMetrics();
        bool hasUnion = false;
        float unionLeft = 0f;
        float unionTop = 0f;
        float unionRight = 0f;
        float unionBottom = 0f;
        int alphaFringe = 0;
        bool clipped = false;
        int maxBackgroundDelta = 0;
        double stateCentroidXSum = 0;
        double stateCentroidYSum = 0;
        int stateCount = 0;
        for (int i = 0; i < frames.Count; i++)
        {
            MascotFrameSample frame = frames[i];
            uint[] raw = frame.Pixels;
            for (int x = 0; x < MascotSheetRenderer.ThumbWidth; x++)
            {
                CheckBorderPixel(raw[x], ref clipped, ref maxBackgroundDelta);
                CheckBorderPixel(raw[((MascotSheetRenderer.ThumbHeight - 1) * MascotSheetRenderer.ThumbWidth) + x], ref clipped, ref maxBackgroundDelta);
            }

            for (int y = 1; y < MascotSheetRenderer.ThumbHeight - 1; y++)
            {
                int row = y * MascotSheetRenderer.ThumbWidth;
                CheckBorderPixel(raw[row], ref clipped, ref maxBackgroundDelta);
                CheckBorderPixel(raw[row + MascotSheetRenderer.ThumbWidth - 1], ref clipped, ref maxBackgroundDelta);
            }

            alphaFringe += CountAlphaFringe(raw);
            if (frame.HasBounds)
            {
                if (!hasUnion)
                {
                    hasUnion = true;
                    unionLeft = frame.Left;
                    unionTop = frame.Top;
                    unionRight = frame.Right;
                    unionBottom = frame.Bottom;
                }
                else
                {
                    unionLeft = MathF.Min(unionLeft, frame.Left);
                    unionTop = MathF.Min(unionTop, frame.Top);
                    unionRight = MathF.Max(unionRight, frame.Right);
                    unionBottom = MathF.Max(unionBottom, frame.Bottom);
                }

                if (frame.Left <= 0.0001f || frame.Top <= 0.0001f
                    || frame.Right >= 0.9999f || frame.Bottom >= 0.9999f)
                {
                    clipped = true;
                }
            }

            if (frame.StateSample)
            {
                stateCentroidXSum += frame.CentroidX;
                stateCentroidYSum += frame.CentroidY;
                stateCount++;
            }
        }

        double maxJitterPx = 0;
        double maxVerticalJitterPx = 0;
        if (stateCount > 0)
        {
            double meanX = stateCentroidXSum / stateCount;
            double meanY = stateCentroidYSum / stateCount;
            for (int i = 0; i < frames.Count; i++)
            {
                MascotFrameSample frame = frames[i];
                if (!frame.StateSample)
                {
                    continue;
                }

                maxJitterPx = Math.Max(maxJitterPx, Math.Abs(frame.CentroidX - meanX) * MascotSheetRenderer.ThumbWidth);
                maxVerticalJitterPx = Math.Max(maxVerticalJitterPx, Math.Abs(frame.CentroidY - meanY) * MascotSheetRenderer.ThumbHeight);
            }
        }

        metrics.Clipped = clipped;
        metrics.AlphaFringe = alphaFringe;
        metrics.BackgroundMaxDelta = maxBackgroundDelta;
        metrics.BackgroundEdgeMatch = maxBackgroundDelta == 0;
        metrics.MaxJitterPx = maxJitterPx;
        metrics.MaxVerticalJitterPx = maxVerticalJitterPx;
        metrics.Frames = frames.Count;
        if (hasUnion)
        {
            int bx = (int)MathF.Round(unionLeft * MascotSheetRenderer.ThumbWidth);
            int by = (int)MathF.Round(unionTop * MascotSheetRenderer.ThumbHeight);
            int br = (int)MathF.Round(unionRight * MascotSheetRenderer.ThumbWidth);
            int bb = (int)MathF.Round(unionBottom * MascotSheetRenderer.ThumbHeight);
            metrics.BboxX = Math.Clamp(bx, 0, MascotSheetRenderer.ThumbWidth);
            metrics.BboxY = Math.Clamp(by, 0, MascotSheetRenderer.ThumbHeight);
            metrics.BboxWidth = Math.Clamp(br - bx, 0, MascotSheetRenderer.ThumbWidth);
            metrics.BboxHeight = Math.Clamp(bb - by, 0, MascotSheetRenderer.ThumbHeight);
            metrics.MarginLeft = Math.Clamp(unionLeft, 0f, 1f) * 100.0;
            metrics.MarginTop = Math.Clamp(unionTop, 0f, 1f) * 100.0;
            metrics.MarginRight = Math.Clamp(1f - unionRight, 0f, 1f) * 100.0;
            metrics.MarginBottom = Math.Clamp(1f - unionBottom, 0f, 1f) * 100.0;
        }
        else
        {
            metrics.MarginLeft = 100.0;
            metrics.MarginRight = 100.0;
            metrics.MarginTop = 100.0;
            metrics.MarginBottom = 100.0;
        }

        metrics.SheetWidth = (12) + (6 * MascotSheetRenderer.ThumbWidth) + (5 * 6);
        int rows = Math.Max(1, (frames.Count + 5) / 6);
        metrics.SheetHeight = 12 + 18 + (rows * (MascotSheetRenderer.ThumbHeight + 11)) + ((rows - 1) * 6);
        return metrics;
    }
    private static void CheckBorderPixel(uint argb, ref bool clipped, ref int maxDelta)
    {
        uint alpha = argb >> 24;
        if (alpha > 0)
        {
            clipped = true;
        }

        uint composited = MascotSheetRenderer.CompositeOver(MascotSheetRenderer.TargetBackgroundRgb, argb);
        int dr = (int)Math.Abs((int)((composited >> 16) & 0xFFu) - (int)((MascotSheetRenderer.TargetBackgroundRgb >> 16) & 0xFFu));
        int dg = (int)Math.Abs((int)((composited >> 8) & 0xFFu) - (int)((MascotSheetRenderer.TargetBackgroundRgb >> 8) & 0xFFu));
        int db = (int)Math.Abs((int)(composited & 0xFFu) - (int)(MascotSheetRenderer.TargetBackgroundRgb & 0xFFu));
        int delta = Math.Max(dr, Math.Max(dg, db));
        if (delta > maxDelta)
        {
            maxDelta = delta;
        }
    }
    private static int CountAlphaFringe(uint[] raw)
    {
        int fringe = 0;
        for (int y = 0; y < MascotSheetRenderer.ThumbHeight; y++)
        {
            int row = y * MascotSheetRenderer.ThumbWidth;
            for (int x = 0; x < MascotSheetRenderer.ThumbWidth; x++)
            {
                uint argb = raw[row + x];
                uint alpha = argb >> 24;
                if (alpha == 0)
                {
                    if ((argb & 0x00FF_FFFFu) != 0)
                    {
                        fringe++;
                    }

                    continue;
                }

                if (alpha == 255)
                {
                    continue;
                }

                uint rgb = argb & 0x00FF_FFFFu;
                uint r = (rgb >> 16) & 0xFFu;
                uint g = (rgb >> 8) & 0xFFu;
                uint b = rgb & 0xFFu;
                if (r < 190u || g < 190u || b < 190u)
                {
                    continue;
                }

                bool boundary = (x == 0 || (raw[row + x - 1] >> 24) == 0)
                    || (x + 1 >= MascotSheetRenderer.ThumbWidth || (raw[row + x + 1] >> 24) == 0)
                    || (y == 0 || (raw[row - MascotSheetRenderer.ThumbWidth + x] >> 24) == 0)
                    || (y + 1 >= MascotSheetRenderer.ThumbHeight || (raw[row + MascotSheetRenderer.ThumbWidth + x] >> 24) == 0);
                if (boundary)
                {
                    fringe++;
                }
            }
        }

        return fringe;
    }
    internal static async Task WriteJsonAsync(string path, List<MascotStyleMetrics> results)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            MascotStyleMetrics aggregate = Aggregate(results);
            writer.WriteString("pack", aggregate.Pack);
            writer.WriteString("packName", aggregate.PackName);
            writer.WriteString("style", results.Count == 1 ? aggregate.Style : "all");
            writer.WriteString("mode", aggregate.Mode);
            writer.WriteNumber("states", aggregate.StatesCount);
            writer.WriteNumber("frames", aggregate.Frames);
            writer.WriteNumber("thumbWidth", aggregate.ThumbWidth);
            writer.WriteNumber("thumbHeight", aggregate.ThumbHeight);
            writer.WriteNumber("gridCols", aggregate.GridCols);
            writer.WriteNumber("gridRows", aggregate.GridRows);
            writer.WriteString("backgroundRgb", aggregate.BackgroundRgb);
            writer.WriteBoolean("clipped", aggregate.Clipped);
            writer.WriteNumber("alphaFringe", aggregate.AlphaFringe);
            writer.WriteBoolean("backgroundEdgeMatch", aggregate.BackgroundEdgeMatch);
            writer.WriteNumber("backgroundMaxDelta", aggregate.BackgroundMaxDelta);
            writer.WriteStartObject("background");
            writer.WriteString("rgb", aggregate.BackgroundRgb);
            writer.WriteBoolean("edgeMatch", aggregate.BackgroundEdgeMatch);
            writer.WriteNumber("maxDelta", aggregate.BackgroundMaxDelta);
            writer.WriteEndObject();
            writer.WriteNumber("maxJitterPx", aggregate.MaxJitterPx);
            writer.WriteNumber("maxVerticalJitterPx", aggregate.MaxVerticalJitterPx);
            writer.WriteNumber("renderMs", aggregate.RenderMs);
            WriteBounds(writer, "tightBbox", aggregate);
            WriteMargins(writer, aggregate);
            writer.WriteStartArray("styles");
            for (int i = 0; i < results.Count; i++)
            {
                MascotStyleMetrics style = results[i];
                writer.WriteStartObject();
                writer.WriteString("style", style.Style);
                writer.WriteString("mode", style.Mode);
                writer.WriteString("pack", style.Pack);
                writer.WriteString("packName", style.PackName);
                writer.WriteNumber("states", style.StatesCount);
                writer.WriteNumber("frames", style.Frames);
                writer.WriteNumber("gridCols", style.GridCols);
                writer.WriteNumber("gridRows", style.GridRows);
                writer.WriteString("backgroundRgb", style.BackgroundRgb);
                writer.WriteBoolean("clipped", style.Clipped);
                writer.WriteNumber("alphaFringe", style.AlphaFringe);
                writer.WriteBoolean("backgroundEdgeMatch", style.BackgroundEdgeMatch);
                writer.WriteNumber("backgroundMaxDelta", style.BackgroundMaxDelta);
                writer.WriteNumber("maxJitterPx", style.MaxJitterPx);
                writer.WriteNumber("maxVerticalJitterPx", style.MaxVerticalJitterPx);
                writer.WriteNumber("renderMs", style.RenderMs);
                WriteBounds(writer, "tightBbox", style);
                WriteMargins(writer, style);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        await File.WriteAllBytesAsync(path, stream.ToArray()).ConfigureAwait(false);
    }
    private static MascotStyleMetrics Aggregate(List<MascotStyleMetrics> results)
    {
        if (results.Count == 1)
        {
            return results[0];
        }

        MascotStyleMetrics first = results[0];
        bool clipped = false;
        int fringe = 0;
        bool edgeMatch = true;
        int maxDelta = 0;
        double jitter = 0;
        double verticalJitter = 0;
        double renderMs = 0;
        for (int i = 0; i < results.Count; i++)
        {
            MascotStyleMetrics item = results[i];
            clipped |= item.Clipped;
            fringe += item.AlphaFringe;
            edgeMatch &= item.BackgroundEdgeMatch;
            maxDelta = Math.Max(maxDelta, item.BackgroundMaxDelta);
            jitter = Math.Max(jitter, item.MaxJitterPx);
            verticalJitter = Math.Max(verticalJitter, item.MaxVerticalJitterPx);
            renderMs += item.RenderMs;
        }

        return new MascotStyleMetrics
        {
            Pack = first.Pack,
            PackName = first.PackName,
            Style = "all",
            Mode = first.Mode,
            StatesCount = first.StatesCount,
            Frames = first.Frames,
            ThumbWidth = first.ThumbWidth,
            ThumbHeight = first.ThumbHeight,
            GridCols = first.GridCols,
            GridRows = first.GridRows,
            BackgroundRgb = first.BackgroundRgb,
            Clipped = clipped,
            AlphaFringe = fringe,
            BackgroundEdgeMatch = edgeMatch,
            BackgroundMaxDelta = maxDelta,
            MaxJitterPx = jitter,
            MaxVerticalJitterPx = verticalJitter,
            RenderMs = renderMs,
            BboxX = first.BboxX,
            BboxY = first.BboxY,
            BboxWidth = first.BboxWidth,
            BboxHeight = first.BboxHeight,
            MarginLeft = first.MarginLeft,
            MarginTop = first.MarginTop,
            MarginRight = first.MarginRight,
            MarginBottom = first.MarginBottom,
            SheetWidth = first.SheetWidth,
            SheetHeight = first.SheetHeight,
        };
    }
    private static void WriteBounds(Utf8JsonWriter writer, string name, MascotStyleMetrics metrics)
    {
        writer.WriteStartObject(name);
        writer.WriteNumber("x", metrics.BboxX);
        writer.WriteNumber("y", metrics.BboxY);
        writer.WriteNumber("width", metrics.BboxWidth);
        writer.WriteNumber("height", metrics.BboxHeight);
        writer.WriteEndObject();
    }

    private static void WriteMargins(Utf8JsonWriter writer, MascotStyleMetrics metrics)
    {
        writer.WriteStartObject("margins");
        writer.WriteNumber("left", metrics.MarginLeft);
        writer.WriteNumber("top", metrics.MarginTop);
        writer.WriteNumber("right", metrics.MarginRight);
        writer.WriteNumber("bottom", metrics.MarginBottom);
        writer.WriteEndObject();
    }
    internal static string FormatRgb(uint rgb) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"#{(rgb >> 16) & 0xFFu:X2}{(rgb >> 8) & 0xFFu:X2}{rgb & 0xFFu:X2}");
}
