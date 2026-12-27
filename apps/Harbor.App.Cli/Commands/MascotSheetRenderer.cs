using System.Globalization;
using Harbor.Tui.CellForge.Brand;
using Harbor.Tui.CellForge.Mascot;
using Harbor.Tui.CellForge.Widgets;

namespace Harbor.App.Cli.Commands;

internal static class MascotSheetRenderer
{
    internal const int ThumbWidth = 168;
    internal const int ThumbHeight = 108;
    internal const int HybridCols = 42;
    internal const int HybridRows = 18;
    internal const uint TargetBackgroundRgb = 0x070B12u;
    internal const uint LabelRgb = 0x9FB0C8u;
    internal const uint HeaderRgb = 0xE2E8F0u;

    internal static void Render(
        MascotPackResolution resolved,
        MascotArtStyle style,
        string mode,
        List<MascotVisualState> states,
        out uint[] sheet,
        out MascotStyleMetrics metrics)
    {
        if (resolved.UseSdf)
        {
            BuildSdfSheet(resolved, style, mode, states, out sheet, out metrics);
        }
        else
        {
            BuildPixelPackSheet(resolved, style, mode, states, out sheet, out metrics);
        }
    }

    private static void BuildSdfSheet(
        MascotPackResolution resolved,
        MascotArtStyle style,
        string mode,
        List<MascotVisualState> states,
        out uint[] sheet,
        out MascotStyleMetrics metrics)
    {
        List<MascotSheetItem> items = BuildSheetItems(states);
        var renderer = new MascotHiResRenderer(ThumbWidth, ThumbHeight);
        bool hybridMode = string.Equals(mode, "hybrid", StringComparison.OrdinalIgnoreCase);
        var frames = new List<MascotFrameSample>(items.Count);
        for (int i = 0; i < items.Count; i++)
        {
            MascotSheetItem item = items[i];
            MascotEngine engine = CreateEngine(resolved, style, item, hybridMode);
            uint[] raw = new uint[ThumbWidth * ThumbHeight];
            MascotFrameInfo info;
            if (hybridMode)
            {
                RenderHybridCells(engine.Cells, raw);
                info = engine.FrameInfo;
                DrawHybridMicroTag(engine, style, raw);
                float gridW = HybridCols * 2;
                float gridH = HybridRows * 2;
                frames.Add(new MascotFrameSample(
                    raw,
                    info.FigureBounds.Left / gridW,
                    info.FigureBounds.Top / gridH,
                    info.FigureBounds.Right / gridW,
                    info.FigureBounds.Bottom / gridH,
                    info.CentroidX,
                    info.CentroidY,
                    item.StateSample,
                    !info.FigureBounds.IsEmpty));
            }
            else
            {
                _ = renderer.Render(engine);
                renderer.Pixels.CopyTo(raw);
                info = renderer.FrameInfo;
                frames.Add(new MascotFrameSample(
                    raw,
                    info.FigureBounds.Left / (float)ThumbWidth,
                    info.FigureBounds.Top / (float)ThumbHeight,
                    info.FigureBounds.Right / (float)ThumbWidth,
                    info.FigureBounds.Bottom / (float)ThumbHeight,
                    info.CentroidX,
                    info.CentroidY,
                    item.StateSample,
                    !info.FigureBounds.IsEmpty));
            }
        }

        sheet = ComposeSheet(items, frames, resolved.PackName, MascotArtStyles.Name(style), mode);
        metrics = MascotSheetMetrics.Analyze(frames);
    }

