using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Reports;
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
        var summaries = new List<Summary>(BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args, config));
        bool informational = false;
        foreach (string arg in args)
        {
            if (arg is "--list" or "--info")
            {
                informational = true;
                break;
            }
        }

        if (informational)
            return 0;
        if (summaries.Count == 0)
        {
            Console.Error.WriteLine("Harbor.Benchmarks: no benchmarks were executed.");
            return 1;
        }

        int executed = 0;
        bool failed = false;
        foreach (Summary summary in summaries)
        {
            if (summary.HasCriticalValidationErrors)
            {
                failed = true;
                break;
            }

            int count = summary.GetNumberOfExecutedBenchmarks();
            executed += count;
            if (count == 0)
            {
                failed = true;
                break;
            }

            foreach (BenchmarkReport report in summary.Reports)
            {
                if (!report.Success)
                {
                    failed = true;
                    break;
                }
            }

            if (failed)
                break;
        }

        if (failed || executed == 0)
        {
            Console.Error.WriteLine("Harbor.Benchmarks: at least one benchmark failed or reported no results.");
            return 1;
        }

        return 0;
    }
}
