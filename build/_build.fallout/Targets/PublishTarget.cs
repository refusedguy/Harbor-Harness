using System.Diagnostics;
using Harbor.Build.Components;
using Harbor.Build.Extensions;
using Harbor.Build.Meta;
using Fallout.Common.IO;
using Fallout.Common.Tools.DotNet;
namespace Harbor.Build.Targets;
/// <summary>
///     Publish target — runs <c>dotnet publish</c> on the named app with the
///     given <see cref="PublishVariant" /> + <see cref="FeatureFlags" />.
///     Output lands in <c>artifacts/publish/&lt;app&gt;/&lt;variant&gt;/</c>.
///     Dry-run validates the variant/flag combination, prints the fully
///     expanded argv and reports the planned output directory without
///     creating it.
/// </summary>
public static class PublishTarget
{
    /// <summary>
    ///     Publishes the named app with the given variant + flags. Returns the
    ///     publish output directory.
    /// </summary>
    public static AbsolutePath Execute(
        ArtifactPathResolver resolver,
        PublishVariantBuilder variantBuilder,
        string appName,
        PublishVariant variant,
        FeatureFlags flags,
        BuildOutput output,
        string? outputDirectory = null,
        bool fullTree = false,
        bool aotAnalyzer = false,
        bool releaseSymbols = false)
    {
        var resolvedFlags = flags.Resolved();
        output.Info("Publish", $"{appName} variant={variant} flags=[{resolvedFlags}]");
        var projectFile = resolver.GetAppProjectFile(appName);
        var outputDir = string.IsNullOrWhiteSpace(outputDirectory)
            ? resolver.GetPublishOutputDir(appName, variant)
            : resolver.RootDirectory / outputDirectory;
        var baseSettings = new DotNetPublishSettings()
            .SetProject(projectFile);
        if (!(variant == PublishVariant.AOT && fullTree))
        {
            baseSettings = baseSettings
                .EnableNoRestore()
                .EnableNoBuild();
        }
        // Configure() also runs EnsureVariantAllowed: invalid combinations fail
        // identically in dry-run and real mode (honesty requirement).
        var settings = variantBuilder.Configure(
            baseSettings, variant, resolvedFlags, outputDir, fullTree, aotAnalyzer, releaseSymbols);
        var argv = DotNetArgv.RenderPublish(settings);
        output.Cmd("Publish", argv);
        if (output.IsDryRun)
        {
            output.Artifact("Publish", outputDir.ToString(), bytes: null, planned: true);
            return outputDir;
        }
        // Run the printed argv directly so the AOT publish log carries the
        // compiler's diagnostics once: Fallout's tool logger also replays
        // warnings as annotations and a summary block, which would multiply
        // the counts the aot-publish-gate compares with the committed record.
        if (RunProcess(argv, resolver.RootDirectory.ToString()) != 0)
        {
            throw new InvalidOperationException(
                $"Publish failed: {string.Join(' ', argv)}");
        }
        long bytes = outputDir.GetDirectorySizeBytes();
        output.Artifact("Publish", outputDir.ToString(), bytes);
        return outputDir;
    }

    private static int RunProcess(IReadOnlyList<string> argv, string workingDirectory)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = argv[0],
            WorkingDirectory = workingDirectory,
            UseShellExecute = false
        };
        foreach (var argument in argv.Skip(1))
        {
            startInfo.ArgumentList.Add(argument);
        }
        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException($"Failed to start {argv[0]}.");
        process.WaitForExit();
        return process.ExitCode;
    }
}
