using System.Security.Cryptography;
using Harbor.Build.Components;
using Harbor.Build.Meta;
using Fallout.Common.IO;
using Fallout.Common.Tools.DotNet;
namespace Harbor.Build.Targets;
/// <summary>
///     Publish bundle target — publishes the single-file self-contained CLI,
///     stages the repository's <c>providers/*.json</c> next to it, creates the
///     exact <c>harbor-cli-*.tar.gz</c> archive, and writes
///     <c>SHA256SUMS.txt</c> at the repository root. The beta workflow calls
///     this target and keeps smoke, artifact upload, and naming in YAML.
/// </summary>
public static class PublishBundleTarget
{
    /// <summary>Executes the publish, provider staging, archive, and checksum steps.</summary>
    public static void Execute(
        ArtifactPathResolver resolver,
        BuildSettings buildSettings,
        string appName,
        string runtime,
        string archiveName,
        string publishDirectory,
        BuildOutput output)
    {
        if (string.IsNullOrWhiteSpace(archiveName))
        {
            archiveName = $"harbor-cli-{runtime}.tar.gz";
        }
        if (!archiveName.EndsWith(".tar.gz", StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Bundle archive name must end with .tar.gz: {archiveName}");
        }
        if (archiveName.Contains('/') || archiveName.Contains('\\'))
        {
            throw new InvalidOperationException(
                $"Bundle archive name must be a file name, not a path: {archiveName}");
        }
        var outputDir = string.IsNullOrWhiteSpace(publishDirectory)
            ? resolver.RootDirectory / "publish" / runtime
            : resolver.RootDirectory / publishDirectory;
        var projectFile = resolver.GetAppProjectFile(appName);
        var publishSettings = new DotNetPublishSettings()
            .SetProject(projectFile)
            .SetConfiguration(buildSettings.Configuration.ToString())
            .SetRuntime(runtime)
            .SetSelfContained(true)
            .SetOutput(outputDir)
            .SetProperty("PublishSingleFile", "true")
            .SetProperty("IncludeNativeLibrariesForSelfExtract", "true")
            .SetProperty("IncludeAllContentForSelfExtract", "true")
            .SetProperty("ContinuousIntegrationBuild", "true");
        var archivePath = resolver.RootDirectory / archiveName;
        var checksumPath = resolver.RootDirectory / "SHA256SUMS.txt";
        var publishArgv = DotNetArgv.RenderPublish(publishSettings);
        output.Cmd("PublishBundle", publishArgv);
        output.Cmd("PublishBundle",
        [
            "tar", "-czf", archivePath.ToString(), "-C", outputDir.ToString(), "."
        ]);
        if (output.IsDryRun)
        {
            output.Artifact("PublishBundle", outputDir.ToString(), bytes: null, planned: true);
            output.Artifact("PublishBundle", archivePath.ToString(), bytes: null, planned: true);
            output.Artifact("PublishBundle", checksumPath.ToString(), bytes: null, planned: true);
            return;
        }
        DotNetTasks.DotNetPublish(publishSettings);
        StageProviders(resolver, outputDir);
        var archive = new ArchiveBuilder().CreateTarGz(
            outputDir, resolver.RootDirectory, archiveName[..^".tar.gz".Length]);
        using (var stream = File.OpenRead(archive.ToString()))
        using (var sha = SHA256.Create())
        {
            var hash = Convert.ToHexString(sha.ComputeHash(stream)).ToLowerInvariant();
            File.WriteAllText(checksumPath.ToString(), $"{hash}  {archiveName}\n");
        }
        output.Artifact(
            "PublishBundle", archivePath.ToString(), new FileInfo(archivePath.ToString()).Length);
        output.Artifact(
            "PublishBundle", checksumPath.ToString(), new FileInfo(checksumPath.ToString()).Length);
    }

    private static void StageProviders(ArtifactPathResolver resolver, AbsolutePath outputDir)
    {
        var providersRoot = resolver.RootDirectory / "providers";
        var providerFiles = Directory.GetFiles(providersRoot.ToString(), "*.json")
            .OrderBy(path => Path.GetFileName(path), StringComparer.Ordinal)
            .ToArray();
        if (providerFiles.Length == 0)
        {
            throw new InvalidOperationException($"No provider configs found in {providersRoot}.");
        }
        var destination = outputDir / "providers";
        Directory.CreateDirectory(destination);
        foreach (var providerFile in providerFiles)
        {
            File.Copy(
                providerFile,
                Path.Combine(destination.ToString(), Path.GetFileName(providerFile)),
                overwrite: true);
        }
    }
}
