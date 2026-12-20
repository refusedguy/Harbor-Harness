using System.Runtime.CompilerServices;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Providers;
using Harbor.Abstractions.Sessions;
using Harbor.Application.Agents.Pipeline;
using Harbor.Application.Sessions;
using Harbor.Diagnostics;
using Harbor.TestKit;
using Microsoft.Extensions.Logging.Abstractions;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using FakeLlmClientBase = Harbor.TestKit.Generated.FakeLlmClient; // #1769: generated double
using TestSessionContext = Harbor.TestKit.TestSessionContext; // TUnit.Core has a same-named type

namespace Harbor.Core.Tests;

/// <summary>
///     F17/F19 (deep2-core): compaction error paths.
///     F17 — an Esc during LLM summarisation must fail as "cancelled", never as a
///     generic compaction failure (which made the loop engage destructive
///     truncation fallback). F19 — a silent summarizer must not persist an EMPTY
///     summary anchor that silently discards the entire compressed history.
/// </summary>
public class CompactionErrorPathTests : CompactionTestBase
{
    private static List<AgentMessage> FourLongMessages() =>
    [
        User("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"),
        Assistant("bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"),
        User("cccccccccccccccccccccccccccccccccccccccc"),
        Assistant("dddddddddddddddddddddddddddddddddddd")
    ];

    [Test]
    public async Task CompactAsync_SilentStreamNoDeltas_ReturnsFailureInsteadOfEmptyAnchor()
    {
        var svc = CreateService(new SilentLlmClient(), keepRecentTokens: 60);

        var result = await svc.CompactAsync("session-1", FourLongMessages(), TestModel());

        await Assert.That(result.IsFailure).IsTrue();
        await Assert.That(result.Error).Contains("empty summary");
    }

    /// <summary>
    ///     #3391: a real <see cref="CompactionService" /> classifies the raw
    ///     summarizer reply before it can become the session's anchor. Feed a
    ///     visibly truncated reply through the REAL consumer and assert the
    ///     observable outcome: CompactionFailedEvent, no summary message and
    ///     the truncation fallback engaged. Never a broken snapshot.
    /// </summary>
    [Test]
    public async Task CompactionBehavior_TruncatedSummary_RefusesSnapshotAndPublishesFailure()
    {
        var client = new CapturingLlmClient("## Progress\n```csharp\nStill editing the reader", [TestModel()]);
        var service = CreateService(client, keepRecentTokens: 60);
        var session = new TestSessionContext(
            Session.Create("/tmp/harbor-3391", "code", "test", "test-model"),
            FourLongMessages());
        var bus = new FakeEventBus();
        var behavior = new CompactionBehavior(
            service, new ForcedCompactTracker(new TokenTracker()), bus,
            NullMetrics.Instance, NullLogger.Instance);

        CompactionOutcome outcome = await behavior.BeforeTurnAsync(
            session, session.Messages, TestModel(), truncationFallback: false, CancellationToken.None);

        await Assert.That(client.Requests.Count).IsEqualTo(2)
            .Because("a truncated summary is retried once before refusing");
        await Assert.That(bus.Events.OfType<CompactionFailedEvent>()).Count().IsEqualTo(1);
        await Assert.That(bus.Events.OfType<CompactionCompletedEvent>()).IsEmpty();
        await Assert.That(session.Messages.OfType<AssistantMessage>().Any(m => m.IsSummary)).IsFalse();
        await Assert.That(outcome.TruncationFallback).IsTrue();
    }

    [Test]
    public async Task CompactAsync_CancelledDuringSummarization_FailsAsCancelledNotAsFailure()
    {
        var svc = CreateService(new HangingLlmClient(), keepRecentTokens: 60);
        using var cts = new CancellationTokenSource();

        Task<CSharpFunctionalExtensions.Result<CompactionResult>> pending =
            svc.CompactAsync("session-1", FourLongMessages(), TestModel(), cts.Token);
        cts.Cancel();

        CSharpFunctionalExtensions.Result<CompactionResult> result = await pending;

        await Assert.That(result.IsFailure).IsTrue();
        // The distinguishing marker: cancellation is reported as cancelled, so the
        // AgentLoop error branch can tell it apart from a real summarizer failure.
        await Assert.That(result.Error).Contains("cancelled");
        await Assert.That(result.Error).DoesNotContain("Compaction failed");
    }

    /// <summary>Streams nothing at all — no deltas, no error, no finish.</summary>
    private sealed class SilentLlmClient : FakeLlmClientBase
    {
        public SilentLlmClient()
        {
            ProviderId = ProviderId.Create("test");
            GetModelsAsyncResult = Result.Success<IReadOnlyList<ModelInfo>>([TestModel()]);
        }
    }

    /// <summary>Hangs until cancelled — mirrors a real in-flight summarisation.</summary>
    private sealed class HangingLlmClient : FakeLlmClientBase
    {
        public HangingLlmClient()
        {
            ProviderId = ProviderId.Create("test");
            GetModelsAsyncResult = Result.Success<IReadOnlyList<ModelInfo>>([TestModel()]);
        }

        public override async IAsyncEnumerable<LlmEvent> StreamAsync(
            LlmRequest request,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
            yield break;
        }
    }
}
