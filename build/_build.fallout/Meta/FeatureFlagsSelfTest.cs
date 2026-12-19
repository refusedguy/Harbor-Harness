using Harbor.Build.Components;
using Harbor.Build.Configuration;
using Harbor.Build.Targets;

namespace Harbor.Build.Meta;

/// <summary>
///     Self-check for <see cref="FeatureFlags" /> Minimal resolution (HC-46).
///     Runs from <c>Build.OnBuildInitialized</c> so every orchestrator
///     invocation — including the fallout-pilot CI lane — fails loud if the
///     documented <c>--minimal</c> contract regresses.
/// </summary>
public static class FeatureFlagsSelfTest
{
    private static int _scenarios;

    /// <summary>Runs every scenario; throws on the first broken expectation.</summary>
    public static void RunAll()
    {
        _scenarios = 0;

        // Defaults, no Minimal: optional features stay on and AOT is ineligible.
        var defaults = new FeatureFlags
        {
            WithPlugins = true,
            WithScripting = true,
            WithSpectreTui = true,
            WithAllProviders = true,
            WithAllTools = true,
            WithDaemon = true
        };
        FeatureFlags defaultResolved = defaults.Resolved();
        Check(ReferenceEquals(defaults, defaultResolved), "without Minimal Resolved() must return the same instance");
        Check(defaultResolved.WithPlugins && defaultResolved.WithScripting && defaultResolved.WithSpectreTui,
            "without Minimal the three optional features must keep their values");
        Check(!defaultResolved.IsAotCompatible, "default flags must not be AOT-compatible");
        Check(defaultResolved.ResolutionNotes.Count == 0, "no Minimal resolution notes without Minimal");
        Check(!ReleaseTarget.DefaultReleaseVariants(defaultResolved).Contains(PublishVariant.AOT),
            "default release matrix must not include AOT");
        _scenarios++;

        // Minimal with defaults: disables the three documented flags, leaves the rest alone.
        var minimal = new FeatureFlags
        {
            WithPlugins = true,
            WithScripting = true,
            WithSpectreTui = true,
            WithAllProviders = true,
            WithAllTools = true,
            WithDaemon = true,
            Minimal = true
        };
        FeatureFlags minimalResolved = minimal.Resolved();
        Check(!minimalResolved.WithPlugins, "Minimal must disable plugins");
        Check(!minimalResolved.WithScripting, "Minimal must disable scripting");
        Check(!minimalResolved.WithSpectreTui, "Minimal must disable SpectreTui");
        Check(minimalResolved.WithAllProviders && minimalResolved.WithAllTools && minimalResolved.WithDaemon,
            "Minimal only disables the documented three flags");
        Check(minimalResolved.Minimal, "resolved flags keep Minimal set");
        Check(minimalResolved.IsAotCompatible, "Minimal defaults must make flags AOT-compatible");
        Check(minimal.IsAotCompatible, "IsAotCompatible must evaluate the resolved Minimal flags");
        Check(minimalResolved.ResolutionNotes.Count == 3, "Minimal must record three resolution notes");
        Check(minimalResolved.ResolutionNotes.Any(note => note.Contains("disables plugins", StringComparison.Ordinal)),
            "Minimal notes must record disabling plugins");
        Check(minimalResolved.ToString().Contains("resolvedNotes=", StringComparison.Ordinal),
            "resolved ToString must surface the Minimal interaction notes");

        var configurator = new CliBuildConfigurator();
        IReadOnlyDictionary<string, string> minimalProps = configurator.BuildProperties(minimal);
        Check(minimalProps["HarborWithPlugins"] == "false", "Minimal property HarborWithPlugins must be false");
        Check(minimalProps["HarborWithScripting"] == "false", "Minimal property HarborWithScripting must be false");
        Check(minimalProps["HarborWithSpectreTui"] == "false", "Minimal property HarborWithSpectreTui must be false");
        Check(minimalProps["HARBOR_MINIMAL"] == "true", "HARBOR_MINIMAL property must be true");
        Check(configurator.IsVariantAllowed(PublishVariant.AOT, minimal), "Minimal must allow AOT");
        Check(configurator.IsVariantAllowed(PublishVariant.Trimmed, minimal), "Minimal must allow Trimmed");
        configurator.EnsureVariantAllowed(PublishVariant.AOT, minimal);
        Check(ReleaseTarget.DefaultReleaseVariants(minimal).Contains(PublishVariant.AOT),
            "release matrix must include AOT for Minimal flags");
        _scenarios++;

        // Explicit flags win and the interaction is recorded.
        IReadOnlySet<string> parsedFlags = FeatureFlags.ParseExplicitFlags(
            ["--minimal", "--with-plugins", "true", "--with-scripting=false", "--with-spectre-tui=TRUE", "--unrelated"]);
        Check(parsedFlags.Contains(FeatureFlags.PluginsFlag), "ParseExplicitFlags must detect --with-plugins");
        Check(parsedFlags.Contains(FeatureFlags.ScriptingFlag), "ParseExplicitFlags must detect --with-scripting=false");
        Check(parsedFlags.Contains(FeatureFlags.SpectreTuiFlag), "ParseExplicitFlags must detect --with-spectre-tui=TRUE");
        Check(!parsedFlags.Contains("unrelated"), "ParseExplicitFlags must ignore unrelated flags");

        var minimalExplicitPlugins = new FeatureFlags
        {
            WithPlugins = true,
            WithScripting = true,
            WithSpectreTui = true,
            Minimal = true,
            ExplicitFlags = FeatureFlags.ParseExplicitFlags(["--minimal", "--with-plugins=true"])
        };
        FeatureFlags explicitResolved = minimalExplicitPlugins.Resolved();
        Check(explicitResolved.WithPlugins, "explicit --with-plugins=true must win over Minimal");
        Check(!explicitResolved.WithScripting, "non-explicit scripting stays disabled by Minimal");
        Check(!explicitResolved.WithSpectreTui, "non-explicit SpectreTui stays disabled by Minimal");
        Check(explicitResolved.ResolutionNotes.Any(note =>
                note.Contains("explicit plugins=true wins", StringComparison.Ordinal)),
            "Minimal interaction notes must record the explicit plugins override");
        Check(!explicitResolved.IsAotCompatible,
            "explicit plugins=true keeps the resolved flags AOT-ineligible");
        Check(configurator.BuildProperties(minimalExplicitPlugins)["HarborWithPlugins"] == "true",
            "explicit plugin override must reach MSBuild properties");
        bool rejected = false;
        try
        {
            configurator.EnsureVariantAllowed(PublishVariant.AOT, minimalExplicitPlugins);
        }
        catch (InvalidOperationException)
        {
            rejected = true;
        }
        Check(rejected, "AOT must be rejected when an explicit flag re-enables a non-AOT feature");
        _scenarios++;

        // Catalog documentation promises the same three-flag contract.
        TargetDoc publish = TargetCatalog.Docs.First(doc => doc.Name == "Publish");
        TargetParam? minimalParam = publish.Parameters.FirstOrDefault(param => param.Name == "--minimal");
        Check(minimalParam is not null, "Publish catalog must document --minimal");
        string minimalDescription = minimalParam!.Description;
        Check(minimalDescription.Contains("plugins", StringComparison.Ordinal), "catalog --minimal must name plugins");
        Check(minimalDescription.Contains("scripting", StringComparison.Ordinal), "catalog --minimal must name scripting");
        Check(minimalDescription.Contains("SpectreTui", StringComparison.Ordinal), "catalog --minimal must name SpectreTui");
        Check(minimalDescription.Contains("explicit", StringComparison.OrdinalIgnoreCase),
            "catalog --minimal must document that explicit flags win");
        foreach (string flag in new[] { "--with-plugins", "--with-scripting", "--with-spectre-tui" })
        {
            TargetParam? param = publish.Parameters.FirstOrDefault(p => p.Name == flag);
            Check(param is not null && param.Default == "true", $"catalog must document {flag} default true");
        }
        _scenarios++;
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException($"FeatureFlags self-check failed: {message}");
        }
    }
}
