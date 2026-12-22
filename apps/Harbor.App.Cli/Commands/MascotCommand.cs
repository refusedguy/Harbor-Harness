using ConsoleAppFramework;
using Harbor.App.Cli.Repl;
using Harbor.Application.Configuration;
using Harbor.Tui.CellForge.Mascot;
using Harbor.Tui.CellForge.Widgets;

namespace Harbor.App.Cli.Commands;

/// <summary>
///     <c>harbor mascot validate &lt;file&gt; | list</c> — validate custom mascot
///     pack JSON (schema, bounds, SDF primitives, pixel palette) and bake it
///     through the presentation adapter so limit errors surface before a
///     session starts.
/// </summary>
public sealed class MascotCommand
{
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

    private async Task<int> UsageAsync()
    {
        await _error.WriteLineAsync("""
                         Usage: harbor mascot <validate|list>
                           mascot validate <file.json>   validate a custom mascot pack
                           mascot list                   list packs in ~/.harbor/mascots
                         """).ConfigureAwait(false);
        return 2;
    }
}

/// <summary>CAF handler for the <c>mascot</c> verb.</summary>
internal static class CafMascotCommands
{
    /// <summary>Validate or list custom mascot packs.</summary>
    /// <param name="args">Positional tail (subcommand and file path).</param>
    public static async Task<int> Mascot([Argument] params string[] args) =>
        await new MascotCommand(Console.Out, Console.Error).ExecuteAsync(args).ConfigureAwait(false);
}
