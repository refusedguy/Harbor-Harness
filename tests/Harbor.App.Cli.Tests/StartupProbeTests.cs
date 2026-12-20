using Harbor.App.Cli.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Harbor.App.Cli.Tests;

/// <summary>
///     Startup probe formatting and budget classification are pure so the
///     Info summary stays deterministic and the thresholds can be pinned
///     without launching a process.
/// </summary>
[NotInParallel("process-env")]
public class StartupProbeTests
{
    private static StartupProbe.StartupReport Report(string command, long totalMs, long peakRssBytes) =>
        new(
            command,
            totalMs,
            12,
            4 * 1024 * 1024,
            48 * 1024 * 1024,
            peakRssBytes,
            43,
            11,
            [new StartupProbe.Phase("arg-parse", 12.3, 12.3)]);

    [Test]
    public async Task FormatSummary_RendersCompactDeterministicMetrics()
    {
        string summary = StartupProbe.FormatSummary(
            Report("serve", 985, 50 * 1024 * 1024));

        await Assert.That(summary).IsEqualTo(
            "startup summary: command=serve total_ms=985 pre_main_ms=12 "
            + "gc_mb=4.0 rss_mb=48.0 peak_rss_mb=50.0 cpu_ms=43 threads=11 budget=ok");
    }

    [Test]
    public async Task FormatTrace_RendersEveryPhaseWithOffsetAndDelta()
    {
        IReadOnlyList<string> lines = StartupProbe.FormatTrace(
        [
            new StartupProbe.Phase("process-entry", 0, 12),
            new StartupProbe.Phase("arg-parse", 14.5, 2.5),
        ]);

        await Assert.That(lines.Count).IsEqualTo(2);
        await Assert.That(lines[0]).IsEqualTo("startup trace: phase=process-entry offset_ms=0.0 delta_ms=12.0");
        await Assert.That(lines[1]).IsEqualTo("startup trace: phase=arg-parse offset_ms=14.5 delta_ms=2.5");
    }

    [Test]
    public async Task ClassifyBudget_AppliesPerCommandTimeAndPeakRssBounds()
    {
        await Assert.That(StartupProbe.ClassifyBudget(
                "version", StartupProbe.VersionMaxTotalMs, StartupProbe.VersionMaxPeakRssBytes))
            .IsEqualTo(StartupProbe.BudgetVerdict.WithinBudget);
        await Assert.That(StartupProbe.ClassifyBudget(
                "version", StartupProbe.VersionMaxTotalMs + 1, 0))
            .IsEqualTo(StartupProbe.BudgetVerdict.OverBudget);
        await Assert.That(StartupProbe.ClassifyBudget(
                "version", 0, StartupProbe.VersionMaxPeakRssBytes + 1))
            .IsEqualTo(StartupProbe.BudgetVerdict.OverBudget);

        await Assert.That(StartupProbe.ClassifyBudget(
                "providers", StartupProbe.ProvidersMaxTotalMs, StartupProbe.ProvidersMaxPeakRssBytes))
            .IsEqualTo(StartupProbe.BudgetVerdict.WithinBudget);
        await Assert.That(StartupProbe.ClassifyBudget(
                "providers", StartupProbe.ProvidersMaxTotalMs + 1, 0))
            .IsEqualTo(StartupProbe.BudgetVerdict.OverBudget);

        await Assert.That(StartupProbe.ClassifyBudget(
                "serve", StartupProbe.HostMaxTotalMs, StartupProbe.HostMaxPeakRssBytes))
            .IsEqualTo(StartupProbe.BudgetVerdict.WithinBudget);
        await Assert.That(StartupProbe.ClassifyBudget(
                "attach", StartupProbe.HostMaxTotalMs + 1, 0))
            .IsEqualTo(StartupProbe.BudgetVerdict.OverBudget);
        await Assert.That(StartupProbe.ClassifyBudget(
                "serve", 0, StartupProbe.HostMaxPeakRssBytes + 1))
            .IsEqualTo(StartupProbe.BudgetVerdict.OverBudget);
    }

    [Test]
    public async Task FormatSummary_MarksAnOverBudgetStartup()
    {
        string summary = StartupProbe.FormatSummary(
            Report("serve", StartupProbe.HostMaxTotalMs + 1, 50 * 1024 * 1024));

        await Assert.That(summary).Contains("budget=over");
    }

    [Test]
    public async Task SummaryLogLevel_IsInfoOnlyWhenTraceIsEnabled()
    {
        await Assert.That(StartupProbe.SummaryLogLevel(traceEnabled: true))
            .IsEqualTo(LogLevel.Information);
        await Assert.That(StartupProbe.SummaryLogLevel(traceEnabled: false))
            .IsEqualTo(LogLevel.Debug);
    }

    [Test]
    public async Task IsTraceEnabled_AcceptsOnlyTruthyStrings()
    {
        await Assert.That(StartupProbe.IsTraceEnabled("1")).IsTrue();
        await Assert.That(StartupProbe.IsTraceEnabled("true")).IsTrue();
        await Assert.That(StartupProbe.IsTraceEnabled("TRUE")).IsTrue();
        await Assert.That(StartupProbe.IsTraceEnabled("yes")).IsTrue();
        await Assert.That(StartupProbe.IsTraceEnabled(null)).IsFalse();
        await Assert.That(StartupProbe.IsTraceEnabled("0")).IsFalse();
        await Assert.That(StartupProbe.IsTraceEnabled("false")).IsFalse();
        await Assert.That(StartupProbe.IsTraceEnabled("")).IsFalse();
    }

    [Test]
    public async Task CreateLeanBuilder_ReadsEnvironmentConfiguration_AndIgnoresPositionalArgs()
    {
        string envKey = "HARBOR_STARTUP_TEST_" + Guid.NewGuid().ToString("N");
        string? previous = Environment.GetEnvironmentVariable(envKey);
        Environment.SetEnvironmentVariable(envKey, "from-env");
        try
        {
            var builder = Harbor.App.Cli.Hosting.HostBuilder.CreateLeanBuilder(
                ["ask", "hello world", "--model", "example/model"]);

            await Assert.That(builder.Configuration[envKey]).IsEqualTo("from-env");
        }
        finally
        {
            Environment.SetEnvironmentVariable(envKey, previous);
        }
    }

    [Test]
    public async Task CreateLeanBuilder_RegistersNoFileOrJsonConfigurationSources()
    {
        var builder = Harbor.App.Cli.Hosting.HostBuilder.CreateLeanBuilder(
            ["ask", "hello world"]);

        var unexpected = new List<string>();
        bool hasEnvironment = false;
        foreach (IConfigurationSource source in builder.Configuration.Sources)
        {
            string typeName = source.GetType().FullName ?? source.GetType().Name;
            if (typeName.Contains("EnvironmentVariables", StringComparison.Ordinal))
            {
                hasEnvironment = true;
            }
            else if (typeName.Contains("MemoryConfiguration", StringComparison.Ordinal))
            {
                // HostApplicationBuilder seeds its default in-memory host config
                // source; it reads no files and installs no watcher.
            }
            else
            {
                unexpected.Add(typeName);
            }
        }

        await Assert.That(hasEnvironment).IsTrue();
        await Assert.That(unexpected).IsEmpty();
    }
}
