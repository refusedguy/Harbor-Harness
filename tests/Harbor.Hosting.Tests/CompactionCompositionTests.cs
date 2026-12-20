using Harbor.Abstractions.Sessions;
using Harbor.Application.Sessions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using TUnit.Assertions;

namespace Harbor.Hosting.Tests;

/// <summary>
///     The CommonConfig compaction knobs must reach the singleton tracker and
///     compaction service; before this wiring they were read by nobody and the
///     defaults always won.
/// </summary>
[NotInParallel("hosting")]
public sealed class CompactionCompositionTests
{
    [Test]
    public async Task AddHarbor_WiresCompactionConfig_IntoServiceAndTracker()
    {
        string dir = Path.Combine(
            Path.GetTempPath(), "harbor-compaction-config-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            await File.WriteAllTextAsync(
                Path.Combine(dir, "config.json"),
                """
                {
                  "compactionReserveTokens": 4096,
                  "compactionKeepRecentTokens": 8192,
                  "compactionTailTurns": 5
                }
                """);

            var services = new ServiceCollection();
            services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
            services.AddHarbor(new HarborComposeOptions
            {
                HarborDir = dir,
                DefaultStorageBackend = "memory",
                DefaultTuiRenderer = "plain",
            });
            using ServiceProvider sp = services.BuildServiceProvider();

            var tracker = (TokenTracker)sp.GetRequiredService<ITokenTracker>();
            var service = (CompactionService)sp.GetRequiredService<ICompactionService>();

            await Assert.That(tracker.ReserveTokens).IsEqualTo(4096);
            await Assert.That(service.KeepRecentTokens).IsEqualTo(8192);
            await Assert.That(service.TailTurns).IsEqualTo(5);
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }
}
