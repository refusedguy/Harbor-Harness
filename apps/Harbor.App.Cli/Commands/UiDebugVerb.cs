using System.IO;
using System.Text;
using ConsoleAppFramework;
using Harbor.App.Cli.Repl;
using Harbor.Application.Configuration;
using Harbor.Tui.CellForge.Mascot;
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
    public static int Run([Argument] string scenario, string? output = null)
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

            if (loadedPack.IsSuccess)
            {
                CSharpFunctionalExtensions.Result<MascotPack> baked = MascotPackAdapter.Bake(loadedPack.Value);
                if (baked.IsFailure)
                {
                    Console.Error.WriteLine("ui-debug: " + baked.Error);
                    return 1;
                }

                if (baked.IsSuccess)
                {
                    customPack = baked.Value;
                }
            }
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
}