    private static MascotEngine CreateEngine(
        MascotPackResolution resolved,
        MascotArtStyle style,
        MascotSheetItem item,
        bool suppressCellMicroTags)
    {
        var engine = new MascotEngine(
            resolved.Candidate,
            HybridCols,
            HybridRows,
            MascotColorMode.TrueColor,
            reducedMotion: false,
            artStyle: style);
        engine.SuppressCellMicroTags = suppressCellMicroTags;
        if (suppressCellMicroTags)
        {
            float cellW = (float)ThumbWidth / HybridCols;
            float cellH = (float)ThumbHeight / HybridRows;
            engine.CellPixelAspect = cellH / cellW;
        }

        if (resolved.SdfModel is not null)
        {
            engine.SetCustomModel(resolved.SdfModel);
        }

        engine.State = item.State;
        if (item.State == MascotVisualState.CacheJackpot || item.Kind == MascotSheetItemKind.AnimCacheJackpot)
        {
            engine.SetCacheHitRatio(0.92f);
        }

        if (item.State == MascotVisualState.Subagents || item.Kind == MascotSheetItemKind.AnimSubagents)
        {
            engine.SetActiveSubagents(3);
        }

        if (item.State is MascotVisualState.Working or MascotVisualState.ToolEdit or MascotVisualState.ToolBash)
        {
            engine.SetActiveTools(2);
        }

        switch (item.Kind)
        {
            case MascotSheetItemKind.AnimBoop:
                engine.State = MascotVisualState.Boop;
                engine.Seek(0.35f);
                _ = engine.HandleClick(HybridCols / 2, HybridRows / 2, 0);
                _ = engine.Tick(0, true);
                _ = engine.Tick(MascotEngine.TickIntervalMs, true);
                break;
            case MascotSheetItemKind.AnimDealWithIt:
                engine.State = MascotVisualState.Idle;
                engine.Seek(0.50f);
                engine.TriggerDealWithIt(0);
                _ = engine.Tick(320, true);
                break;
            case MascotSheetItemKind.AnimCompacting:
                engine.State = MascotVisualState.Compacting;
                engine.Seek(0.60f);
                _ = engine.Tick(600, true);
                break;
            case MascotSheetItemKind.AnimSubagents:
                engine.State = MascotVisualState.Subagents;
                engine.Seek(0.60f);
                _ = engine.Tick(600, true);
                break;
            case MascotSheetItemKind.AnimCacheJackpot:
                engine.State = MascotVisualState.CacheJackpot;
                engine.Seek(0.60f);
                _ = engine.Tick(600, true);
                break;
            default:
                engine.Seek(item.Time);
                _ = engine.Tick((long)(item.Time * 1000f), true);
                break;
        }

        return engine;
    }

    private static void RenderHybridCells(ReadOnlySpan<MascotCell> cells, uint[] raw)
    {
        Array.Clear(raw, 0, raw.Length);
        int cellW = ThumbWidth / HybridCols;
        int cellH = ThumbHeight / HybridRows;
        int halfW = Math.Max(1, cellW / 2);
        int halfH = Math.Max(1, cellH / 2);
        int dotW = Math.Max(1, cellW / 2);
        for (int cy = 0; cy < HybridRows; cy++)
        {
            for (int cx = 0; cx < HybridCols; cx++)
            {
                MascotCell cell = cells[(cy * HybridCols) + cx];
                int ox = cx * cellW;
                int oy = cy * cellH;
                uint bg = 0;
                bool hasBg = TryOpaqueRgb(cell.Bg, out bg);
                uint fg = 0;
                bool hasFg = TryOpaqueRgb(cell.Fg, out fg);
                if (hasBg)
                {
                    FillRect(raw, ox, oy, cellW, cellH, bg);
                }

                if (cell.Rune == MascotCell.Space || !hasFg)
                {
                    continue;
                }

                if (cell.Rune >= 0x2800 && cell.Rune <= 0x28FF)
                {
                    int mask = cell.Rune - 0x2800;
                    if (mask == 0)
                    {
                        continue;
                    }

                    for (int dot = 0; dot < 8; dot++)
                    {
                        if ((mask & (1 << dot)) == 0)
                        {
                            continue;
                        }

                        int col = dot switch { 0 or 1 or 2 or 6 => 0, _ => 1 };
                        int row = dot switch { 0 or 3 => 0, 1 or 4 => 1, 2 or 5 => 2, _ => 3 };
                        int y0 = oy + ((row * cellH) / 4);
                        int y1 = oy + (((row + 1) * cellH) / 4);
                        FillRect(
                            raw,
                            ox + (col * dotW),
                            y0,
                            dotW,
                            Math.Max(1, y1 - y0),
                            fg);
                    }

                    continue;
                }

                int quadrantMask = RuneQuadrantMask(cell.Rune);
                if (quadrantMask > 0)
                {
                    if ((quadrantMask & 1) != 0)
                    {
                        FillRect(raw, ox, oy, halfW, halfH, fg);
                    }

                    if ((quadrantMask & 2) != 0)
                    {
                        FillRect(raw, ox + halfW, oy, cellW - halfW, halfH, fg);
                    }

                    if ((quadrantMask & 4) != 0)
                    {
                        FillRect(raw, ox, oy + halfH, halfW, cellH - halfH, fg);
                    }

                    if ((quadrantMask & 8) != 0)
                    {
                        FillRect(raw, ox + halfW, oy + halfH, cellW - halfW, cellH - halfH, fg);
                    }

                    continue;
                }

                FillRect(raw, ox, oy, cellW, cellH, fg);
            }
        }
    }

