using System.Reflection;
using CSharpFunctionalExtensions;
using Microsoft.Extensions.Logging;

namespace Harbor.Application.Configuration;

/// <summary>
///     Projects <c>providers/*.json</c> onto <see cref="ProviderPresets.Preset" /> (#580).
/// </summary>
/// <remarks>
///     <para>
///         <see cref="ProviderPresets" /> used to be a hand-written table that every
///         <c>providers/*.json</c> had to be mirrored into, and a test enforced the
///         mirroring — which turned the documented "drop a <c>.json</c>, no code" path
///         (docs/EXAMPLES.md §9) into a red build. Both halves are gone: the presets
///         <i>are</i> the JSON files, read through the very same directory walk that
///         registers the providers (<see cref="FindProvidersDirectories" /> is shared
///         with the discovery path, so the two can never drift apart again).
///     </para>
///     <para>
///         Field mapping (one declaration per concept):
///         <list type="bullet">
///             <item><description><c>id</c> → <c>Id</c> (required; a config without one is not a provider).</description></item>
///             <item><description><c>displayName</c> → <c>DisplayName</c> (falls back to the id).</description></item>
///             <item><description><c>description</c> → <c>Description</c> (falls back to the display name).</description></item>
///             <item><description><c>defaultModel</c> → <c>DefaultModel</c>.</description></item>
///             <item><description><c>authType</c> → <c>RequiresApiKey</c> (<c>"none"</c> means no key).</description></item>
///             <item><description><c>authEnvVar</c> → <c>EnvVarName</c> (the one reason <c>kilocode</c> → <c>KILO_API_KEY</c> works).</description></item>
///             <item><description><c>setupHint</c> → <c>SetupHint</c>.</description></item>
///             <item><description><c>keyPageUrl</c> → <c>KeyPageUrl</c> (optional provider key page).</description></item>
///             <item><description><c>priority</c> → onboarding order (lower first; unset sorts after every declared one).</description></item>
///             <item><description><c>icon</c> → the picker glyph (#560; defaults to <see cref="ProviderPresets.DefaultIcon" /> when absent).</description></item>
///         </list>
///     </para>
///     <para>
///         Reading is reflection-free (<see cref="JsonDocument" />) so the catalog stays
///         NativeAOT-safe, and an unreadable directory or a malformed file is skipped
///         rather than thrown — one broken user config must not take the whole picker
///         down. A config that omits <c>defaultModel</c> still shows up: the wizard list
///         stays complete and the missing default surfaces where it is used.
///     </para>
/// </remarks>
public static class ProviderPresetCatalog
{
    /// <summary>
    ///     Onboarding priority for a config that declares none — bundled providers (which
    ///     all declare one) therefore always precede user-added ones.
    /// </summary>
    private const int DefaultPriority = 1000;

    /// <summary>How far up from the executable to look for a sibling <c>providers/</c> directory.</summary>
    private const int MaxAncestorDepth = 8;

    /// <summary>Manifest-resource name shape of the bundled configs (see Directory.Build.targets).</summary>
    private const string ResourceMarker = "providers.";

    /// <summary>A projected preset plus its sort key.</summary>
    private readonly record struct Projected(ProviderPresets.Preset Preset, int Priority);

    /// <summary>
    ///     Enumerate every candidate providers directory in precedence order: user config
    ///     (<c>~/.harbor/providers/</c>) first, then the directory next to the running
    ///     executable, then up to <see cref="MaxAncestorDepth" /> ancestors of it (the
    ///     typical dev-clone layout). User config wins on id collisions so E2E tests and
    ///     power users can override a bundled provider with their own JSON.
    /// </summary>
    /// <remarks>
    ///     Shared with the provider <i>registration</i> path
    ///     (<c>JsonProviderDiscovery</c> in Harbor.Hosting) — one walk, one precedence order.
    /// </remarks>
    public static IEnumerable<string> FindProvidersDirectories()
    {
        // 1. User config — always checked first so user overrides win.
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        yield return Path.Combine(home, ".harbor", "providers");

        // 2. providers/ next to the running executable (single-file publish, etc.).
        string exeDir = AppContext.BaseDirectory;
        yield return Path.Combine(exeDir, "providers");

        // 3. Walk up from exeDir looking for a sibling providers/ directory
        //    (the typical dev-clone layout: repo root has providers/ next to apps/).
        string? current = exeDir;
        for (int i = 0; i < MaxAncestorDepth && current is not null; i++)
        {
            yield return Path.Combine(current, "providers");
            current = Path.GetDirectoryName(current);
        }

        // 4. A single-file bundle with IncludeAllContentForSelfExtract runs from
        //    an extraction directory under the user profile, so AppContext.BaseDirectory
        //    is not the executable's directory. Also look beside Environment.ProcessPath
        //    (where the user extracts the shipped binary + providers/ sibling).
        string? processDir = Path.GetDirectoryName(Environment.ProcessPath);
        if (processDir is { Length: > 0 }
            && !string.Equals(
                Path.TrimEndingDirectorySeparator(processDir),
                Path.TrimEndingDirectorySeparator(exeDir),
                StringComparison.Ordinal))
        {
            yield return Path.Combine(processDir, "providers");
            string? processCurrent = processDir;
            for (int i = 0; i < MaxAncestorDepth && processCurrent is not null; i++)
            {
                yield return Path.Combine(processCurrent, "providers");
                processCurrent = Path.GetDirectoryName(processCurrent);
            }
        }
    }

