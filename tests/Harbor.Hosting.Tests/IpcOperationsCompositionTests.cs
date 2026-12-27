using System.Reflection;
using Harbor.Abstractions.Permissions;
using Harbor.Application.Interaction;
using Harbor.Application.Permissions;
using Harbor.Ipc.Operations;
using Harbor.Ipc.Protocol;
using Harbor.TestKit;
using Microsoft.Extensions.DependencyInjection;

namespace Harbor.Hosting.Tests;

/// <summary>
///     ADR-088 I2/I3: the composition root registers one shared daemon
///     operations singleton and one shared interaction broker for the IPC
///     server handlers and the in-process client.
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

    [Test]
    public async Task AddHarbor_RegistersSharedInteractionBroker_AttachedAsFallback()
    {
        string dir = Path.Combine(
            Path.GetTempPath(), "harbor-ipc-interactions-" + Guid.NewGuid().ToString("N"));
        try
        {
            using ServiceProvider sp = EnvScope.With("HARBOR_MODE", "inprocess", () =>
                CompositionFixtures.Compose(new HarborComposeOptions
                {
                    HarborDir = dir,
                    DefaultStorageBackend = "memory",
                    DefaultTuiRenderer = "plain",
                }));

            InteractionBroker first = sp.GetRequiredService<InteractionBroker>();
            InteractionBroker second = sp.GetRequiredService<InteractionBroker>();
            await Assert.That(second).IsSameReferenceAs(first);

            await Assert.That(HarborProtocol.SupportedCapabilities).Contains(HarborProtocol.Interactions);

            var permissions = (PermissionService)sp.GetRequiredService<IPermissionService>();
            FieldInfo? fallbackAsker = typeof(PermissionService).GetField(
                "_fallbackAsker",
                BindingFlags.Instance | BindingFlags.NonPublic);
            await Assert.That(fallbackAsker?.GetValue(permissions)).IsNotNull()
                .Because("the broker must register as the fallback asker on PermissionService");

            var questions = sp.GetRequiredService<UserQuestionService>();
            FieldInfo? fallbackPresenter = typeof(UserQuestionService).GetField(
                "_fallbackPresenter",
                BindingFlags.Instance | BindingFlags.NonPublic);
            await Assert.That(fallbackPresenter?.GetValue(questions)).IsNotNull()
                .Because("the broker must register as the fallback presenter on UserQuestionService");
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