    private static void DrawHybridMicroTag(MascotEngine engine, MascotArtStyle style, uint[] raw)
    {
        MascotParticleKind kind;
        switch (engine.State)
        {
            case MascotVisualState.CacheJackpot:
                kind = MascotParticleKind.MicroTagPercent;
                break;
            case MascotVisualState.Success:
                kind = MascotParticleKind.MicroTagCheck;
                break;
            case MascotVisualState.ToolBash:
                kind = MascotParticleKind.MicroTagLightning;
                break;
            default:
                return;
        }

        MascotBounds bounds = engine.FrameInfo.FigureBounds;
        if (bounds.IsEmpty)
        {
            return;
        }

        float gridW = HybridCols * 2;
        float gridH = HybridRows * 2;
        int figureRight = (int)MathF.Round(bounds.Right * (ThumbWidth / gridW));
        int figureTop = (int)MathF.Round(bounds.Top * (ThumbHeight / gridH));
        int figureBottom = (int)MathF.Round(bounds.Bottom * (ThumbHeight / gridH));
        byte value = MascotMicroTags.CachePercent(engine.CacheHitRatio);
        uint rgb = MascotStyleKernel.MicroTagColor(style, MascotMicroTags.BaseColor(kind));
        MascotMicroTags.DrawPlaced(
            raw,
            ThumbWidth,
            ThumbHeight,
            ThumbWidth,
            figureRight,
            figureTop,
            figureBottom,
            kind,
            value,
            rgb,
            MascotStyleKernel.MicroTagAlpha(style));
    }

    private static int RuneQuadrantMask(int rune) => rune switch
    {
        0x2598 => 1,
        0x259D => 2,
        MascotCell.UpperHalfBlock => 3,
        0x2596 => 4,
        0x258C => 5,
        0x259E => 6,
        0x259B => 7,
        0x2597 => 8,
        0x259A => 9,
        0x2590 => 10,
        0x259C => 11,
        MascotCell.LowerHalfBlock => 12,
        0x2599 => 13,
        0x259F => 14,
        MascotCell.FullBlock => 15,
        _ => 0,
    };

    private static void FillRect(uint[] pixels, int x, int y, int width, int height, uint rgb)
    {
        uint argb = 0xFF00_0000u | (rgb & 0x00FF_FFFFu);
        int x0 = Math.Clamp(x, 0, ThumbWidth);
        int y0 = Math.Clamp(y, 0, ThumbHeight);
        int x1 = Math.Clamp(x + width, 0, ThumbWidth);
        int y1 = Math.Clamp(y + height, 0, ThumbHeight);
        for (int py = y0; py < y1; py++)
        {
            int row = py * ThumbWidth;
            for (int px = x0; px < x1; px++)
            {
                pixels[row + px] = argb;
            }
        }
    }

    private static bool TryOpaqueRgb(MascotColor color, out uint rgb)
    {
        if (color.IsDefault)
        {
            rgb = 0;
            return false;
        }

        if (color.IsRgb)
        {
            (byte r, byte g, byte b) = color.RgbChannels;
            rgb = ((uint)r << 16) | ((uint)g << 8) | b;
            return true;
        }

        rgb = 0xE2E8F0u;
        return true;
    }

    private static void BuildPixelPackSheet(
        MascotPackResolution resolved,
        MascotArtStyle style,
        string mode,
        List<MascotVisualState> states,
        out uint[] sheet,
        out MascotStyleMetrics metrics)
    {
        MascotPack pack = resolved.BakedPack ?? MascotPack.BuiltIn;
        List<MascotSheetItem> items = BuildSheetItems(states);
        var frames = new List<MascotFrameSample>(items.Count);
        for (int i = 0; i < items.Count; i++)
        {
            MascotSheetItem item = items[i];
            MascotCanvasFrame canvas = ResolvePixelFrame(pack, item);
            uint[] raw = new uint[ThumbWidth * ThumbHeight];
            DrawCanvasFrame(canvas, raw, out float left, out float top, out float right, out float bottom, out float cx, out float cy, out bool hasContent);
            frames.Add(new MascotFrameSample(raw, left, top, right, bottom, cx, cy, item.StateSample, hasContent));
        }

        sheet = ComposeSheet(items, frames, resolved.PackName, MascotArtStyles.Name(style), mode);
        metrics = MascotSheetMetrics.Analyze(frames);
    }

