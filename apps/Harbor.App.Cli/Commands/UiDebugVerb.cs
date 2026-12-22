using System.IO;
using System.Text;
using ConsoleAppFramework;
using Harbor.App.Cli.Repl;
using Harbor.Application.Configuration;
using Harbor.Tui.CellForge.Mascot;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.UiDebug;

namespace Harbor.App.Cli.Commands;

/// <summary>Headless CellForge UI debug snapshot driver.</summary>
internal static class CafUiDebugCommands
{
    /// <summary>
    ///     Runs a declarative headless UI scenario and prints one JSONL snapshot
    ///     per rendered frame. The scenario file is JSON; see
    ///     <see cref="Harbor.Tui.CellForge.UiDebug.UiDebugScenario" /> for the shape.
    /// </summary>
    /// <param name="scenario">Path to a JSON scenario file.</param>
    /// <param name="output">Optional path to write JSONL snapshots; stdout when omitted.</param>
    /// <param name="present">Render the scenario live through the CellForge terminal backend instead of JSONL.</param>
    /// <param name="hold">Milliseconds to hold each presented frame.</param>
    /// <param name="linger">Milliseconds to keep the final presented frame on screen.</param>
    public static async Task<int> Run(
        [Argument] string scenario,
        string? output = null,
        bool present = false,
        int hold = 600,
        int linger = 8000)
    {
        if (string.IsNullOrWhiteSpace(scenario) || !File.Exists(scenario))
        {
            Console.Error.WriteLine("ui-debug: a scenario JSON file is required.");
            return 1;
        }

        var parsed = UiDebugScenarioParser.Parse(File.ReadAllText(scenario));
        if (parsed.IsFailure)
        {
            Console.Error.WriteLine("ui-debug: " + parsed.Error);
            return 1;
        }

        UiDebugScenario resolved = parsed.Value;
        if (string.IsNullOrWhiteSpace(resolved.Provider) || string.IsNullOrWhiteSpace(resolved.Model))
        {
            string provider = string.IsNullOrWhiteSpace(resolved.Provider)
                ? IdentityConfig.FallbackProvider
                : resolved.Provider;
            string model = resolved.Model;
            if (string.IsNullOrWhiteSpace(model))
            {
                model = ProviderPresets.Find(provider)?.DefaultModel
                    ?? IdentityConfig.FallbackModelRef.ModelId;
            }

            resolved = resolved with { Provider = provider, Model = model };
        }

        MascotPack? customPack = null;
        if (!string.IsNullOrWhiteSpace(resolved.MascotPackFile))
        {
            string packPath = resolved.MascotPackFile;
            if (!Path.IsPathRooted(packPath))
            {
                string? directory = Path.GetDirectoryName(Path.GetFullPath(scenario));
                if (!string.IsNullOrEmpty(directory))
                {
                    packPath = Path.Combine(directory, packPath);
                }
            }

            CSharpFunctionalExtensions.Result<MascotPackConfig> loadedPack = MascotPackLoader.LoadFile(packPath);
            if (loadedPack.IsFailure)
            {
                Console.Error.WriteLine("ui-debug: " + loadedPack.Error);
                return 1;
            }

            CSharpFunctionalExtensions.Result<MascotPack> baked = MascotPackAdapter.Bake(loadedPack.Value);
            if (baked.IsFailure)
            {
                Console.Error.WriteLine("ui-debug: " + baked.Error);
                return 1;
            }

            customPack = baked.Value;
        }
        else if (!string.IsNullOrWhiteSpace(resolved.MascotPack)
            && !string.Equals(resolved.MascotPack, MascotPack.BuiltInId, StringComparison.OrdinalIgnoreCase))
        {
            CSharpFunctionalExtensions.Result<MascotPackCatalog> catalog = MascotPackLoader.LoadDirectory();
            MascotPackConfig? match = null;
            if (catalog.IsFailure)
            {
                Console.Error.WriteLine("ui-debug: " + catalog.Error);
                return 1;
            }

            foreach (MascotPackConfig candidate in catalog.Value.Packs)
            {
                if (string.Equals(candidate.Id, resolved.MascotPack, StringComparison.OrdinalIgnoreCase))
                {
                    match = candidate;
                    break;
                }
            }

            if (match is not null)
            {
                CSharpFunctionalExtensions.Result<MascotPack> baked = MascotPackAdapter.Bake(match);
                if (baked.IsFailure)
                {
                    Console.Error.WriteLine("ui-debug: " + baked.Error);
                    return 1;
                }

                customPack = baked.Value;
            }
        }

        if (present)
        {
            return await Present(resolved, customPack, hold, linger).ConfigureAwait(false);
        }

        using var session = new UiDebugSession(resolved, customPack);
        var result = session.Run();
        if (result.IsFailure)
        {
            Console.Error.WriteLine("ui-debug: " + result.Error);
            return 1;
        }

        IReadOnlyList<UiDebugSnapshot> frames = result.Value;
        var builder = new StringBuilder();
        for (int i = 0; i < frames.Count; i++)
        {
            builder.Append(UiDebugSnapshotJson.Serialize(frames[i]));
            builder.Append('\n');
        }

        if (string.IsNullOrWhiteSpace(output))
        {
            Console.Out.Write(builder.ToString());
        }
        else
        {
            File.WriteAllText(output, builder.ToString());
        }

        return 0;
    }

    private static async Task<int> Present(UiDebugScenario scenario, MascotPack? customPack, int holdMs, int lingerMs)
    {
        int hold = Math.Clamp(holdMs, 0, 60_000);
        int linger = Math.Clamp(lingerMs, 0, 120_000);
        Stream output = Console.OpenStandardOutput();
        try
        {
            output.Write("\x1b[?1049h\x1b[?25l\x1b[2J\x1b[H"u8);
            output.Flush();
            using var session = new UiDebugSession(scenario, customPack, new StdoutBackend());
            foreach (UiDebugStep step in scenario.StepList)
            {
                var applied = session.Apply(step);
                if (applied.IsFailure)
                {
                    Console.Error.WriteLine("ui-debug: " + applied.Error);
                    return 1;
                }

                if (string.Equals(step.Op.Trim(), "frame", StringComparison.OrdinalIgnoreCase) && hold > 0)
                {
                    await Task.Delay(hold).ConfigureAwait(false);
                }
            }

            if (linger > 0)
            {
                await Task.Delay(linger).ConfigureAwait(false);
            }

            return 0;
        }
        finally
        {
            output.Write("\x1b[?25h\x1b[?1049l"u8);
            output.Flush();
        }
    }
}