    /// <summary>
    ///     Project raw <c>providers/*.json</c> payloads into presets, in onboarding order.
    ///     Pure: no I/O, no ambient state — the single place where a JSON field becomes a
    ///     preset field, and what the tests pin the mapping through.
    /// </summary>
    /// <param name="configs">The JSON text of every candidate config, most-preferred first.</param>
    /// <returns>The projected presets; the first occurrence of an id wins, ordered by <c>priority</c> then id.</returns>
    public static IReadOnlyList<ProviderPresets.Preset> FromJson(IEnumerable<string> configs) =>
        FromJson(configs, null);

    /// <summary>
    ///     The logged overload used by <see cref="Load" />. The index is the
    ///     config's position in precedence order, which is the only identity a
    ///     raw JSON string has at this point.
    /// </summary>
    private static IReadOnlyList<ProviderPresets.Preset> FromJson(IEnumerable<string> configs, ILogger? logger)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var projected = new List<Projected>();

        int index = 0;
        foreach (string json in configs)
        {
            Maybe<Projected> entry = Parse(json, logger, index++);
            if (entry.HasNoValue || !seen.Add(entry.Value.Preset.Id)) continue;
            projected.Add(entry.Value);
        }

        projected.Sort(static (a, b) =>
        {
            int byPriority = a.Priority.CompareTo(b.Priority);
            return byPriority != 0 ? byPriority : string.CompareOrdinal(a.Preset.Id, b.Preset.Id);
        });