    private static MascotCanvasFrame ResolvePixelFrame(MascotPack pack, MascotSheetItem item)
    {
        MascotPackState desired = item.Kind switch
        {
            MascotSheetItemKind.AnimDealWithIt => MascotPackState.Boop,
            MascotSheetItemKind.AnimBoop => MascotPackState.Boop,
            _ => MapPackState(item.State),
        };
        MascotCanvasTrack? track = pack.TrackFor(desired);
        if (track is null)
        {
            track = pack.TrackFor(MascotPackState.Idle);
        }

        return track is null ? MascotCanvasFrame.Empty : track.FrameAt(0);
    }

    private static MascotPackState MapPackState(MascotVisualState state) => state switch
    {
        MascotVisualState.Idle or MascotVisualState.Undo or MascotVisualState.Restored
            or MascotVisualState.Success or MascotVisualState.CacheJackpot => MascotPackState.Idle,
        MascotVisualState.Thinking or MascotVisualState.Streaming or MascotVisualState.UserTyping
            or MascotVisualState.HighContext => MascotPackState.Thinking,
        MascotVisualState.Working or MascotVisualState.ToolRead or MascotVisualState.ToolEdit
            or MascotVisualState.ToolBash or MascotVisualState.Compacting => MascotPackState.Working,
        MascotVisualState.Approval => MascotPackState.Approval,
        MascotVisualState.Subagents => MascotPackState.Subagents,
        MascotVisualState.Reconnecting => MascotPackState.Reconnecting,
        MascotVisualState.Error or MascotVisualState.Abort => MascotPackState.Error,
        MascotVisualState.Sleep => MascotPackState.Sleep,
        MascotVisualState.Boop => MascotPackState.Boop,
        _ => MascotPackState.Idle,
    };

    private static void DrawCanvasFrame(
        MascotCanvasFrame frame,
        uint[] raw,
        out float left,
        out float top,
        out float right,
        out float bottom,
        out float centroidX,
        out float centroidY,
        out bool hasContent)
    {
        left = 0f;
        top = 0f;
        right = 0f;
        bottom = 0f;
        centroidX = 0f;
        centroidY = 0f;
        hasContent = false;
        if (frame.Width <= 0 || frame.Height <= 0)
        {
            return;
        }

        int availableW = (int)(ThumbWidth * 0.70f);
        int availableH = (int)(ThumbHeight * 0.70f);
        int cellW = Math.Max(1, availableW / frame.Width);
        int cellH = Math.Max(1, availableH / frame.Height);
        int drawW = frame.Width * cellW;
        int drawH = frame.Height * cellH;
        int originX = (ThumbWidth - drawW) / 2;
        int originY = (ThumbHeight - drawH) / 2;
        long sumX = 0;
        long sumY = 0;
        long count = 0;
        for (int y = 0; y < frame.Height; y++)
        {
            for (int x = 0; x < frame.Width; x++)
            {
                MascotCanvasCell cell = frame.CellAt(x, y);
                if (cell.Glyph.Value == ' ' || cell.Glyph.Value == 0 || cell.Color.IsDefault)
                {
                    continue;
                }

                var (r, g, b) = cell.Color.RgbChannels;
                uint argb = 0xFF00_0000u | ((uint)r << 16) | ((uint)g << 8) | b;
                int px0 = originX + (x * cellW);
                int py0 = originY + (y * cellH);
                for (int py = py0; py < py0 + cellH; py++)
                {
                    int row = py * ThumbWidth;
                    for (int px = px0; px < px0 + cellW; px++)
                    {
                        raw[row + px] = argb;
                        sumX += px;
                        sumY += py;
                        count++;
                    }
                }
            }
        }

        if (count == 0)
        {
            return;
        }

        int minX = ThumbWidth;
        int minY = ThumbHeight;
        int maxX = -1;
        int maxY = -1;
        for (int y = 0; y < ThumbHeight; y++)
        {
            for (int x = 0; x < ThumbWidth; x++)
            {
                if ((raw[(y * ThumbWidth) + x] >> 24) == 0)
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
            }
        }

        if (maxX < minX)
        {
            return;
        }

        hasContent = true;
        left = minX / (float)ThumbWidth;
        top = minY / (float)ThumbHeight;
        right = (maxX + 1) / (float)ThumbWidth;
        bottom = (maxY + 1) / (float)ThumbHeight;
        centroidX = (sumX / (float)count) / ThumbWidth;
        centroidY = (sumY / (float)count) / ThumbHeight;
    }

