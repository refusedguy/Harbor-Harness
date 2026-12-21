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
    private static int Main(string[] args)
    {
        // The BDN 0.16 reference-gathering pass builds the whole project graph
        // from scratch into .bdn/<partition>/a, even on the single CI core.
        // 15 min keeps that build from being killed on a loaded runner.
        var config = ManualConfig.Create(DefaultConfig.Instance)
            .WithBuildTimeout(TimeSpan.FromMinutes(15));
        var summaries = BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args, config).ToList();
        if (args.Contains("--list", StringComparer.Ordinal) || args.Contains("--info", StringComparer.Ordinal))
            return 0;
        if (summaries.Count == 0)
        {
            Console.Error.WriteLine("Harbor.Benchmarks: no benchmarks were executed.");
            return 1;
        }

        bool failed = summaries.Any(summary =>
            summary.HasCriticalValidationErrors
            || summary.GetNumberOfExecutedBenchmarks() == 0
            || summary.Reports.Any(report => !report.Success));
        if (failed)
        {
            Console.Error.WriteLine("Harbor.Benchmarks: at least one benchmark failed or reported no results.");
            return 1;
        }

        return 0;
    }
}