        var presets = new List<ProviderPresets.Preset>(projected.Count);
        for (int i = 0; i < projected.Count; i++) presets.Add(projected[i].Preset);
        return presets;
    }

    /// <summary>
    ///     Load the preset catalog the way the app does: the bundled <c>providers/*.json</c>
    ///     (embedded resources, so a published single-file binary still has them) plus every
    ///     <see cref="FindProvidersDirectories" /> entry, in that precedence order.
    /// </summary>
    /// <param name="logger">Optional logger; malformed or unreadable configs are skipped, and logged when one is supplied.</param>
    /// <returns>The projected presets, or an empty list when nothing readable was found.</returns>
    public static IReadOnlyList<ProviderPresets.Preset> Load(ILogger? logger = null)
    {
        try
        {
            return FromJson(EnumerateBundled(logger), logger);
        }
        catch (Exception ex)
        {
            // This runs from a static field initializer, so letting anything escape would
            // turn an unreadable config directory into a TypeInitializationException in
            // every consumer. An empty catalogue degrades the picker; it must not crash.
            if (logger is not null) ProviderPresetCatalogLog.ReadProvidersFailed(logger, ex);
            return Array.Empty<ProviderPresets.Preset>();
        }
    }

    /// <summary>
    ///     Yield the JSON text of every bundled config: the shared directory walk first
    ///     (so a user copy overrides the embedded one), then the embedded resources.
    /// </summary>
    private static IEnumerable<string> EnumerateBundled(ILogger? logger)
    {
        foreach (string dir in FindProvidersDirectories())
        {
            string[] files;
            try
            {
                if (!Directory.Exists(dir)) continue;
                files = Directory.GetFiles(dir, "*.json");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // §4.6-ok: discovery resilience — an unreadable directory is skipped, not fatal.
                if (logger is not null) ProviderPresetCatalogLog.SkippingPresetsDir(logger, ex, dir, ex.Message);
                continue;
            }

            // Directory order is filesystem-defined; sort so the catalog is reproducible.
            Array.Sort(files, StringComparer.Ordinal);
            foreach (string file in files)
            {
                string? content = TryRead(file, logger);
                if (content is not null) yield return content;
            }
        }

        Assembly assembly = typeof(ProviderPresetCatalog).Assembly;
        foreach (string name in assembly.GetManifestResourceNames())
        {
            if (!name.Contains(ResourceMarker, StringComparison.OrdinalIgnoreCase)
                || !name.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                continue;

            string? content = TryRead(name, logger, assembly);
            if (content is not null) yield return content;
        }
    }

    /// <summary>Read a file or an embedded resource, skipping whatever cannot be read.</summary>
    private static string? TryRead(string path, ILogger? logger, Assembly? assembly = null)
    {
        try
        {
            if (assembly is null) return File.ReadAllText(path);

            using Stream? stream = assembly.GetManifestResourceStream(path);
            if (stream is null) return null;
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (logger is not null) ProviderPresetCatalogLog.SkippingPresetConfig(logger, ex, path, ex.Message);
            return null;
        }
    }

    /// <summary>
    ///     Project one JSON payload into a <see cref="Maybe{T}" />. <c>None</c> for
    ///     anything that is not a usable provider config: malformed JSON, a
    ///     non-object root, or no id — #1505: absence travels as a value, not as a
    ///     null pointer (§ROP-001), so the <c>catch (JsonException)</c> arm, the
    ///     non-object arm and the no-id arm all hand back
    ///     <see cref="Maybe{T}.None" /> instead of <see langword="null" />.
    /// </summary>
    /// <remarks>
    ///     <para>#1505 AOT arrow, for the record: this is a <i>runtime</i>
    ///     projection, not build-time codegen — the <c>&lt;EmbedProviders&gt;</c>
    ///     embed contract is untouched — and both halves are AOT-safe:
    ///     <see cref="Maybe{T}" /> is a plain CFE value type (no reflection,
    ///     no source-generated converters involved) and the parse itself is
    ///     <see cref="Utf8JsonReader" />-backed <see cref="JsonDocument.Parse" />.
    ///     </para>
    /// </remarks>
    private static Maybe<Projected> Parse(string json, ILogger? logger, int index)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return Maybe<Projected>.None;

            string? id = GetString(root, "id");
            if (string.IsNullOrWhiteSpace(id)) return Maybe<Projected>.None;

            string displayName = GetString(root, "displayName") ?? id;
            string description = GetString(root, "description") ?? displayName;
            string authType = GetString(root, "authType") ?? "bearer";

            var preset = new ProviderPresets.Preset(
                id,
                displayName,
                description,
                GetString(root, "defaultModel") ?? "",
                !authType.Equals("none", StringComparison.OrdinalIgnoreCase),
                GetString(root, "authEnvVar"),
                GetString(root, "setupHint"),
                // #560: the glyph is data on the provider's own config, not a row
                // in a hand-maintained id→icon switch. Same reason `displayName`
                // and `priority` are read here and nowhere else.
                GetString(root, "icon") ?? ProviderPresets.DefaultIcon,
                GetString(root, "keyPageUrl"));

            return Maybe.From(new Projected(preset, GetInt(root, "priority") ?? DefaultPriority));
        }
        catch (JsonException ex)
        {
            // A malformed user config used to vanish from the picker with no
            // diagnostic at all. The loader has a logger; the pure public
            // FromJson surface keeps passing null and stays silent.
            if (logger is not null)
                ProviderPresetCatalogLog.MalformedPresetConfig(logger, ex, index, ex.Message);
            return Maybe<Projected>.None;
        }
    }

    private static string? GetString(JsonElement root, string name) =>
        root.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static int? GetInt(JsonElement root, string name) =>
        root.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number
            && value.TryGetInt32(out int number)
            ? number
            : null;
}

/// <summary>
///     SG2: BCL <c>[LoggerMessage]</c> delegates for <see cref="ProviderPresetCatalog" />.
///     Templates, levels and operands are 1-to-1 with the former <c>LogX</c> calls.
/// </summary>
internal static partial class ProviderPresetCatalogLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Error, Message = "Failed to read providers/*.json — the provider picker will be empty.")]
    public static partial void ReadProvidersFailed(ILogger logger, Exception ex);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "Skipping provider presets from '{Dir}': {Error}")]
    public static partial void SkippingPresetsDir(ILogger logger, Exception ex, string dir, string error);

    [LoggerMessage(EventId = 3, Level = LogLevel.Warning, Message = "Skipping provider preset config '{Path}': {Error}")]
    public static partial void SkippingPresetConfig(ILogger logger, Exception ex, string path, string error);

    [LoggerMessage(EventId = 4, Level = LogLevel.Warning, Message = "Skipping provider preset #{Index}: malformed JSON ({Error})")]
    public static partial void MalformedPresetConfig(ILogger logger, Exception ex, int index, string error);

}
