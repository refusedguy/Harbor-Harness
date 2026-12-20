using Fallout.Common.IO;
using Fallout.Common.Tools.DotNet;
namespace Harbor.Build.Components;
/// <summary>
///     Builds the <c>DotNetPublishSettings</c> for each <see cref="PublishVariant" />.
///     Knows which <c>dotnet publish</c> properties to set for framework-dependent
///     vs. self-contained vs. single-file vs. trimmed vs. NativeAOT.
/// </summary>
/// <remarks>
///     Single responsibility: translate a <see cref="PublishVariant" /> + flags
///     into a <c>DotNetPublishSettings</c> configurator. Does NOT execute the
///     publish — that's <c>PublishTarget</c>'s job.
/// </remarks>
public sealed class PublishVariantBuilder
{
    private readonly CliBuildConfigurator _configurator;
    private readonly BuildSettings _settings;

    /// <summary>Construct a builder bound to the given build settings.</summary>
    public PublishVariantBuilder(BuildSettings settings, CliBuildConfigurator configurator)
    {
        _settings = settings;
        _configurator = configurator;
    }

    /// <summary>
    ///     Applies variant-specific + feature-flag-specific MSBuild properties
    ///     to the given <c>DotNetPublishSettings</c> configurator.
    ///     Returns a new configurator (functional — does not mutate input).
    /// </summary>
    public DotNetPublishSettings Configure(
        DotNetPublishSettings baseSettings,
        PublishVariant variant,
        FeatureFlags flags,
        AbsolutePath outputDir,
        bool fullTree = false,
        bool aotAnalyzer = false,
        bool releaseSymbols = false)
    {
        _configurator.EnsureVariantAllowed(variant, flags, fullTree);

        if (variant == PublishVariant.AOT && fullTree)
        {
            var fullTreeSettings = baseSettings
                .SetConfiguration(_settings.Configuration.ToString())
                .SetRuntime(_settings.Runtime)
                .SetSelfContained(true)
                .SetOutput(outputDir)
                .SetProperty("HarborWithAot", "true");
            if (aotAnalyzer)
            {
                fullTreeSettings = fullTreeSettings.SetProperty("EnableSingleFileAnalyzer", "true");
            }
            if (releaseSymbols)
            {
                fullTreeSettings = fullTreeSettings.SetProperty("HarborReleaseSymbols", "true");
            }
            return fullTreeSettings.SetProperty("ContinuousIntegrationBuild", "true");
        }

        var settings = baseSettings
            .SetConfiguration(_settings.ConfigurationString)
            .SetOutput(outputDir)
            .SetProperty("TargetFramework", _settings.TargetFramework)
            // PublishSingleFile is NOT set repo-wide any more (#2109): the
            // root Directory.Build.props used to set it globally, which made
            // the SDK pull the ILLink pack into every project of the tree
            // (212.2 analyzer-seconds, 32 % of the build's analyzer time).
            // The property now lives in apps/Harbor.App.Cli, the app that
            // ships single-file, and every variant below states it
            // explicitly — so the bundler never kicks in unconditionally and
            // never fails on non-PE files like Spectre.Console's embedded
            // resources.
            .SetProperty("PublishSingleFile", "false");

        settings = ApplyVariant(settings, variant, aotAnalyzer, releaseSymbols);
        settings = ApplyFeatureFlags(settings, flags);

        // Variants that need a runtime (SelfContained, SingleFile, SingleFileSelfContained,
        // Trimmed, AOT) require a runtime-specific build output. The upstream Compile target
        // builds for the default RID (no RID), so the runtime-specific artifacts don't exist
        // and `dotnet publish --no-build` would fail with MSB3030 "could not copy file".
        // For these variants, disable NoBuild so publish re-builds for the target RID.
        if (variant != PublishVariant.FrameworkDependent)
        {
            settings = settings.DisableNoBuild();
        }
        return settings;
    }

    private DotNetPublishSettings ApplyVariant(
        DotNetPublishSettings settings,
        PublishVariant variant,
        bool aotAnalyzer,
        bool releaseSymbols)
    {
        switch (variant)
        {
            case PublishVariant.FrameworkDependent:
                // Smallest non-AOT. No RID, no self-contained, no single-file.
                return settings;

            case PublishVariant.SelfContained:
                return settings
                    .SetRuntime(_settings.Runtime)
                    .SetSelfContained(true);

            case PublishVariant.SingleFile:
                // Single-file but NOT self-contained (still requires .NET runtime).
                return settings
                    .SetRuntime(_settings.Runtime)
                    .SetProperty("PublishSingleFile", "true")
                    .SetProperty("IncludeNativeLibrariesForSelfExtract", "true");

            case PublishVariant.SingleFileSelfContained:
                // True single-file self-contained — bundled runtime extracted to temp.
                return settings
                    .SetRuntime(_settings.Runtime)
                    .SetSelfContained(true)
                    .SetProperty("PublishSingleFile", "true")
                    .SetProperty("IncludeNativeLibrariesForSelfExtract", "true")
                    .SetProperty("IncludeAllContentForSelfExtract", "true");

            case PublishVariant.Trimmed:
                // Trimmed self-contained — experimental, breaks reflection.
                return settings
                    .SetRuntime(_settings.Runtime)
                    .SetSelfContained(true)
                    .SetProperty("PublishTrimmed", "true")
                    .SetProperty("TrimMode", "partial")
                    .SetProperty("DebuggerSupport", "false")
                    .SetProperty("EnableUnsafeBinaryFormatterSerialization", "false")
                    .SetProperty("EnableUnsafeUTF7Encoding", "false")
                    .SetProperty("EventSourceSupport", "false")
                    .SetProperty("HttpActivityPropagationSupport", "false")
                    .SetProperty("InvariantGlobalization", "true");

            case PublishVariant.AOT:
                settings = settings
                    .SetRuntime(_settings.Runtime)
                    .SetSelfContained(true)
                    .SetProperty("HarborWithAot", "true");
                if (aotAnalyzer)
                {
                    settings = settings.SetProperty("EnableSingleFileAnalyzer", "true");
                }
                if (releaseSymbols)
                {
                    settings = settings.SetProperty("HarborReleaseSymbols", "true");
                }
                return settings.SetProperty("ContinuousIntegrationBuild", "true");

            default:
                throw new ArgumentOutOfRangeException(nameof(variant), variant, "Unknown publish variant");
        }
    }

    private DotNetPublishSettings ApplyFeatureFlags(DotNetPublishSettings settings, FeatureFlags flags)
    {
        var props = _configurator.BuildProperties(flags);
        foreach ((string key, string value) in props)
        {
            settings = settings.SetProperty(key, value);
        }
        return settings;
    }
}
