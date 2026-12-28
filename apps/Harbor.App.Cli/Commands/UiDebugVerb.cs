using System.Globalization;
using System.IO;
using System.Text;
using ConsoleAppFramework;
using Harbor.App.Cli.Repl;
using Harbor.Tui.CellForge.Host;
using Harbor.Application.Configuration;
using Harbor.Tui.CellForge.Mascot;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.UiDebug;

namespace Harbor.App.Cli.Commands;

/// <summary>Headless CellForge UI debug snapshot driver and gallery runner.</summary>
internal static class CafUiDebugCommands
{
    private const string DefaultOutputDirectory = "harbor-ui-debug";

    /// <summary>
    ///     Runs one declarative headless UI scenario JSON file and writes one JSONL
    ///     snapshot per rendered frame. Kept as the programmatic/legacy entry point;
    ///     <see cref="Cli" /> adds the built-in scenario gallery, PNG/contact sheets,
    ///     manifest/index and validation.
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
        int linger = 8000) =>
        await RunFileAsync(scenario, output, present, hold, linger).ConfigureAwait(false);

    /// <summary>
    ///     CLI entry for <c>harbor ui-debug</c> (alias <c>harbor ui</c>, and
    ///     <c>harbor ui debug</c> is accepted for backwards habit). With no scenario
    ///     arguments it prints usage and the gallery catalog summary.
    ///     Use <c>--list</c> for all scenarios, <c>--all --out DIR</c> to render the
    ///     full matrix into deterministic screenshots/contact sheets/index.html/
    ///     manifest.json, <c>--scenario ID|GLOB[,..]</c> or <c>--group GROUP</c> to
    ///     render a subset, and <c>--validate</c> to execute the matrix without
    ///     writing artifacts. A JSON scenario file path still works as before
    ///     (<c>--output FILE</c> JSONL, <c>--present</c> live, plus <c>--out DIR</c>
    ///     for the artifact bundle).
    /// </summary>
    /// <param name="args">Scenario id/glob, group, JSON scenario path, and flags.</param>
    public static async Task<int> Cli([Argument] params string[] args)
    {
        if (args.Length > 0 && string.Equals(args[0], "debug", StringComparison.OrdinalIgnoreCase))
        {
            args = args.Skip(1).ToArray();
        }

        if (args.Length == 0 || args.Any(static a => a is "-h" or "--help"))
        {
            PrintUsage();
            return 0;
        }

        var scenarioSelectors = new List<string>();
        var groupSelectors = new List<string>();
        var positional = new List<string>();
        string? filePath = null;
        string? outputFile = null;
        string? outDir = null;
        string format = "all";
        bool listOnly = false;
        bool validateOnly = false;
        bool all = false;
        bool present = false;
        int hold = 600;
        int linger = 8000;

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (string.Equals(arg, "--list", StringComparison.Ordinal))
            {
                listOnly = true;
                continue;
            }

            if (string.Equals(arg, "--validate", StringComparison.Ordinal))
            {
                validateOnly = true;
                continue;
            }

            if (string.Equals(arg, "--all", StringComparison.Ordinal))
            {
                all = true;
                continue;
            }

            if (string.Equals(arg, "--present", StringComparison.Ordinal))
            {
                present = true;
                continue;
            }

            OptionValue scenarioOption = TakeValue(args, ref i, arg, "--scenario");
            if (scenarioOption.Matched)
            {
                if (!string.IsNullOrWhiteSpace(scenarioOption.Value))
                {
                    scenarioSelectors.AddRange(scenarioOption.Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
                }

                continue;
            }

            OptionValue groupOption = TakeValue(args, ref i, arg, "--group");
            if (groupOption.Matched)
            {
                if (!string.IsNullOrWhiteSpace(groupOption.Value))
                {
                    groupSelectors.AddRange(groupOption.Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
                }

                continue;
            }

            OptionValue outOption = TakeValue(args, ref i, arg, "--out");
            if (outOption.Matched)
            {
                outDir = outOption.Value;
                continue;
            }

            OptionValue outputOption = TakeValue(args, ref i, arg, "--output");
            if (outputOption.Matched)
            {
                outputFile = outputOption.Value;
                continue;
            }

            OptionValue formatOption = TakeValue(args, ref i, arg, "--format");
            if (formatOption.Matched)
            {
                format = (formatOption.Value ?? "all").Trim().ToLowerInvariant();
                if (format is not ("all" or "jsonl" or "text" or "ansi" or "png" or "html"))
                {
                    Console.Error.WriteLine("ui-debug: --format must be all, jsonl, text, ansi, png or html.");
                    return 1;
                }

                continue;
            }

            OptionValue holdOption = TakeValue(args, ref i, arg, "--hold");
            if (holdOption.Matched)
            {
                if (!int.TryParse(holdOption.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out hold))
                {
                    Console.Error.WriteLine("ui-debug: --hold needs an integer.");
                    return 1;
                }

                continue;
            }

            OptionValue lingerOption = TakeValue(args, ref i, arg, "--linger");
            if (lingerOption.Matched)
            {
                if (!int.TryParse(lingerOption.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out linger))
                {
                    Console.Error.WriteLine("ui-debug: --linger needs an integer.");
                    return 1;
                }

                continue;
            }

            if (arg.StartsWith('-'))
            {
                Console.Error.WriteLine("ui-debug: unknown option '" + arg + "'.");
                PrintUsage();
                return 1;
            }

            positional.Add(arg);
        }

        foreach (string token in positional)
        {
            if (File.Exists(token) || token.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            {
                filePath = token;
            }
            else if (UiDebugGallery.All.Any(s => string.Equals(s.Id, token, StringComparison.OrdinalIgnoreCase) || WildcardMatch(s.Id, token)))
            {
                scenarioSelectors.Add(token);
            }
            else if (UiDebugGallery.All.Any(s => string.Equals(s.Group, token, StringComparison.OrdinalIgnoreCase)))
            {
                groupSelectors.Add(token);
            }
            else
            {
                scenarioSelectors.Add(token);
            }
        }

        IReadOnlyList<UiDebugGalleryScenario> allScenarios = UiDebugGallery.All;
        IReadOnlyList<UiDebugGalleryScenario> selected = Select(allScenarios, scenarioSelectors, groupSelectors, all || (scenarioSelectors.Count == 0 && groupSelectors.Count == 0));

        if (listOnly)
        {
            PrintCatalog(allScenarios, selected, scenarioSelectors.Count > 0 || groupSelectors.Count > 0);
            return 0;
        }

        if (filePath is not null)
        {
            (LoadedScenario? loadedFile, string? error) = LoadScenario(filePath);
            if (loadedFile is null)
            {
                Console.Error.WriteLine("ui-debug: " + error);
                return 1;
            }

            UiDebugScenario fileScenario = loadedFile.Scenario;
            MascotPack? customPack = loadedFile.Pack;

            if (present && string.IsNullOrWhiteSpace(outDir) && string.IsNullOrWhiteSpace(outputFile))
            {
                return await Present(fileScenario, customPack, hold, linger).ConfigureAwait(false);
            }

            if (validateOnly || !string.IsNullOrWhiteSpace(outDir))
            {
                string id = Slug(string.IsNullOrWhiteSpace(fileScenario.Name) ? Path.GetFileNameWithoutExtension(filePath) : fileScenario.Name);
                if (id.Length == 0)
                {
                    id = "scenario";
                }

                UiDebugScenario renderable = fileScenario with { Name = id, Grid = true, CellGrid = true };
                if (string.IsNullOrEmpty(renderable.Provider) || string.IsNullOrEmpty(renderable.Model))
                {
                    string provider = string.IsNullOrWhiteSpace(renderable.Provider) ? IdentityConfig.FallbackProvider : renderable.Provider;
                    string model = string.IsNullOrWhiteSpace(renderable.Model)
                        ? ProviderPresets.Find(provider)?.DefaultModel ?? IdentityConfig.FallbackModelRef.ModelId
                        : renderable.Model;
                    renderable = renderable with { Provider = provider, Model = model };
                }

                var entry = new UiDebugGalleryScenario(
                    id,
                    "custom",
                    string.IsNullOrWhiteSpace(fileScenario.Name) ? id : fileScenario.Name,
                    "Scenario file " + Path.GetFileName(filePath),
                    ["source:file"],
                    renderable);
                if (validateOnly)
                {
                    Console.Out.WriteLine($"validate: {id} (scenario file)");
                    return await RenderCore([entry], customPack, true, null).ConfigureAwait(false);
                }

                string targetDir = string.IsNullOrWhiteSpace(outDir) ? DefaultOutputDirectory : outDir!;
                return await RenderCore([entry], customPack, false, targetDir).ConfigureAwait(false);
            }

            return await RunFileAsync(filePath, outputFile, present, hold, linger).ConfigureAwait(false);
        }

        if (selected.Count == 0)
        {
            Console.Error.WriteLine("ui-debug: select scenarios with --all, --scenario <id|glob>, --group <name>, or pass a scenario JSON file.");
            PrintUsage();
            return 1;
        }

        if (present && string.IsNullOrWhiteSpace(outDir) && string.IsNullOrWhiteSpace(outputFile))
        {
            foreach (UiDebugGalleryScenario entry in selected)
            {
                int rc = await Present(entry.Scenario, null, hold, linger).ConfigureAwait(false);
                if (rc != 0)
                {
                    return rc;
                }
            }

            return 0;
        }

        if (validateOnly || all)
        {
            IReadOnlyList<string> catalogErrors = UiDebugGallery.Validate(allScenarios);
            if (catalogErrors.Count > 0)
            {
                Console.Error.WriteLine("ui-debug: gallery matrix validation failed:");
                foreach (string catalogError in catalogErrors)
                {
                    Console.Error.WriteLine("  - " + catalogError);
                }

                return 1;
            }
        }

        string outputDirectory = validateOnly
            ? string.Empty
            : string.IsNullOrWhiteSpace(outDir)
                ? DefaultOutputDirectory
                : outDir!;
        return await RenderCore(selected, null, validateOnly, validateOnly ? null : outputDirectory).ConfigureAwait(false);
    }

    private static async Task<int> RunFileAsync(
        string scenario,
        string? output,
        bool present,
        int hold,
        int linger)
    {
        if (string.IsNullOrWhiteSpace(scenario) || !File.Exists(scenario))
        {
            Console.Error.WriteLine("ui-debug: a scenario JSON file is required.");
            return 1;
        }

        (LoadedScenario? loadedScenario, string? error) = LoadScenario(scenario);
        if (loadedScenario is null)
        {
            Console.Error.WriteLine("ui-debug: " + error);
            return 1;
        }

        UiDebugScenario resolved = loadedScenario.Scenario;
        MascotPack? customPack = loadedScenario.Pack;

        if (present)
        {
            return await Present(resolved, customPack, hold, linger).ConfigureAwait(false);
        }

        using var session = new UiDebugSession(resolved, customPack);
        CSharpFunctionalExtensions.Result<IReadOnlyList<UiDebugSnapshot>> result = session.Run();
        IReadOnlyList<UiDebugSnapshot> frames;
        if (result.IsSuccess)
        {
            frames = result.Value;
        }
        else
        {
            Console.Error.WriteLine("ui-debug: " + result.Error);
            return 1;
        }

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

    private sealed record LoadedScenario(UiDebugScenario Scenario, MascotPack? Pack);

    private static (LoadedScenario? Loaded, string? Error) LoadScenario(string scenarioPath)
    {
        if (string.IsNullOrWhiteSpace(scenarioPath) || !File.Exists(scenarioPath))
        {
            return (null, "a scenario JSON file is required.");
        }

        CSharpFunctionalExtensions.Result<UiDebugScenario> parsed =
            UiDebugScenarioParser.Parse(File.ReadAllText(scenarioPath));
        if (parsed.IsFailure)
        {
            return (null, parsed.Error);
        }

        UiDebugScenario value = parsed.Value;
        if (string.IsNullOrWhiteSpace(value.Provider) || string.IsNullOrWhiteSpace(value.Model))
        {
            string provider = string.IsNullOrWhiteSpace(value.Provider)
                ? IdentityConfig.FallbackProvider
                : value.Provider;
            string model = value.Model;
            if (string.IsNullOrWhiteSpace(model))
            {
                model = ProviderPresets.Find(provider)?.DefaultModel
                    ?? IdentityConfig.FallbackModelRef.ModelId;
            }

            value = value with { Provider = provider, Model = model };
        }

        MascotPack? pack = null;
        if (!string.IsNullOrWhiteSpace(value.MascotPackFile))
        {
            string packPath = value.MascotPackFile;
            if (!Path.IsPathRooted(packPath))
            {
                string? directory = Path.GetDirectoryName(Path.GetFullPath(scenarioPath));
                if (!string.IsNullOrEmpty(directory))
                {
                    packPath = Path.Combine(directory, packPath);
                }
            }

            CSharpFunctionalExtensions.Result<MascotPackConfig> loadedPack = MascotPackLoader.LoadFile(packPath);
            if (loadedPack.IsFailure)
            {
                return (null, loadedPack.Error);
            }

            CSharpFunctionalExtensions.Result<MascotPack> baked = MascotPackAdapter.Bake(loadedPack.Value);
            if (baked.IsFailure)
            {
                return (null, baked.Error);
            }

            pack = baked.Value;
        }
        else if (!string.IsNullOrWhiteSpace(value.MascotPack)
            && !string.Equals(value.MascotPack, MascotPack.BuiltInId, StringComparison.OrdinalIgnoreCase))
        {
            CSharpFunctionalExtensions.Result<MascotPackCatalog> catalog = MascotPackLoader.LoadDirectory();
            if (catalog.IsFailure)
            {
                return (null, catalog.Error);
            }

            MascotPackConfig? match = null;
            foreach (MascotPackConfig candidate in catalog.Value.Packs)
            {
                if (string.Equals(candidate.Id, value.MascotPack, StringComparison.OrdinalIgnoreCase))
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
                    return (null, baked.Error);
                }

                pack = baked.Value;
            }
        }

        return (new LoadedScenario(value, pack), null);
    }

    private static Task<int> RenderCore(
        IReadOnlyList<UiDebugGalleryScenario> scenarios,
        MascotPack? customPack,
        bool validateOnly,
        string? outputDirectory)
    {
        var rendered = new List<UiDebugRenderedScenario>(scenarios.Count);
        var errors = new List<string>();
        int totalFrames = 0;
        foreach (UiDebugGalleryScenario entry in scenarios)
        {
            UiDebugScenario scenario = entry.Scenario;
            using var session = new UiDebugSession(scenario, customPack);
            CSharpFunctionalExtensions.Result<IReadOnlyList<UiDebugSnapshot>> result = session.Run();
            IReadOnlyList<UiDebugSnapshot> frames;
            if (result.IsSuccess)
            {
                frames = result.Value;
            }
            else
            {
                errors.Add(entry.Id + ": " + result.Error);
                continue;
            }

            if (frames.Count == 0)
            {
                errors.Add(entry.Id + ": rendered no frames");
                continue;
            }

            totalFrames += frames.Count;
            rendered.Add(new UiDebugRenderedScenario(entry, frames));
        }

        if (rendered.Count != scenarios.Count)
        {
            errors.Add($"rendered {rendered.Count} of {scenarios.Count} selected scenarios");
        }

        if (!validateOnly && outputDirectory is not null)
        {
            UiDebugGalleryOutput.Write(outputDirectory, rendered, errors);
        }

        if (validateOnly)
        {
            Console.Out.WriteLine($"validate: {rendered.Count}/{scenarios.Count} scenarios, {totalFrames} frames, errors={errors.Count}");
            foreach (string error in errors)
            {
                Console.Error.WriteLine("  - " + error);
            }
        }
        else if (outputDirectory is not null)
        {
            Console.Out.WriteLine($"gallery: {rendered.Count} scenarios, {totalFrames} frames -> {Path.GetFullPath(outputDirectory)}");
            Console.Out.WriteLine($"manifest: {Path.Combine(Path.GetFullPath(outputDirectory), "manifest.json")}");
            Console.Out.WriteLine($"index: {Path.Combine(Path.GetFullPath(outputDirectory), "index.html")}");
            Console.Out.WriteLine($"contact-sheets: {Path.Combine(Path.GetFullPath(outputDirectory), "contact-sheets")}");
            foreach (string error in errors)
            {
                Console.Error.WriteLine("  - " + error);
            }
        }

        return Task.FromResult(errors.Count == 0 ? 0 : 1);
    }

    private static void PrintCatalog(
        IReadOnlyList<UiDebugGalleryScenario> all,
        IReadOnlyList<UiDebugGalleryScenario> selected,
        bool filtered)
    {
        Console.Out.WriteLine($"harbor ui-debug gallery: {all.Count} scenarios in {all.Select(static s => s.Group).Distinct(StringComparer.Ordinal).Count()} groups");
        Console.Out.WriteLine("matrix: " + string.Join(", ", all.SelectMany(static s => s.Tags)
            .Select(static t => t.Split(':', 2))
            .Where(static parts => parts.Length == 2 && (parts[0] is "theme" or "size" or "shell" or "panel" or "settings" or "welcome-scene" or "welcome-backdrop" or "welcome-effects" or "mascot-candidate" or "mascot-state" or "palette" or "overlay" or "panels-placement"))
            .GroupBy(static parts => parts[0], StringComparer.Ordinal)
            .OrderBy(static g => g.Key, StringComparer.Ordinal)
            .Select(static g => g.Key + "=" + g.Select(static p => p[1]).Distinct(StringComparer.OrdinalIgnoreCase).Count().ToString(CultureInfo.InvariantCulture))));
        IReadOnlyList<string> catalogErrors = UiDebugGallery.Validate(all);
        Console.Out.WriteLine(catalogErrors.Count == 0 ? "validation: ok" : "validation: " + catalogErrors.Count + " error(s)");
        foreach (string error in catalogErrors)
        {
            Console.Out.WriteLine("  ! " + error);
        }

        IEnumerable<UiDebugGalleryScenario> entries = filtered ? selected : all;
        foreach (IGrouping<string, UiDebugGalleryScenario> group in entries.GroupBy(static s => s.Group))
        {
            Console.Out.WriteLine();
            Console.Out.WriteLine($"[{group.Key}] {group.Count()} scenario(s)");
            foreach (UiDebugGalleryScenario entry in group)
            {
                UiDebugScenario scenario = entry.Scenario;
                int frames = scenario.StepList.Count(static step => string.Equals(step.Op, "frame", StringComparison.OrdinalIgnoreCase));
                Console.Out.WriteLine($"  {entry.Id}  {scenario.Cols}x{scenario.Rows}  frames={frames}  {entry.Title}");
                Console.Out.WriteLine("    " + entry.Description);
            }
        }
    }

    private static void PrintUsage()
    {
        Console.Out.WriteLine("""
            harbor ui-debug — headless CellForge UI debug/gallery driver

            Usage:
              harbor ui-debug --list [--group NAME]
              harbor ui-debug --all --out DIR
              harbor ui-debug --scenario ID|GLOB[,..] [--out DIR]
              harbor ui-debug --group NAME[,..] [--out DIR]
              harbor ui-debug --validate [--all|--scenario ID|--group NAME]
              harbor ui-debug --scenario ID|GLOB[,..] [--present] [--hold MS] [--linger MS]
              harbor ui-debug --all --present [--hold MS] [--linger MS]
              harbor ui-debug <scenario.json> [--output FILE] [--present] [--hold MS] [--linger MS]
              harbor ui --all --out DIR          # alias
              harbor ui debug --all --out DIR    # accepted historical spelling

            Built-in scenarios render every screen/state/panel/modal/settings category/
            backdrop/mascot/theme/size/shell/panel layout/tab/error/loading/reduced-motion
            and interaction flow without an LLM. Artifacts written under DIR:
              manifest.json                 machine-readable index with coverage + fingerprints
              index.html                    browsable gallery with screenshots and contact sheets
              frames/<id>.jsonl             one UI debug snapshot per rendered frame
              frames/<id>.txt|.ansi         plain and ANSI frame dumps
              screenshots/<id>-fNN.png      deterministic PNG per frame
              contact-sheets/<group>-NN.png deterministic contact sheets
            """);
    }

    private static IReadOnlyList<UiDebugGalleryScenario> Select(
        IReadOnlyList<UiDebugGalleryScenario> all,
        IReadOnlyList<string> scenarioSelectors,
        IReadOnlyList<string> groupSelectors,
        bool selectAll)
    {
        if (selectAll || (scenarioSelectors.Count == 0 && groupSelectors.Count == 0))
        {
            return all;
        }

        var selected = new List<UiDebugGalleryScenario>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (UiDebugGalleryScenario entry in all)
        {
            bool groupMatch = groupSelectors.Count == 0;
            foreach (string group in groupSelectors)
            {
                if (string.Equals(group, "all", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(entry.Group, group, StringComparison.OrdinalIgnoreCase))
                {
                    groupMatch = true;
                    break;
                }
            }

            if (!groupMatch)
            {
                continue;
            }

            if (scenarioSelectors.Count == 0)
            {
                if (seen.Add(entry.Id))
                {
                    selected.Add(entry);
                }

                continue;
            }

            foreach (string selector in scenarioSelectors)
            {
                if (string.Equals(selector, "all", StringComparison.OrdinalIgnoreCase)
                    || WildcardMatch(entry.Id, selector))
                {
                    if (seen.Add(entry.Id))
                    {
                        selected.Add(entry);
                    }

                    break;
                }
            }
        }

        return selected;
    }

    private static bool WildcardMatch(string text, string pattern)
    {
        if (pattern.Length == 0)
        {
            return false;
        }

        if (!pattern.Contains('*', StringComparison.Ordinal))
        {
            return string.Equals(text, pattern, StringComparison.OrdinalIgnoreCase);
        }

        int t = 0;
        int p = 0;
        int star = -1;
        int mark = 0;
        while (t < text.Length)
        {
            if (p < pattern.Length && char.ToLowerInvariant(pattern[p]) == char.ToLowerInvariant(text[t]))
            {
                t++;
                p++;
            }
            else if (p < pattern.Length && pattern[p] == '*')
            {
                star = p++;
                mark = t;
            }
            else if (star != -1)
            {
                p = star + 1;
                t = ++mark;
            }
            else
            {
                return false;
            }
        }

        while (p < pattern.Length && pattern[p] == '*')
        {
            p++;
        }

        return p == pattern.Length;
    }

    private readonly record struct OptionValue(bool Matched, string? Value);

    private static OptionValue TakeValue(string[] args, ref int index, string arg, string name)
    {
        if (string.Equals(arg, name, StringComparison.Ordinal))
        {
            if (index + 1 >= args.Length)
            {
                index = args.Length;
                return new OptionValue(true, null);
            }

            return new OptionValue(true, args[++index]);
        }

        string optionPrefix = name + "=";
        if (arg.StartsWith(optionPrefix, StringComparison.Ordinal))
        {
            return new OptionValue(true, arg[optionPrefix.Length..]);
        }

        return new OptionValue(false, null);
    }

    private static string Slug(string value)
    {
        var builder = new StringBuilder(value.Length);
        bool previousDash = false;
        foreach (char raw in value.Trim().ToLowerInvariant())
        {
            bool valid = raw is >= 'a' and <= 'z' or >= '0' and <= '9';
            if (valid)
            {
                builder.Append(raw);
                previousDash = false;
            }
            else if (!previousDash && builder.Length > 0)
            {
                builder.Append('-');
                previousDash = true;
            }
        }

        return builder.ToString().Trim('-');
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

                if (string.Equals(step.Op.Trim(), "frame", StringComparison.OrdinalIgnoreCase))
                {
                    int frameHold = step.Ms is > 0 ? Math.Clamp(step.Ms.Value, 0, 60_000) : hold;
                    if (frameHold > 0)
                    {
                        await Task.Delay(frameHold).ConfigureAwait(false);
                    }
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
