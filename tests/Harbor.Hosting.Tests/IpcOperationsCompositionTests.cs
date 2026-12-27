using Harbor.Ipc.Operations;
using Harbor.TestKit;
using Microsoft.Extensions.DependencyInjection;

namespace Harbor.Hosting.Tests;

/// <summary>
///     ADR-088 I2: the composition root registers one shared daemon operations
///     singleton for the IPC server handlers and the in-process client.
/// </summary>
[NotInParallel("hosting")]
public sealed class IpcOperationsCompositionTests
{
    [Test]
    public async Task AddHarbor_RegistersSharedIpcOperationsSingleton()
    {
        string dir = Path.Combine(
            Path.GetTempPath(), "harbor-ipc-operations-" + Guid.NewGuid().ToString("N"));
        try
        {
            using ServiceProvider sp = EnvScope.With("HARBOR_MODE", "inprocess", () =>
                CompositionFixtures.Compose(new HarborComposeOptions
                {
                    HarborDir = dir,
                    DefaultStorageBackend = "memory",
                    DefaultTuiRenderer = "plain",
                }));

            HarborDaemonOperations first = sp.GetRequiredService<HarborDaemonOperations>();
            HarborDaemonOperations second = sp.GetRequiredService<HarborDaemonOperations>();
            await Assert.That(second).IsSameReferenceAs(first);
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
