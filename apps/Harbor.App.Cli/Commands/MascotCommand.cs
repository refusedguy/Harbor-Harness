using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using ConsoleAppFramework;
using Harbor.App.Cli.Repl;
using Harbor.Application.Configuration;
using Harbor.Tui.CellForge.Brand;
using Harbor.Tui.CellForge.Mascot;
using Harbor.Tui.CellForge.Widgets;

namespace Harbor.App.Cli.Commands;

/// <summary>
///     <c>harbor mascot validate &lt;file&gt; | list | render &lt;id-or-json&gt;</c> — validate
///     custom mascot pack JSON (schema, bounds, SDF primitives, pixel palette),
///     bake it through the presentation adapter so limit errors surface before a
///     session starts, and render headless contact sheets + metrics for built-ins
///     and custom packs.
/// </summary>
public sealed class MascotCommand
{
    private const int ThumbWidth = 168;
    private const int ThumbHeight = 108;
    private const int HybridCols = 42;
    private const int HybridRows = 18;
    private const uint TargetBackgroundRgb = 0x070B12u;
    private const uint LabelRgb = 0x9FB0C8u;
    private const uint HeaderRgb = 0xE2E8F0u;

    private static readonly Dictionary<string, MascotVisualState> StateNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["idle"] = MascotVisualState.Idle,
        ["thinking"] = MascotVisualState.Thinking,
        ["working"] = MascotVisualState.Working,
        ["toolcall"] = MascotVisualState.Working,
        ["approval"] = MascotVisualState.Approval,
        ["awaiting"] = MascotVisualState.Approval,
        ["subagents"] = MascotVisualState.Subagents,
        ["reconnecting"] = MascotVisualState.Reconnecting,
        ["reconnect"] = MascotVisualState.Reconnecting,
        ["error"] = MascotVisualState.Error,
        ["success"] = MascotVisualState.Success,
        ["sleep"] = MascotVisualState.Sleep,
        ["sleeping"] = MascotVisualState.Sleep,
        ["boop"] = MascotVisualState.Boop,
        ["usertyping"] = MascotVisualState.UserTyping,
        ["typing"] = MascotVisualState.UserTyping,
        ["streaming"] = MascotVisualState.Streaming,
        ["stream"] = MascotVisualState.Streaming,
        ["toolread"] = MascotVisualState.ToolRead,
        ["read"] = MascotVisualState.ToolRead,
        ["tooledit"] = MascotVisualState.ToolEdit,
        ["edit"] = MascotVisualState.ToolEdit,
        ["toolbash"] = MascotVisualState.ToolBash,
        ["bash"] = MascotVisualState.ToolBash,
        ["cachejackpot"] = MascotVisualState.CacheJackpot,
        ["cache"] = MascotVisualState.CacheJackpot,
        ["highcontext"] = MascotVisualState.HighContext,
        ["context"] = MascotVisualState.HighContext,
        ["compacting"] = MascotVisualState.Compacting,
        ["compact"] = MascotVisualState.Compacting,
        ["restored"] = MascotVisualState.Restored,
        ["undo"] = MascotVisualState.Undo,
        ["abort"] = MascotVisualState.Abort,
        ["aborted"] = MascotVisualState.Abort,
    };

    private readonly TextWriter _output;
    private readonly TextWriter _error;

    public MascotCommand(TextWriter output, TextWriter error)
    {
        _output = output;
        _error = error;
    }

    public Task<int> ExecuteAsync(string[] args, CancellationToken ct = default)
    {
        string sub = args.Length > 0 ? args[0].ToLowerInvariant() : "list";
        return sub switch
        {
            "validate" or "check" => ValidateAsync(args.Skip(1).ToArray()),
            "list" or "ls" => ListAsync(),
            "render" or "sheet" or "contact-sheet" => RenderAsync(args.Skip(1).ToArray()),
            _ => UsageAsync(),
        };
    }

    private async Task<int> ValidateAsync(string[] args)
    {
        string? path = null;
        foreach (string arg in args)
        {
            if (!arg.StartsWith('-'))
            {
                path = arg;
                break;
            }
        }

        if (string.IsNullOrWhiteSpace(path))
        {
            await _error.WriteLineAsync("Usage: harbor mascot validate <file.json>").ConfigureAwait(false);
            return 2;
        }

        CSharpFunctionalExtensions.Result<MascotPackConfig> loaded = MascotPackLoader.LoadFile(path);
        if (loaded.IsFailure)
        {
            await _error.WriteLineAsync("mascot: " + loaded.Error).ConfigureAwait(false);
            return 1;
        }

        MascotPackConfig config = loaded.Value;
        CSharpFunctionalExtensions.Result<MascotPack> baked = MascotPackAdapter.Bake(config);
        if (baked.IsFailure)
        {
            await _error.WriteLineAsync("mascot: " + baked.Error).ConfigureAwait(false);
            return 1;
        }

        MascotPack pack = baked.Value;
        int frames = 0;
        foreach (MascotCanvasTrack? track in pack.Tracks)
        {
            if (track is not null)
                frames += track.Frames.Length;
        }

        string sdf = config.SdfModel is { } model ? model.Primitives.Count.ToString() : "no";
        string locales = config.Quips.Count == 0 ? "none" : string.Join(",", config.Quips.Keys);
        await _output.WriteLineAsync(
            $"valid mascot pack '{pack.Id}': {pack.Name} (preset: {(config.Preset.Length == 0 ? "custom" : config.Preset)}, " +
            $"states: {config.States.Count}, frames: {frames}, sdf: {sdf}, quips: {locales})").ConfigureAwait(false);
        return 0;
    }

    private async Task<int> ListAsync()
    {
        CSharpFunctionalExtensions.Result<MascotPackCatalog> loaded = MascotPackLoader.LoadDirectory();
        if (loaded.IsFailure)
        {
            await _error.WriteLineAsync("mascot: " + loaded.Error).ConfigureAwait(false);
            return 1;
        }

        MascotPackCatalog catalog = loaded.Value;
        if (catalog.Packs.Count == 0)
        {
            await _output.WriteLineAsync("(no custom mascot packs installed)").ConfigureAwait(false);
        }
        else
        {
            foreach (MascotPackConfig pack in catalog.Packs)
            {
                string sdf = pack.SdfModel is { } model ? $", sdf: {model.Primitives.Count}" : string.Empty;
                await _output.WriteLineAsync(
                    $"{pack.Id} — {pack.Name} (states: {pack.States.Count}{sdf})").ConfigureAwait(false);
            }
        }

        foreach (string error in catalog.Errors)
        {
            await _error.WriteLineAsync("! " + error).ConfigureAwait(false);
        }

        return catalog.Errors.Count == 0 ? 0 : 1;
    }

    private async Task<int> RenderAsync(string[] args)
    {
        string statesArg = "all";
        string mode = "kitty";
        string styleArg = "balatro";
        string? outDir = null;
        string? target = null;

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (arg is "-h" or "--help")
            {
                await WriteRenderUsageAsync(_output).ConfigureAwait(false);
                return 0;
            }

            if (arg == "--states")
            {
                if (i + 1 >= args.Length)
                {
                    return await RenderArgErrorAsync("--states needs a value").ConfigureAwait(false);
                }

                statesArg = args[++i];
                continue;
            }

            if (arg == "--mode")
            {
                if (i + 1 >= args.Length)
                {
                    return await RenderArgErrorAsync("--mode needs a value").ConfigureAwait(false);
                }

                mode = args[++i].Trim().ToLowerInvariant();
                continue;
            }

            if (arg == "--style")
            {
                if (i + 1 >= args.Length)
                {
                    return await RenderArgErrorAsync("--style needs a value").ConfigureAwait(false);
                }

                styleArg = args[++i].Trim().ToLowerInvariant();
                continue;
            }

            if (arg == "--out")
            {
                if (i + 1 >= args.Length)
                {
                    return await RenderArgErrorAsync("--out needs a value").ConfigureAwait(false);
                }

                outDir = args[++i];
                continue;
            }

            if (arg.StartsWith('-'))
            {
                return await RenderArgErrorAsync($"unknown option '{arg}'").ConfigureAwait(false);
            }

            if (target is not null)
            {
                return await RenderArgErrorAsync($"unexpected extra argument '{arg}'").ConfigureAwait(false);
            }

            target = arg;
        }

        if (string.IsNullOrWhiteSpace(target))
        {
            return await RenderArgErrorAsync("render needs <id-or-json>").ConfigureAwait(false);
        }

        if (mode is not ("kitty" or "hybrid"))
        {
            return await RenderArgErrorAsync("--mode must be kitty or hybrid").ConfigureAwait(false);
        }

        List<MascotVisualState> selectedStates = [];
        if (!string.Equals(statesArg, "all", StringComparison.OrdinalIgnoreCase))
        {
            string[] parts = statesArg.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            foreach (string part in parts)
            {
                if (!TryParseStateName(part, out MascotVisualState parsed))
                {
                    return await RenderArgErrorAsync($"unknown state '{part}'").ConfigureAwait(false);
                }

                selectedStates.Add(parsed);
            }

            if (selectedStates.Count == 0)
            {
                return await RenderArgErrorAsync("--states needs 'all' or a comma-separated state list").ConfigureAwait(false);
            }
        }
        else
        {
            for (int i = 0; i < MascotVisualStateInfo.Count; i++)
            {
                selectedStates.Add((MascotVisualState)i);
            }
        }

        List<MascotArtStyle> styles = [];
        if (string.Equals(styleArg, "all", StringComparison.OrdinalIgnoreCase))
        {
            styles.Add(MascotArtStyle.HarborCel);
            styles.Add(MascotArtStyle.BalatroArcade);
            styles.Add(MascotArtStyle.HarborMix);
        }
        else if (MascotArtStyles.TryParse(styleArg, out MascotArtStyle style))
        {
            styles.Add(style);
        }
        else
        {
            return await RenderArgErrorAsync("--style must be cel, balatro, mix, or all").ConfigureAwait(false);
        }

        string outputDir = string.IsNullOrWhiteSpace(outDir)
            ? Path.Combine(Directory.GetCurrentDirectory(), "mascot-render")
            : outDir;
        try
        {
            Directory.CreateDirectory(outputDir);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            await _error.WriteLineAsync("mascot: cannot create output directory: " + ex.Message).ConfigureAwait(false);
            return 1;
        }

        PackResolution resolved = ResolvePack(target);
        if (resolved.Error is not null)
        {
            await _error.WriteLineAsync("mascot: " + resolved.Error).ConfigureAwait(false);
            return 1;
        }

        string safeId = SanitizeFileName(resolved.PackId);
        var results = new List<StyleMetrics>();
        bool failed = false;
        foreach (MascotArtStyle artStyle in styles)
        {
            Stopwatch stopwatch = Stopwatch.StartNew();
            StyleMetrics metrics;
            uint[] sheet;
            if (resolved.UseSdf)
            {
                BuildSdfSheet(
                    resolved,
                    artStyle,
                    mode,
                    selectedStates,
                    out sheet,
                    out metrics);
            }
            else
            {
                BuildPixelPackSheet(
                    resolved,
                    artStyle,
                    mode,
                    selectedStates,
                    out sheet,
                    out metrics);
            }

            stopwatch.Stop();
            metrics.RenderMs = stopwatch.Elapsed.TotalMilliseconds;
            metrics.Style = MascotArtStyles.Name(artStyle);
            metrics.Mode = mode;
            metrics.Pack = resolved.PackId;
            metrics.PackName = resolved.PackName;
            metrics.ThumbWidth = ThumbWidth;
            metrics.ThumbHeight = ThumbHeight;
            metrics.GridCols = HybridCols;
            metrics.GridRows = HybridRows;
            metrics.BackgroundRgb = FormatRgb(TargetBackgroundRgb);

            string styleName = metrics.Style;
            string pngPath = Path.Combine(outputDir, $"{safeId}-{styleName}.png");
            try
            {
                byte[] png = MascotPngEncoder.EncodeArgb(sheet, metrics.SheetWidth, metrics.SheetHeight);
                await File.WriteAllBytesAsync(pngPath, png).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                await _error.WriteLineAsync("mascot: cannot write contact sheet: " + ex.Message).ConfigureAwait(false);
                return 1;
            }

            metrics.StatesCount = selectedStates.Count;
            results.Add(metrics);
            failed |= metrics.Clipped || metrics.AlphaFringe > 0 || !metrics.BackgroundEdgeMatch;
            await _output.WriteLineAsync(string.Create(
                CultureInfo.InvariantCulture,
                $"style={metrics.Style} mode={metrics.Mode} sheet={pngPath} clipped={BoolText(metrics.Clipped)} " +
                $"alphaFringe={metrics.AlphaFringe} background={(metrics.BackgroundEdgeMatch ? "ok" : "mismatch")} " +
                $"maxJitterPx={metrics.MaxJitterPx:F2} bbox={metrics.BboxWidth}x{metrics.BboxHeight} " +
                $"timeMs={metrics.RenderMs:F1}")).ConfigureAwait(false);
        }

        string metricsPath = styles.Count == 1
            ? Path.Combine(outputDir, $"{safeId}-{MascotArtStyles.Name(styles[0])}.json")
            : Path.Combine(outputDir, $"{safeId}-all.json");
        try
        {
            await WriteMetricsJsonAsync(metricsPath, results).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            await _error.WriteLineAsync("mascot: cannot write metrics: " + ex.Message).ConfigureAwait(false);
            return 1;
        }

        await _output.WriteLineAsync(
            $"mascot render {resolved.PackId} mode={mode} style={(styles.Count == 1 ? MascotArtStyles.Name(styles[0]) : "all")} " +
            $"metrics={metricsPath} clipped={BoolText(results.Exists(static r => r.Clipped))} " +
            $"alphaFringe={SumFringe(results)} background={(AllBackgroundOk(results) ? "ok" : "mismatch")}").ConfigureAwait(false);
        return failed ? 1 : 0;
    }

    private static string BoolText(bool value) => value ? "true" : "false";

    private static int SumFringe(List<StyleMetrics> results)
    {
        int total = 0;
        for (int i = 0; i < results.Count; i++)
        {
            total += results[i].AlphaFringe;
        }

        return total;
    }

    private static bool AllBackgroundOk(List<StyleMetrics> results)
    {
        for (int i = 0; i < results.Count; i++)
        {
            if (!results[i].BackgroundEdgeMatch)
            {
                return false;
            }
        }

        return true;
    }

    private async Task<int> RenderArgErrorAsync(string message)
    {
        await _error.WriteLineAsync("mascot render: " + message).ConfigureAwait(false);
        await WriteRenderUsageAsync(_error).ConfigureAwait(false);
        return 2;
    }

    private static Task WriteRenderUsageAsync(TextWriter writer) =>
        writer.WriteLineAsync(
            "Usage: harbor mascot render <id-or-json> [--states all] [--mode kitty|hybrid] " +
            "[--style cel|balatro|mix|all] [--out <dir>]\n" +
            "  defaults: --states all, --mode kitty, --style balatro (single sheet), --out ./mascot-render\n" +
            "  --style all renders cel, balatro and mix sheets into one combined metrics file");

    private PackResolution ResolvePack(string target)
    {
        if (MascotCandidates.TryParse(target, out MascotCandidateId candidate)
            && !target.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        {
            string id = candidate switch
            {
                MascotCandidateId.Portopus => "portopus",
                MascotCandidateId.BeaconBuoy => "beacon-buoy",
                MascotCandidateId.BosunCat => "bosun-cat",
                MascotCandidateId.HermitShell => "hermit-shell",
                MascotCandidateId.HarborSeal => "seal",
                _ => "portopus",
            };
            return new PackResolution
            {
                PackId = id,
                PackName = MascotCandidates.Name(candidate),
                Candidate = candidate,
                SdfModel = null,
                UseSdf = true,
                BakedPack = null,
                Error = null,
            };
        }

        CSharpFunctionalExtensions.Result<MascotPackConfig> loaded = MascotPackLoader.LoadFile(target);
        if (loaded.IsFailure)
        {
            return new PackResolution { Error = loaded.Error };
        }

        CSharpFunctionalExtensions.Result<MascotPack> baked = MascotPackAdapter.Bake(loaded.Value);
        if (baked.IsFailure)
        {
            return new PackResolution { Error = baked.Error };
        }

        MascotPack pack = baked.Value;
        if (pack.IsThreeD)
        {
            return new PackResolution
            {
                PackId = pack.Id,
                PackName = pack.Name,
                Candidate = pack.ThreeDCandidate,
                SdfModel = pack.SdfModel,
                UseSdf = true,
                BakedPack = pack,
                Error = null,
            };
        }

        return new PackResolution
        {
            PackId = pack.Id,
            PackName = pack.Name,
            Candidate = pack.ThreeDCandidate,
            SdfModel = null,
            UseSdf = false,
            BakedPack = pack,
            Error = null,
        };
    }

    private static void BuildSdfSheet(
        PackResolution resolved,
        MascotArtStyle style,
        string mode,
        List<MascotVisualState> states,
        out uint[] sheet,
        out StyleMetrics metrics)
    {
        List<SheetItem> items = BuildSheetItems(states);
        var renderer = new MascotHiResRenderer(ThumbWidth, ThumbHeight);
        bool hybridMode = string.Equals(mode, "hybrid", StringComparison.OrdinalIgnoreCase);
        var frames = new List<FrameSample>(items.Count);
        for (int i = 0; i < items.Count; i++)
        {
            SheetItem item = items[i];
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
                frames.Add(new FrameSample(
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
                frames.Add(new FrameSample(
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
        metrics = AnalyzeFrames(frames);
    }

    private static MascotEngine CreateEngine(
        PackResolution resolved,
        MascotArtStyle style,
        SheetItem item,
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
        if (item.State == MascotVisualState.CacheJackpot || item.Kind == SheetItemKind.AnimCacheJackpot)
        {
            engine.SetCacheHitRatio(0.92f);
        }

        if (item.State == MascotVisualState.Subagents || item.Kind == SheetItemKind.AnimSubagents)
        {
            engine.SetActiveSubagents(3);
        }

        if (item.State is MascotVisualState.Working or MascotVisualState.ToolEdit or MascotVisualState.ToolBash)
        {
            engine.SetActiveTools(2);
        }

        switch (item.Kind)
        {
            case SheetItemKind.AnimBoop:
                engine.State = MascotVisualState.Boop;
                engine.Seek(0.35f);
                _ = engine.HandleClick(HybridCols / 2, HybridRows / 2, 0);
                _ = engine.Tick(0, true);
                _ = engine.Tick(MascotEngine.TickIntervalMs, true);
                break;
            case SheetItemKind.AnimDealWithIt:
                engine.State = MascotVisualState.Idle;
                engine.Seek(0.50f);
                engine.TriggerDealWithIt(0);
                _ = engine.Tick(160, true);
                break;
            case SheetItemKind.AnimCompacting:
                engine.State = MascotVisualState.Compacting;
                engine.Seek(0.60f);
                _ = engine.Tick(600, true);
                break;
            case SheetItemKind.AnimSubagents:
                engine.State = MascotVisualState.Subagents;
                engine.Seek(0.60f);
                _ = engine.Tick(600, true);
                break;
            case SheetItemKind.AnimCacheJackpot:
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

    private void BuildPixelPackSheet(
        PackResolution resolved,
        MascotArtStyle style,
        string mode,
        List<MascotVisualState> states,
        out uint[] sheet,
        out StyleMetrics metrics)
    {
        MascotPack pack = resolved.BakedPack ?? MascotPack.BuiltIn;
        List<SheetItem> items = BuildSheetItems(states);
        var frames = new List<FrameSample>(items.Count);
        for (int i = 0; i < items.Count; i++)
        {
            SheetItem item = items[i];
            MascotCanvasFrame canvas = ResolvePixelFrame(pack, item);
            uint[] raw = new uint[ThumbWidth * ThumbHeight];
            DrawCanvasFrame(canvas, raw, out float left, out float top, out float right, out float bottom, out float cx, out float cy, out bool hasContent);
            frames.Add(new FrameSample(raw, left, top, right, bottom, cx, cy, item.StateSample, hasContent));
        }

        sheet = ComposeSheet(items, frames, resolved.PackName, MascotArtStyles.Name(style), mode);
        metrics = AnalyzeFrames(frames);
    }

    private static MascotCanvasFrame ResolvePixelFrame(MascotPack pack, SheetItem item)
    {
        MascotPackState desired = item.Kind switch
        {
            SheetItemKind.AnimDealWithIt => MascotPackState.Boop,
            SheetItemKind.AnimBoop => MascotPackState.Boop,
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

    private static List<SheetItem> BuildSheetItems(List<MascotVisualState> states)
    {
        var items = new List<SheetItem>(states.Count + 9);
        for (int i = 0; i < states.Count; i++)
        {
            MascotVisualState state = states[i];
            items.Add(new SheetItem(
                state.ToString().ToLowerInvariant(),
                SheetItemKind.State,
                state,
                0,
                0.60f,
                true));
        }

        float[] microTimes = [1.0f, 19.0f, 41.0f, 57.0f];
        for (int i = 0; i < microTimes.Length; i++)
        {
            items.Add(new SheetItem(
                "idle micro " + i.ToString(CultureInfo.InvariantCulture),
                SheetItemKind.IdleMicro,
                MascotVisualState.Idle,
                i,
                microTimes[i],
                false));
        }

        items.Add(new SheetItem("anim boop", SheetItemKind.AnimBoop, MascotVisualState.Boop, 0, 0.35f, false));
        items.Add(new SheetItem("anim cachejackpot", SheetItemKind.AnimCacheJackpot, MascotVisualState.CacheJackpot, 0, 0.60f, false));
        items.Add(new SheetItem("anim dealwithit", SheetItemKind.AnimDealWithIt, MascotVisualState.Idle, 0, 0.50f, false));
        items.Add(new SheetItem("anim compacting", SheetItemKind.AnimCompacting, MascotVisualState.Compacting, 0, 0.60f, false));
        items.Add(new SheetItem("anim subagents", SheetItemKind.AnimSubagents, MascotVisualState.Subagents, 0, 0.60f, false));
        return items;
    }

    private static uint[] ComposeSheet(
        List<SheetItem> items,
        List<FrameSample> frames,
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

    private static StyleMetrics AnalyzeFrames(List<FrameSample> frames)
    {
        var metrics = new StyleMetrics();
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
            FrameSample frame = frames[i];
            uint[] raw = frame.Pixels;
            for (int x = 0; x < ThumbWidth; x++)
            {
                CheckBorderPixel(raw[x], ref clipped, ref maxBackgroundDelta);
                CheckBorderPixel(raw[((ThumbHeight - 1) * ThumbWidth) + x], ref clipped, ref maxBackgroundDelta);
            }

            for (int y = 1; y < ThumbHeight - 1; y++)
            {
                int row = y * ThumbWidth;
                CheckBorderPixel(raw[row], ref clipped, ref maxBackgroundDelta);
                CheckBorderPixel(raw[row + ThumbWidth - 1], ref clipped, ref maxBackgroundDelta);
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
                FrameSample frame = frames[i];
                if (!frame.StateSample)
                {
                    continue;
                }

                maxJitterPx = Math.Max(maxJitterPx, Math.Abs(frame.CentroidX - meanX) * ThumbWidth);
                maxVerticalJitterPx = Math.Max(maxVerticalJitterPx, Math.Abs(frame.CentroidY - meanY) * ThumbHeight);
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
            int bx = (int)MathF.Round(unionLeft * ThumbWidth);
            int by = (int)MathF.Round(unionTop * ThumbHeight);
            int br = (int)MathF.Round(unionRight * ThumbWidth);
            int bb = (int)MathF.Round(unionBottom * ThumbHeight);
            metrics.BboxX = Math.Clamp(bx, 0, ThumbWidth);
            metrics.BboxY = Math.Clamp(by, 0, ThumbHeight);
            metrics.BboxWidth = Math.Clamp(br - bx, 0, ThumbWidth);
            metrics.BboxHeight = Math.Clamp(bb - by, 0, ThumbHeight);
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

        metrics.SheetWidth = (12) + (6 * ThumbWidth) + (5 * 6);
        int rows = Math.Max(1, (frames.Count + 5) / 6);
        metrics.SheetHeight = 12 + 18 + (rows * (ThumbHeight + 11)) + ((rows - 1) * 6);
        return metrics;
    }

    private static void CheckBorderPixel(uint argb, ref bool clipped, ref int maxDelta)
    {
        uint alpha = argb >> 24;
        if (alpha > 0)
        {
            clipped = true;
        }

        uint composited = CompositeOver(TargetBackgroundRgb, argb);
        int dr = (int)Math.Abs((int)((composited >> 16) & 0xFFu) - (int)((TargetBackgroundRgb >> 16) & 0xFFu));
        int dg = (int)Math.Abs((int)((composited >> 8) & 0xFFu) - (int)((TargetBackgroundRgb >> 8) & 0xFFu));
        int db = (int)Math.Abs((int)(composited & 0xFFu) - (int)(TargetBackgroundRgb & 0xFFu));
        int delta = Math.Max(dr, Math.Max(dg, db));
        if (delta > maxDelta)
        {
            maxDelta = delta;
        }
    }

    private static uint CompositeOver(uint backgroundRgb, uint argb)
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

    private static int CountAlphaFringe(uint[] raw)
    {
        int fringe = 0;
        for (int y = 0; y < ThumbHeight; y++)
        {
            int row = y * ThumbWidth;
            for (int x = 0; x < ThumbWidth; x++)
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
                    || (x + 1 >= ThumbWidth || (raw[row + x + 1] >> 24) == 0)
                    || (y == 0 || (raw[row - ThumbWidth + x] >> 24) == 0)
                    || (y + 1 >= ThumbHeight || (raw[row + ThumbWidth + x] >> 24) == 0);
                if (boundary)
                {
                    fringe++;
                }
            }
        }

        return fringe;
    }

    private static async Task WriteMetricsJsonAsync(string path, List<StyleMetrics> results)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            StyleMetrics aggregate = Aggregate(results);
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
                StyleMetrics style = results[i];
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

    private static StyleMetrics Aggregate(List<StyleMetrics> results)
    {
        if (results.Count == 1)
        {
            return results[0];
        }

        StyleMetrics first = results[0];
        bool clipped = false;
        int fringe = 0;
        bool edgeMatch = true;
        int maxDelta = 0;
        double jitter = 0;
        double verticalJitter = 0;
        double renderMs = 0;
        for (int i = 0; i < results.Count; i++)
        {
            StyleMetrics item = results[i];
            clipped |= item.Clipped;
            fringe += item.AlphaFringe;
            edgeMatch &= item.BackgroundEdgeMatch;
            maxDelta = Math.Max(maxDelta, item.BackgroundMaxDelta);
            jitter = Math.Max(jitter, item.MaxJitterPx);
            verticalJitter = Math.Max(verticalJitter, item.MaxVerticalJitterPx);
            renderMs += item.RenderMs;
        }

        return new StyleMetrics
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

    private static void WriteBounds(Utf8JsonWriter writer, string name, StyleMetrics metrics)
    {
        writer.WriteStartObject(name);
        writer.WriteNumber("x", metrics.BboxX);
        writer.WriteNumber("y", metrics.BboxY);
        writer.WriteNumber("width", metrics.BboxWidth);
        writer.WriteNumber("height", metrics.BboxHeight);
        writer.WriteEndObject();
    }

    private static void WriteMargins(Utf8JsonWriter writer, StyleMetrics metrics)
    {
        writer.WriteStartObject("margins");
        writer.WriteNumber("left", metrics.MarginLeft);
        writer.WriteNumber("top", metrics.MarginTop);
        writer.WriteNumber("right", metrics.MarginRight);
        writer.WriteNumber("bottom", metrics.MarginBottom);
        writer.WriteEndObject();
    }

    private static string FormatRgb(uint rgb) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"#{(rgb >> 16) & 0xFFu:X2}{(rgb >> 8) & 0xFFu:X2}{rgb & 0xFFu:X2}");

    private static string SanitizeFileName(string value)
    {
        var builder = new StringBuilder(value.Length);
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (char.IsLetterOrDigit(c) || c is '-' or '_' or '.')
            {
                builder.Append(c);
            }
            else
            {
                builder.Append('-');
            }
        }

        return builder.Length == 0 ? "mascot" : builder.ToString();
    }

    private static bool TryParseStateName(string raw, out MascotVisualState state)
    {
        string key = raw.Trim().ToLowerInvariant().Replace("-", string.Empty, StringComparison.Ordinal);
        if (StateNames.TryGetValue(key, out state))
        {
            return true;
        }

        state = MascotVisualState.Idle;
        return false;
    }

    private async Task<int> UsageAsync()
    {
        await _error.WriteLineAsync("""
                         Usage: harbor mascot <validate|list|render>
                           mascot validate <file.json>   validate a custom mascot pack
                           mascot list                   list packs in ~/.harbor/mascots
                           mascot render <id-or-json> [--states all] [--mode kitty|hybrid] [--style cel|balatro|mix|all] [--out <dir>]
                                                         render contact sheets and metrics (default out: ./mascot-render, mode: kitty, style: balatro; --style all for three sheets)
                         """).ConfigureAwait(false);
        return 2;
    }

    private sealed class PackResolution
    {
        public string PackId { get; init; } = string.Empty;
        public string PackName { get; init; } = string.Empty;
        public MascotCandidateId Candidate { get; init; }
        public MascotSdfModel? SdfModel { get; init; }
        public bool UseSdf { get; init; }
        public MascotPack? BakedPack { get; init; }
        public string? Error { get; init; }
    }

    private enum SheetItemKind : byte
    {
        State = 0,
        IdleMicro = 1,
        AnimBoop = 2,
        AnimCacheJackpot = 3,
        AnimDealWithIt = 4,
        AnimCompacting = 5,
        AnimSubagents = 6,
    }

    private readonly record struct SheetItem(
        string Label,
        SheetItemKind Kind,
        MascotVisualState State,
        int MicroScene,
        float Time,
        bool StateSample);

    private sealed class FrameSample
    {
        public FrameSample(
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

    private sealed class StyleMetrics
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

    private static class MascotSheetFont
    {
        private static readonly Dictionary<char, string> Glyphs = new()
        {
            // 5x7 glyphs, 7 rows of 5 bits concatenated to 35 characters.
            ['A'] = "01110100011000111111100011000110001",
            ['B'] = "11110100011000111110100011000111110",
            ['C'] = "01110100011000010000100001000101110",
            ['D'] = "11110100011000110001100011000111110",
            ['E'] = "11111100001000011110100001000011111",
            ['F'] = "11111100001000011110100001000010000",
            ['G'] = "01110100011000010111100011000101111",
            ['H'] = "10001100011000111111100011000110001",
            ['I'] = "01110001000010000100001000010001110",
            ['J'] = "00111000100001000010000101001001100",
            ['K'] = "10001100101010011000101001001010001",
            ['L'] = "10000100001000010000100001000011111",
            ['M'] = "10001110111010110101100011000110001",
            ['N'] = "10001110011010110011100011000110001",
            ['O'] = "01110100011000110001100011000101110",
            ['P'] = "11110100011000111110100001000010000",
            ['Q'] = "01110100011000110001101011001001101",
            ['R'] = "11110100011000111110101001001010001",
            ['S'] = "01111100001000001110000010000111110",
            ['T'] = "11111001000010000100001000010000100",
            ['U'] = "10001100011000110001100011000101110",
            ['V'] = "10001100011000110001100010101000100",
            ['W'] = "10001100011000110101101011101110001",
            ['X'] = "10001100010101000100010101000110001",
            ['Y'] = "10001100010101000100001000010000100",
            ['Z'] = "11111000010001000100010001000011111",
            ['0'] = "01110100011001110101110011000101110",
            ['1'] = "00100011000010000100001000010001110",
            ['2'] = "01110100010000100010001000100011111",
            ['3'] = "11110000010000101110000010000111110",
            ['4'] = "00010001100101010010111110001000010",
            ['5'] = "11111100001111000001000011000101110",
            ['6'] = "00110010001000011110100011000101110",
            ['7'] = "11111000010001000100010000100001000",
            ['8'] = "01110100011000101110100011000101110",
            ['9'] = "01110100011000101111000010001001100",
            [' '] = "00000000000000000000000000000000000",
            ['-'] = "00000000000000011111000000000000000",
            ['_'] = "00000000000000000000000000000011111",
            ['.'] = "00000000000000000000000001100011000",
            [':'] = "00000001000010000000001000010000000",
            ['/'] = "00001000100001000100010000100010000",
            ['%'] = "11001110010001000100010001001110011",
            ['!'] = "00100001000010000100001000000000100",
            ['?'] = "01110100010000100010001000000000100",
            ['+'] = "00000001000010011111001000010000000",
            ['('] = "00010001000100001000010000010000010",
            [')'] = "01000001000001000010000100010001000",
            ['#'] = "01010010101111101010111110101001010",
        };

        public static void Draw(uint[] pixels, int width, int height, int x, int y, string text, uint rgb, int scale)
        {
            if (string.IsNullOrEmpty(text) || scale <= 0)
            {
                return;
            }

            uint argb = 0xFF00_0000u | (rgb & 0x00FF_FFFFu);
            int cursor = x;
            for (int i = 0; i < text.Length; i++)
            {
                char c = char.ToUpperInvariant(text[i]);
                string glyph = Glyphs.GetValueOrDefault(c) ?? Glyphs["?"];

                for (int row = 0; row < 7; row++)
                {
                    for (int col = 0; col < 5; col++)
                    {
                        if (glyph[(row * 5) + col] != '1')
                        {
                            continue;
                        }

                        int px0 = cursor + (col * scale);
                        int py0 = y + (row * scale);
                        for (int sy = 0; sy < scale; sy++)
                        {
                            int py = py0 + sy;
                            if ((uint)py >= (uint)height)
                            {
                                continue;
                            }

                            int rowOffset = py * width;
                            for (int sx = 0; sx < scale; sx++)
                            {
                                int px = px0 + sx;
                                if ((uint)px < (uint)width)
                                {
                                    pixels[rowOffset + px] = argb;
                                }
                            }
                        }
                    }
                }

                cursor += 6 * scale;
            }
        }
    }
}

/// <summary>CAF handler for the <c>mascot</c> verb.</summary>
internal static class CafMascotCommands
{
    /// <summary>Validate, list, or render custom mascot packs.</summary>
    /// <param name="args">Positional tail (subcommand and arguments).</param>
    public static async Task<int> Mascot([Argument] params string[] args) =>
        await new MascotCommand(Console.Out, Console.Error).ExecuteAsync(args).ConfigureAwait(false);
}
