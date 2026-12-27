using Harbor.Ipc;
using Harbor.Ipc.Protocol;
using TUnit.Assertions;
using TUnit.Core;

namespace Harbor.App.Cli.Tests;

/// <summary>
///     WP10d / I2: the shared connection status and its event args carry the
///     reconnect state after <c>ReconnectingHarborClient</c> moved to
///     <c>Harbor.Ipc.Client</c>.
/// </summary>
public sealed class AttachRemoteOwnershipTests
{
    [Test]
    public async Task ConnectionStatusChangedEventArgs_CarriesConnectionStatus()
    {
        DateTimeOffset retryAt = DateTimeOffset.UtcNow.AddSeconds(5);
        var status = new ConnectionStatus(ConnectionPhase.Reconnecting, 3, retryAt, Sequence: 42);
        var args = new ConnectionStatusChangedEventArgs(status);

        await Assert.That(args.Status).IsEqualTo(status);
        await Assert.That(args.Status.IsReconnecting).IsTrue();
        await Assert.That(args.Status.Attempt).IsEqualTo(3);
        await Assert.That(args.Status.RetryAt).IsEqualTo(retryAt);
        await Assert.That(args.Status.Sequence).IsEqualTo(42UL);
        await Assert.That(new DaemonHandshakeInfo(1, "1.0", 0, HarborProtocol.CurrentVersion).ProtocolVersion)
            .IsEqualTo(HarborProtocol.CurrentVersion);
    }
}
