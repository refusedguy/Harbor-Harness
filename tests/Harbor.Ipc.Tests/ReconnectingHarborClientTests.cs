using CSharpFunctionalExtensions;
using Harbor.Abstractions.Models;
using Harbor.Ipc.Protocol;
using Microsoft.Extensions.Logging.Abstractions;

namespace Harbor.Ipc.Tests;

/// <summary>
///     I2: the reconnect decorator moved into <c>Harbor.Ipc.Client</c>,
///     implements <see cref="IHarborConnection" /> with the shared status DTO,
///     forwards the I2 role operations and keeps history-cache invalidation.
/// </summary>
[NotInParallel("ipc")]
public class ReconnectingHarborClientTests
{
    [Test]
    [Timeout(30_000)]
    public async Task ConnectionStateEvents_UseConnectionStatus_AndRetryPathConnects()
    {
        var inner = new StubHarborClient();
        await using var client = new ReconnectingHarborClient(
            inner, NullLogger.Instance, TimeSpan.FromMilliseconds(5));
        var statuses = new List<ConnectionStatus>();
        client.ConnectionStateChanged += (_, args) => statuses.Add(args.Status);

        client.BeginConnecting();
        await Assert.That(client.ConnectionState.Phase).IsEqualTo(ConnectionPhase.Reconnecting);
        await Assert.That(client.ConnectionState.Attempt).IsEqualTo(1);
        await Assert.That(client.ConnectionState.RetryAt).IsNotNull();

        await client.ConnectWithRetryAsync();
        await Assert.That(client.ConnectionState).IsEqualTo(ConnectionStatus.Connected);
        await Assert.That(statuses.Any(s => s.Phase == ConnectionPhase.Reconnecting && s.Attempt == 1)).IsTrue();
        await Assert.That(statuses[^1]).IsEqualTo(ConnectionStatus.Connected);
    }

    [Test]
    public async Task HandshakeAndLastSequence_AreDelegatedToInner()
    {
        var inner = new StubHarborClient
        {
            Handshake = new DaemonHandshakeInfo(42, "1.2.3", 12345, HarborProtocol.CurrentVersion,
                [HarborProtocol.EventsStream]),
            LastSequence = 77UL,
        };
        await using var client = new ReconnectingHarborClient(inner, NullLogger.Instance);

        await Assert.That(client.Handshake).IsEqualTo(inner.Handshake);
        await Assert.That(client.LastSequence).IsEqualTo(77UL);
    }

    [Test]
    public async Task NewRoleOperations_AreForwarded()
    {
        var inner = new StubHarborClient();
        await using var client = new ReconnectingHarborClient(inner, NullLogger.Instance);

        Result<SessionBinding> bind = await client.BindSessionAsync("s1", "code");
        await Assert.That(bind.IsSuccess).IsTrue();
        await Assert.That(bind.Value.SessionId).IsEqualTo("s1");
        await Assert.That(inner.BindCalls).IsEqualTo(1);

        Result steer = await client.SteerAsync("s1", "focus");
        await Assert.That(steer.IsSuccess).IsTrue();
        await Assert.That(inner.SteerCalls).IsEqualTo(1);
        await Assert.That(inner.Steers.Single()).IsEqualTo("s1:focus");

        Result<SessionPage> page = await client.ListSessionsPageAsync(new SessionListQuery());
        await Assert.That(page.IsSuccess).IsTrue();

        Result<HarborSettings> settings = await client.GetSettingsAsync();
        await Assert.That(settings.IsSuccess).IsTrue();
        await Assert.That(inner.SettingsCalls).IsEqualTo(1);

        Result<PanelDataResult> panel = await client.QueryPanelDataAsync(
            new PanelDataQuery(PanelDataKind.Diagnostics));
        await Assert.That(panel.IsSuccess).IsTrue();
        await Assert.That(inner.PanelCalls).IsEqualTo(1);

        const string secret = "sk-reconnecting-secret-123456";
        Result<ProviderAuthStatusInfo> set = await client.SetProviderApiKeyAsync("openrouter", secret);
        await Assert.That(set.IsSuccess).IsTrue();
        await Assert.That(inner.SetProviderKeys.Single()).IsEqualTo("openrouter");
        await Assert.That(set.Value.ToString()).DoesNotContain(secret);

        var approval = new ApprovalReply("s1", "a1", "inv-1", 1, Approved: true, PersistDecision: false);
        Result<InteractionReplyResult> approvalReply = await client.RespondApprovalAsync(approval);
        await Assert.That(approvalReply.IsSuccess).IsTrue();
        await Assert.That(inner.ApprovalReplies.Single()).IsEqualTo(approval);

        var question = new QuestionReply("s1", "q1", [new QuestionReplyAnswer("approach", ["A"], null)]);
        Result<InteractionReplyResult> questionReply = await client.RespondQuestionAsync(question);
        await Assert.That(questionReply.IsSuccess).IsTrue();
        await Assert.That(inner.QuestionReplies.Single()).IsEqualTo(question);
    }

    [Test]
    public async Task Disconnect_InvalidatesHistoryCache_AndTracksDisconnectedState()
    {
        var inner = new StubHarborClient();
        await using var client = new ReconnectingHarborClient(inner, NullLogger.Instance);

        Result<IReadOnlyList<AgentMessage>> messages = await client.GetMessagesAsync("s1");
        await Assert.That(messages.IsSuccess).IsTrue();
        await Assert.That(client.GetCachedHistory("s1").HasValue).IsTrue();
        long generation = client.HistoryGeneration;

        await client.DisconnectAsync();
        await Assert.That(client.GetCachedHistory("s1").HasNoValue).IsTrue();
        await Assert.That(client.HistoryGeneration).IsGreaterThan(generation);
        await Assert.That(client.ConnectionState.Phase).IsEqualTo(ConnectionPhase.Disconnected);

        await client.ConnectAsync();
        await Assert.That(client.ConnectionState).IsEqualTo(ConnectionStatus.Connected);
    }

    [Test]
    [Timeout(30_000)]
    public async Task EventSubscription_ForwardsSinceSequence()
    {
        var inner = new StubHarborClient();
        await using var client = new ReconnectingHarborClient(
            inner, NullLogger.Instance, TimeSpan.FromMilliseconds(5));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var received = new List<HarborEvent>();
        Task pump = Task.Run(async () =>
        {
            try
            {
                await foreach (HarborEvent evt in client.SubscribeToEventsAsync(cts.Token, sinceSequence: 7))
                {
                    received.Add(evt);
                    if (received.Count == 1)
                    {
                        cts.Cancel();
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
        });

        await inner.WaitForSubscriptionAsync(1, TimeSpan.FromSeconds(5));
        await inner.PublishEventAsync(new HarborEvent.TurnStart(1));
        await pump.WaitAsync(TimeSpan.FromSeconds(5));

        await Assert.That(received.Count).IsEqualTo(1);
        await Assert.That(inner.LastSinceSequence).IsEqualTo(7UL);
    }
}
