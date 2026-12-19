namespace Harbor.Build.Configuration;

public sealed class FeatureFlags
{
    public const string PluginsFlag = "plugins";
    public const string ScriptingFlag = "scripting";
    public const string SpectreTuiFlag = "spectre-tui";

    public bool WithPlugins { get; init; }
    public bool WithScripting { get; init; }
    public bool WithSpectreTui { get; init; }
    public bool WithAllProviders { get; init; }
    public bool WithAllTools { get; init; }
    public bool Minimal { get; init; }
    public RendererSelection WithRenderer { get; init; } = RendererSelection.All;
    public bool WithDaemon { get; init; } = true;

    /// <summary>
    ///     Feature flags passed explicitly on the command line (reported under the
    ///     short names <see cref="PluginsFlag" />, <see cref="ScriptingFlag" /> and
    ///     <see cref="SpectreTuiFlag" />). Explicit values win over Minimal.
    /// </summary>
    public IReadOnlySet<string> ExplicitFlags { get; init; } =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    ///     Notes recorded by <see cref="Resolved" /> describing how Minimal
    ///     interacted with the explicit command-line flags.
    /// </summary>
    public IReadOnlyList<string> ResolutionNotes { get; init; } = [];

    /// <summary>
    ///     Resolve Minimal: disable plugins, scripting and SpectreTui unless the
    ///     user passed that flag explicitly, and record every interaction in
    ///     <see cref="ResolutionNotes" />. Explicit command-line values win where
    ///     documented. Without Minimal the instance is returned unchanged.
    /// </summary>
    public FeatureFlags Resolved()
    {
        if (!Minimal)
        {
            return this;
        }

        var notes = new List<string>();
        bool plugins = ResolveMinimalFlag(PluginsFlag, WithPlugins, notes);
        bool scripting = ResolveMinimalFlag(ScriptingFlag, WithScripting, notes);
        bool spectre = ResolveMinimalFlag(SpectreTuiFlag, WithSpectreTui, notes);

        return new FeatureFlags
        {
            WithPlugins = plugins,
            WithScripting = scripting,
            WithSpectreTui = spectre,
            WithAllProviders = WithAllProviders,
            WithAllTools = WithAllTools,
            Minimal = true,
            WithRenderer = WithRenderer,
            WithDaemon = WithDaemon,
            ExplicitFlags = ExplicitFlags,
            ResolutionNotes = notes
        };
    }

    private bool ResolveMinimalFlag(string name, bool value, List<string> notes)
    {
        if (ExplicitFlags.Contains(name))
        {
            notes.Add($"minimal: explicit {name}={value.ToString().ToLowerInvariant()} wins");
            return value;
        }

        notes.Add($"minimal: disables {name}");
        return false;
    }

    private bool EffectiveFlag(string name, bool value) =>
        Minimal && !ExplicitFlags.Contains(name) ? false : value;

    public bool IsAotCompatible =>
        !EffectiveFlag(PluginsFlag, WithPlugins)
        && !EffectiveFlag(ScriptingFlag, WithScripting)
        && !EffectiveFlag(SpectreTuiFlag, WithSpectreTui);

    /// <summary>
    ///     Extract the explicit plugin/scripting/SpectreTui flags from raw argv.
    ///     Accepts both <c>--flag value</c> and <c>--flag=value</c> spellings;
    ///     only presence is recorded (the bound value lives on the property).
    /// </summary>
    public static IReadOnlySet<string> ParseExplicitFlags(IEnumerable<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        var explicitFlags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string raw in args)
        {
            string token = raw.Trim();
            if (token.Length == 0)
            {
                continue;
            }

            int equals = token.IndexOf('=');
            string name = equals >= 0 ? token[..equals] : token;
            if (name.Equals("--with-plugins", StringComparison.OrdinalIgnoreCase))
            {
                explicitFlags.Add(PluginsFlag);
            }
            else if (name.Equals("--with-scripting", StringComparison.OrdinalIgnoreCase))
            {
                explicitFlags.Add(ScriptingFlag);
            }
            else if (name.Equals("--with-spectre-tui", StringComparison.OrdinalIgnoreCase))
            {
                explicitFlags.Add(SpectreTuiFlag);
            }
        }

        return explicitFlags;
    }

    public override string ToString()
    {
        string baseText =
            $"plugins={WithPlugins}, scripting={WithScripting}, spectre={WithSpectreTui}, providers={WithAllProviders}, " +
            $"tools={WithAllTools}, minimal={Minimal}, renderer={WithRenderer.ToString().ToLowerInvariant()}, daemon={WithDaemon}";
        if (ResolutionNotes.Count == 0)
        {
            return baseText;
        }

        return $"{baseText}, resolvedNotes=[{string.Join("; ", ResolutionNotes)}]";
    }
}
