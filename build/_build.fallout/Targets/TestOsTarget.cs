using System.Diagnostics;
using System.Text;
using Harbor.Build.Components;
using Harbor.Build.Meta;
namespace Harbor.Build.Targets;
/// <summary>
///     OS-shard test target — writes the subset solution for the matrix's
///     project list, compiles it, and runs every listed test project as a
///     plain executable with the TRX and zero-test guards. Every project is
///     attempted; failures are aggregated and reported at the end.
/// </summary>
public static class TestOsTarget
{
    /// <summary>Runs the compile and test loop for the given project list.</summary>
    public static void Execute(
        ArtifactPathResolver resolver,
        BuildSettings settings,
        string projects,
        string resultsDirectory,
        BuildOutput output)
    {
        var projectList = (projects ?? string.Empty)
            .Split(
                new[] { ' ', '\t', '\r', '\n', ',' },
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (projectList.Length == 0)
        {
            throw new InvalidOperationException(
                "The OS-shard project list is empty - refusing to build an empty solution.");
        }
        var root = resolver.RootDirectory.ToString();
        var solutionPath = Path.Combine(root, "ci-os-shard.slnx");
        var solution = new StringBuilder();
        solution.AppendLine("<Solution>");
        foreach (var project in projectList)
        {
            solution.AppendLine($"  <Project Path=\"tests/{project}/{project}.csproj\"/>");
        }
        solution.AppendLine("</Solution>");
        var trxDirectory = string.IsNullOrWhiteSpace(resultsDirectory)
            ? Path.Combine(root, "TestResults", "os")
            : Path.GetFullPath(resultsDirectory, root);
        var buildArgv = new List<string>
        {
            "dotnet", "build", solutionPath, "-c", settings.Configuration.ToString(),
            "-p:ContinuousIntegrationBuild=true", "-p:GenerateDocumentationFile=false"
        };
        output.Cmd("TestOs", buildArgv);
        foreach (var project in projectList)
        {
            output.Cmd("TestOs", BuildTestArgv(root, settings, project, trxDirectory));
        }
        if (output.IsDryRun)
        {
            return;
        }
        File.WriteAllText(solutionPath, solution.ToString());
        if (RunProcess(buildArgv, root) != 0)
        {
            throw new InvalidOperationException("OS-shard build failed.");
        }
        Directory.CreateDirectory(trxDirectory);
        var failed = new List<string>();
        foreach (var project in projectList)
        {
            var dll = Path.Combine(
                root, "tests", project, "bin", "Release", settings.TargetFramework, $"{project}.dll");
            if (!File.Exists(dll))
            {
                output.Error("TestOs", $"Missing {dll}");
                failed.Add(project);
                continue;
            }
            var argv = BuildTestArgv(root, settings, project, trxDirectory);
            Console.WriteLine($"::group::dotnet exec {project}");
            var exitCode = RunProcess(argv, root);
            Console.WriteLine("::endgroup::");
            if (exitCode != 0)
            {
                output.Error("TestOs", $"FAIL {project}");
                failed.Add(project);
            }
            else
            {
                output.Info("TestOs", $"PASS {project}");
            }
        }
        if (failed.Count > 0)
        {
            throw new InvalidOperationException(
                $"OS-shard tests failed on {failed.Count} project(s): {string.Join(", ", failed)}.");
        }
    }

    private static List<string> BuildTestArgv(
        string root,
        BuildSettings settings,
        string project,
        string trxDirectory)
    {
        var dll = Path.Combine(
            root, "tests", project, "bin", "Release", settings.TargetFramework, $"{project}.dll");
        return new List<string>
        {
            "dotnet", "exec", dll,
            "--minimum-expected-tests", "1",
            "--zero-tests-policy", "strict",
            "--report-trx",
            "--results-directory", trxDirectory,
            "--report-trx-filename", $"{project}.trx"
        };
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
