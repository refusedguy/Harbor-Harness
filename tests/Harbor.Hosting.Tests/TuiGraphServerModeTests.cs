using Harbor.Abstractions.Git;
using Harbor.Abstractions.Providers;
using Harbor.Hosting.Rendering;
using Harbor.Terminal.Abstractions;
using Harbor.TestKit;
using Microsoft.Extensions.DependencyInjection;

using Harbor.Ui.App.State;
namespace Harbor.Hosting.Tests;

/// <summary>
///     A headless IPC server (<c>harbor serve</c>) never renders a TUI, so
///     its container must not register the renderer/store/file-tree graph.
///     In-process hosts keep every TUI registration unchanged.
/// </summary>
[NotInParallel("hosting")]
public class TuiGraphServerModeTests
{
    private static string TempHarborDir() =>
        Path.Combine(Path.GetTempPath(), "harbor-hosting-tui-server-tests", Guid.NewGuid().ToString("N"));

    private static ServiceProvider Compose() => CompositionFixtures.Compose(new HarborComposeOptions
    {
        HarborDir = TempHarborDir(),
        DefaultStorageBackend = "memory",
        DefaultTuiRenderer = "plain",
    });

    [Test]
    public async Task IpcServer_SkipsTheTuiGraph()
    {
        await EnvScope.WithAsync("HARBOR_MODE", "ipc-server", async () =>
        {
            await EnvScope.WithAsync("HARBOR_STORAGE", null, async () =>
            {
                await EnvScope.WithAsync("HARBOR_TUI", null, async () =>
                {
                    await using var sp = Compose();

                    await Assert.That(sp.GetService<ITuiRenderer>()).IsNull();
                    await Assert.That(sp.GetService<HarborUiStore>()).IsNull();
                    await Assert.That(sp.GetService<IRendererPipeline>()).IsNull();
                    await Assert.That(sp.GetService<IGitQuery>()).IsNull();
                    await Assert.That(sp.GetService<IProviderRegistry>()).IsNotNull();
                });
            });
        });
    }

    [Test]
    public async Task InProcess_StillRegistersTheTuiGraph()
    {
        await EnvScope.WithAsync("HARBOR_MODE", "inprocess", async () =>
        {
            await EnvScope.WithAsync("HARBOR_STORAGE", null, async () =>
            {
                await EnvScope.WithAsync("HARBOR_TUI", "plain", async () =>
                {
                    await using var sp = Compose();

                    await Assert.That(sp.GetService<ITuiRenderer>()).IsNotNull();
                    await Assert.That(sp.GetService<HarborUiStore>()).IsNotNull();
                    await Assert.That(sp.GetService<IRendererPipeline>()).IsNotNull();
                    await Assert.That(sp.GetService<IGitQuery>()).IsNotNull();
                });
            });
        });
    }
}