    private static List<MascotSheetItem> BuildSheetItems(List<MascotVisualState> states)
    {
        var items = new List<MascotSheetItem>(states.Count + 9);
        for (int i = 0; i < states.Count; i++)
        {
            MascotVisualState state = states[i];
            items.Add(new MascotSheetItem(
                state.ToString().ToLowerInvariant(),
                MascotSheetItemKind.State,
                state,
                0,
                0.60f,
                true));
        }

        float[] microTimes = [1.0f, 19.0f, 41.0f, 57.0f];
        for (int i = 0; i < microTimes.Length; i++)
        {
            items.Add(new MascotSheetItem(
                "idle micro " + i.ToString(CultureInfo.InvariantCulture),
                MascotSheetItemKind.IdleMicro,
                MascotVisualState.Idle,
                i,
                microTimes[i],
                false));
        }

        items.Add(new MascotSheetItem("anim boop", MascotSheetItemKind.AnimBoop, MascotVisualState.Boop, 0, 0.35f, false));
        items.Add(new MascotSheetItem("anim cachejackpot", MascotSheetItemKind.AnimCacheJackpot, MascotVisualState.CacheJackpot, 0, 0.60f, false));
        items.Add(new MascotSheetItem("anim dealwithit", MascotSheetItemKind.AnimDealWithIt, MascotVisualState.Idle, 0, 0.50f, false));
        items.Add(new MascotSheetItem("anim compacting", MascotSheetItemKind.AnimCompacting, MascotVisualState.Compacting, 0, 0.60f, false));
        items.Add(new MascotSheetItem("anim subagents", MascotSheetItemKind.AnimSubagents, MascotVisualState.Subagents, 0, 0.60f, false));
        return items;
    }

    private static uint[] ComposeSheet(
        List<MascotSheetItem> items,
        List<MascotFrameSample> frames,
        string packName,
        string styleName,
        string mode)
    {
        const int gridCols = 6;
        const int gap = 6;
        const int margin = 6;
        const int labelHeight = 11;
        const int headerHeight = 18;
        int rows = Math.Max(1, (items.Count + gridCols - 1) / gridCols);
        int sheetWidth = (margin * 2) + (gridCols * ThumbWidth) + ((gridCols - 1) * gap);
        int sheetHeight = (margin * 2) + headerHeight + (rows * (ThumbHeight + labelHeight)) + ((rows - 1) * gap);
        uint background = 0xFF00_0000u | TargetBackgroundRgb;
        uint[] sheet = new uint[sheetWidth * sheetHeight];
        Array.Fill(sheet, background);
        string title = $"{packName} / {styleName} / {mode} / {items.Count} frames";
        MascotSheetFont.Draw(sheet, sheetWidth, sheetHeight, margin, margin, title, HeaderRgb, 1);
        for (int i = 0; i < items.Count; i++)
        {
            int col = i % gridCols;
            int row = i / gridCols;
            int tileX = margin + (col * (ThumbWidth + gap));
            int tileY = margin + headerHeight + (row * (ThumbHeight + labelHeight + gap));
            MascotSheetFont.Draw(sheet, sheetWidth, sheetHeight, tileX + 1, tileY, items[i].Label, LabelRgb, 1);
            int imageY = tileY + labelHeight;
            uint[] raw = frames[i].Pixels;
            for (int y = 0; y < ThumbHeight; y++)
            {
                int destRow = (imageY + y) * sheetWidth + tileX;
                int srcRow = y * ThumbWidth;
                for (int x = 0; x < ThumbWidth; x++)
                {
                    sheet[destRow + x] = CompositeOver(TargetBackgroundRgb, raw[srcRow + x]);
                }
            }
        }

        return sheet;
    }

    internal static uint CompositeOver(uint backgroundRgb, uint argb)
    {
        uint alpha = argb >> 24;
        if (alpha == 0)
        {
            return 0xFF00_0000u | (backgroundRgb & 0x00FF_FFFFu);
        }

        uint rgb = argb & 0x00FF_FFFFu;
        if (alpha == 255)
        {
            return 0xFF00_0000u | rgb;
        }

        float t = alpha / 255f;
        int br = (int)((backgroundRgb >> 16) & 0xFFu);
        int bg = (int)((backgroundRgb >> 8) & 0xFFu);
        int bb = (int)(backgroundRgb & 0xFFu);
        int sr = (int)((rgb >> 16) & 0xFFu);
        int sg = (int)((rgb >> 8) & 0xFFu);
        int sb = (int)(rgb & 0xFFu);
        int r = (int)(br + ((sr - br) * t) + 0.5f);
        int g = (int)(bg + ((sg - bg) * t) + 0.5f);
        int b = (int)(bb + ((sb - bb) * t) + 0.5f);
        return 0xFF00_0000u
            | ((uint)Math.Clamp(r, 0, 255) << 16)
            | ((uint)Math.Clamp(g, 0, 255) << 8)
            | (uint)Math.Clamp(b, 0, 255);
    }
}
