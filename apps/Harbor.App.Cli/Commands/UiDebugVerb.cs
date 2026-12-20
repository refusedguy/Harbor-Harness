using System.IO;
using System.Text;
using ConsoleAppFramework;
using Harbor.Application.Configuration;
using Harbor.Tui.CellForge.UiDebug;

namespace Harbor.App.Cli.Commands;

/// <summary>Headless CellForge UI debug snapshot driver.</summary>
internal static class CafUiDebugCommands
{
    /// <summary>
    ///     Runs a declarative headless UI scenario and prints one JSONL snapshot
    ///     per rendered frame. The scenario file is JSON; see
    ///     <see cref="Harbor.Tui.CellForge.UiDebug.UiDebugScenario" /> and
    ///     <c>docs/UI_DEBUG.md</c> for the shape.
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

        using var session = new UiDebugSession(resolved);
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
