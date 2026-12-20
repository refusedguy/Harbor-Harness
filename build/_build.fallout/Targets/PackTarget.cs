using System.IO.Compression;
using Harbor.Build.Components;
using Harbor.Build.Meta;
using Fallout.Common.IO;
using Fallout.Solutions;
using Fallout.Common.Tools.DotNet;
namespace Harbor.Build.Targets;
/// <summary>
///     Pack target — runs <c>dotnet pack</c> on the whole solution into
///     <c>artifacts/packages/</c>. Every project with
///     <c>IsPackable=true</c> (Harbor.Abstractions,
///     Harbor.Abstractions.Contracts, providers, storage, tools, …)
///     produces one <c>.nupkg</c>. When <c>--release-tag vX.Y.Z</c> is
///     passed, the tag (minus the leading <c>v</c>) overrides
///     <c>Version</c> so release packages are versioned from the tag;
///     otherwise the version from <c>Directory.Build.props</c> applies.
///     Dry-run emits only the equivalent argv.
/// </summary>
public static class PackTarget
{
    /// <summary>
    ///     Executes <c>dotnet pack</c> on the given solution. Uses
    ///     <c>--no-build</c> (assumes <see cref="CompileTarget" /> ran
    ///     first) and deterministic build properties, mirroring the
    ///     <c>Pack NuGet libraries</c> step in <c>.github/workflows/ci.yml</c>.
    /// </summary>
    public static void Execute(
        ArtifactPathResolver resolver,
        Solution solution,
        BuildSettings settings,
        string releaseTag,
        string outputDirectory,
        bool verifyDeterminism,
        BuildOutput output)
    {
        var configuration = settings.ConfigurationString;
        var solutionPath = solution.Path.ToString();
        var packagesDir = string.IsNullOrWhiteSpace(outputDirectory)
            ? resolver.GetPackagesOutputDir().ToString()
            : Path.GetFullPath(outputDirectory, resolver.RootDirectory.ToString());
        var version = ToPackageVersion(releaseTag);
        var argv = BuildPackArgv(solutionPath, configuration, packagesDir, version);
        output.Cmd("Pack", argv);
        string? secondDir = null;
        if (verifyDeterminism)
        {
            secondDir = packagesDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + "2";
            output.Cmd("Pack", BuildPackArgv(solutionPath, configuration, secondDir, version));
        }
        if (output.IsDryRun)
        {
            return;
        }
        RunPack(solutionPath, configuration, packagesDir, version);
        if (verifyDeterminism && secondDir is not null)
        {
            if (Directory.Exists(secondDir))
            {
                Directory.Delete(secondDir, recursive: true);
            }
            RunPack(solutionPath, configuration, secondDir, version);
            VerifyDeterminism(packagesDir, secondDir, output);
        }
        output.Artifact("Pack", packagesDir, bytes: null);
    }

    private static List<string> BuildPackArgv(
        string solutionPath,
        string configuration,
        string packagesDir,
        string? version)
    {
        var argv = new List<string>
        {
            "dotnet", "pack", solutionPath, "-c", configuration,
            "--no-build", "-p:ContinuousIntegrationBuild=true",
            "-o", packagesDir
        };
        if (version is not null)
        {
            argv.Add($"-p:Version={version}");
        }
        return argv;
    }

    private static void RunPack(
        string solutionPath,
        string configuration,
        string packagesDir,
        string? version)
    {
        Directory.CreateDirectory(packagesDir);
        DotNetTasks.DotNetPack(s =>
        {
            s = s.SetProject(solutionPath)
                .SetConfiguration(configuration)
                .EnableNoBuild()
                .EnableContinuousIntegrationBuild()
                .SetOutputDirectory(packagesDir);
            if (version is not null)
            {
                s = s.SetVersion(version);
            }
            return s;
        });
    }

    private static void VerifyDeterminism(string firstDir, string secondDir, BuildOutput output)
    {
        var packages = Directory.GetFiles(firstDir, "*.nupkg")
            .OrderBy(path => Path.GetFileName(path), StringComparer.Ordinal)
            .ToArray();
        if (packages.Length == 0)
        {
            throw new InvalidOperationException($"No .nupkg files were produced in {firstDir}.");
        }
        var bad = new List<string>();
        foreach (var package in packages)
        {
            var name = Path.GetFileName(package);
            var other = Path.Combine(secondDir, name);
            if (!File.Exists(other))
            {
                bad.Add($"{name}: missing from second pack");
                continue;
            }
            using var first = ZipFile.OpenRead(package);
            using var second = ZipFile.OpenRead(other);
            var firstEntries = first.Entries.ToDictionary(entry => entry.FullName, StringComparer.Ordinal);
            var secondEntries = second.Entries.ToDictionary(entry => entry.FullName, StringComparer.Ordinal);
            if (!firstEntries.Keys.OrderBy(key => key, StringComparer.Ordinal)
                    .SequenceEqual(secondEntries.Keys.OrderBy(key => key, StringComparer.Ordinal), StringComparer.Ordinal))
            {
                bad.Add($"{name}: entry lists differ");
                continue;
            }
            foreach (var (entryName, firstEntry) in firstEntries)
            {
                var secondEntry = secondEntries[entryName];
                if (firstEntry.Length != secondEntry.Length)
                {
                    bad.Add($"{name}: entry {entryName} differs");
                    break;
                }
                using var firstStream = firstEntry.Open();
                using var secondStream = secondEntry.Open();
                if (!StreamsEqual(firstStream, secondStream))
                {
                    bad.Add($"{name}: entry {entryName} differs");
                    break;
                }
            }
        }
        if (bad.Count > 0)
        {
            throw new InvalidOperationException(
                $"{bad.Count} nondeterministic entr(y/ies):\n" +
                string.Join("\n", bad.Select(item => $"  - {item}")));
        }
        output.Info("Pack", $"deterministic: identical payloads across two packs ({packages.Length} package(s))");
    }

    private static bool StreamsEqual(Stream first, Stream second)
    {
        var firstBuffer = new byte[81920];
        var secondBuffer = new byte[81920];
        while (true)
        {
            var firstRead = first.Read(firstBuffer, 0, firstBuffer.Length);
            var secondRead = second.Read(secondBuffer, 0, secondBuffer.Length);
            if (firstRead != secondRead)
            {
                return false;
            }
            if (firstRead == 0)
            {
                return true;
            }
            if (!firstBuffer.AsSpan(0, firstRead).SequenceEqual(secondBuffer.AsSpan(0, secondRead)))
            {
                return false;
            }
        }
    }

    /// <summary>
    ///     Derives the NuGet version from a release tag (<c>v0.7.0</c> →
    ///     <c>0.7.0</c>). Returns <c>null</c> when no tag was passed, in
    ///     which case the version from <c>Directory.Build.props</c> applies.
    /// </summary>
    private static string? ToPackageVersion(string releaseTag)
    {
        var version = releaseTag.Trim().TrimStart('v');
        return string.IsNullOrWhiteSpace(version) ? null : version;
    }
}
