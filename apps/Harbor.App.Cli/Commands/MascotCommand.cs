using System.Diagnostics;
using System.Globalization;
using System.Text;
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
        string styleArg = "mix";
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

        MascotPackResolution resolved = MascotPackResolution.Resolve(target);
        if (resolved.Error is not null)
        {
            await _error.WriteLineAsync("mascot: " + resolved.Error).ConfigureAwait(false);
            return 1;
        }

        string safeId = SanitizeFileName(resolved.PackId);
        var results = new List<MascotStyleMetrics>();
        bool failed = false;
        foreach (MascotArtStyle artStyle in styles)
        {
            Stopwatch stopwatch = Stopwatch.StartNew();
            MascotSheetRenderer.Render(
                resolved,
                artStyle,
                mode,
                selectedStates,
                out uint[] sheet,
                out MascotStyleMetrics metrics);
            stopwatch.Stop();
            metrics.RenderMs = stopwatch.Elapsed.TotalMilliseconds;
            metrics.Style = MascotArtStyles.Name(artStyle);
            metrics.Mode = mode;
            metrics.Pack = resolved.PackId;
            metrics.PackName = resolved.PackName;
            metrics.ThumbWidth = MascotSheetRenderer.ThumbWidth;
            metrics.ThumbHeight = MascotSheetRenderer.ThumbHeight;
            metrics.GridCols = MascotSheetRenderer.HybridCols;
            metrics.GridRows = MascotSheetRenderer.HybridRows;
            metrics.BackgroundRgb = MascotSheetMetrics.FormatRgb(MascotSheetRenderer.TargetBackgroundRgb);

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
            await MascotSheetMetrics.WriteJsonAsync(metricsPath, results).ConfigureAwait(false);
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

    private static int SumFringe(List<MascotStyleMetrics> results)
    {
        int total = 0;
        for (int i = 0; i < results.Count; i++)
        {
            total += results[i].AlphaFringe;
        }

        return total;
    }

    private static bool AllBackgroundOk(List<MascotStyleMetrics> results)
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
            "  defaults: --states all, --mode kitty, --style mix (single sheet), --out ./mascot-render\n" +
            "  --style all renders cel, balatro and mix sheets into one combined metrics file");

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
                                                         render contact sheets and metrics (default out: ./mascot-render, mode: kitty, style: mix; --style all for three sheets)
                         """).ConfigureAwait(false);
        return 2;
    }
}
