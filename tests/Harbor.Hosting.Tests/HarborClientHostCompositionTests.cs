using Harbor.Ipc;
using Harbor.TestKit;
using Harbor.Ui.App.Client;
using Harbor.Ui.App.State;
using Microsoft.Extensions.DependencyInjection;

namespace Harbor.Hosting.Tests;

/// <summary>
///     ADR-088 S6: the composition root registers one HarborClientHost over
///     the active IHarborClient role facade and the shared HarborUiStore.
/// </summary>
[NotInParallel("hosting")]
public sealed class HarborClientHostCompositionTests
{
    [Test]
    public async Task AddHarbor_RegistersHarborClientHost_OverClientAndSharedStore()
    {
        string dir = Path.Combine(
            Path.GetTempPath(), "harbor-client-host-" + Guid.NewGuid().ToString("N"));
        try
        {
            await using ServiceProvider sp = EnvScope.With("HARBOR_MODE", "inprocess", () =>
                CompositionFixtures.Compose(new HarborComposeOptions
                {
                    HarborDir = dir,
                    DefaultStorageBackend = "memory",
                    DefaultTuiRenderer = "plain",
                }));

            HarborClientHost host = sp.GetRequiredService<HarborClientHost>();
            await Assert.That(sp.GetRequiredService<HarborClientHost>()).IsSameReferenceAs(host);
            await Assert.That(host.Client).IsSameReferenceAs(sp.GetRequiredService<IHarborClient>());
            await Assert.That(host.Store).IsSameReferenceAs(sp.GetRequiredService<HarborUiStore>());
            await Assert.That(host.Connection).IsNotNull();
            await Assert.That(host.Run).IsNotNull();
            await Assert.That(host.Sessions).IsNotNull();
            await Assert.That(host.Interactions).IsNotNull();
            await Assert.That(host.Queue).IsNotNull();
            await Assert.That(host.CostAlerts).IsNotNull();
        }
        finally
        {
            try
            {
                Directory.Delete(dir, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
