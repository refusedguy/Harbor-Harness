using Harbor.Build.Components;
using Harbor.Build.Meta;
using Fallout.Common.Tools.DotNet;
namespace Harbor.Build.Targets;
/// <summary>
///     Architecture-test target — runs only the
///     <c>Harbor.Architecture.Tests</c> project as a plain executable
///     (<c>dotnet run --project</c>) with the repository minimum-test guard.
///     Used to validate layer dependencies and namespace containment without
///     running the full test suite (faster CI signal).
///     Dry-run emits only the equivalent argv.
/// </summary>
public static class ArchitectureTestTarget
{
    /// <summary>
    ///     Executes the architecture test project through the plain-executable
    ///     MTP host, matching the sibling <see cref="TestTarget"/>.
    /// </summary>
    public static void Execute(ArtifactPathResolver resolver, BuildSettings settings, BuildOutput output)
    {
        var csproj = resolver.TestsDirectory / "Harbor.Architecture.Tests" / "Harbor.Architecture.Tests.csproj";
        var configuration = settings.ConfigurationString;
        output.Cmd("ArchitectureTests", ["dotnet", "run", "--project", csproj.ToString(), "-c", configuration, "--no-build", "--", "--minimum-expected-tests", "1"]);
        if (output.IsDryRun)
        {
            return;
        }
        DotNetTasks.DotNetRun(s => s
            .SetProjectFile(csproj)
            .SetConfiguration(configuration)
            .EnableNoBuild()
            .SetApplicationArguments("--minimum-expected-tests 1"));
    }
}
