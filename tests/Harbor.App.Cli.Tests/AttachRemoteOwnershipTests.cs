using Harbor.App.Cli.Commands;
using TUnit.Assertions;
using TUnit.Core;

namespace Harbor.App.Cli.Tests;

/// <summary>
///     WP10d: the attach remote types own their values after the runtime split:
///     reconnect status and its event args carry the same countdown state.
/// </summary>
public sealed class AttachRemoteOwnershipTests
{
    [Test]
    public async Task ReconnectStatusEventArgs_CarriesStatusValue()
    {
        long deadline = Environment.TickCount64 + 5_000;
        var status = new ReconnectStatus(ReconnectPhase.Reconnecting, 3, deadline);
        var args = new ReconnectStatusEventArgs(status);

        await Assert.That(args.Status).IsEqualTo(status);
        await Assert.That(args.Status.IsReconnecting).IsTrue();
        await Assert.That(args.Status.SecondsRemaining(deadline + 1_000)).IsEqualTo(0);
    }
}
