using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Running;
namespace Harbor.Benchmarks;
/// <summary>
///     Entry point for the Harbor.Benchmarks console runner.
///     Usage:
///     dotnet run -c Release -- --filter '*'
///     dotnet run -c Release -- --filter '*EventBusBenchmark*'
///     dotnet run -c Release -- --list flat
/// </summary>
internal static class Program
{
    private static void Main(string[] args)
    {
        // BDN 0.16 builds its generated project into a fresh ArtifactsPath,
        // which rebuilds the benchmark project's reference graph in that path
        // before the generated code compiles. The old 5 min timeout was hit on
        // GitHub Actions (run 50885898830, net11.0); 15 min leaves room for the
        // cold build while still bounding a hung toolchain.
        // https://benchmarkdotnet.org/articles/guides/troubleshooting.html
        var config = ManualConfig.Create(DefaultConfig.Instance)
            .WithBuildTimeout(TimeSpan.FromMinutes(15));
        BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args, config);
    }
}
