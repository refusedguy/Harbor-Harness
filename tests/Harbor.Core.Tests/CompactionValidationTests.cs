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
using TestSessionContext = Harbor.TestKit.TestSessionContext;

namespace Harbor.Core.Tests;

/// <summary>
///     A structurally truncated summary is retried once before refusing, so a
///     transient bad reply does not engage the sticky truncation fallback.
/// </summary>
public sealed class CompactionValidationTests : CompactionTestBase
{
    private const string TruncatedReply = "## Progress\n```csharp\nvar x = 1;";
    private const string ValidReply = "## Goal\nShip it.";

    [Test]
    public async Task CompactAsync_FirstReplyTruncated_RetriesAndSucceeds()
    {
        var client = new ScriptedSummaryClient(TruncatedReply, ValidReply);
        var svc = CreateService(client, keepRecentTokens: 60);

        var result = await svc.CompactAsync("session-1", SixMessageHistory(), TestModel());

        await Assert.That(result.IsSuccess).IsTrue();
        await Assert.That(client.Calls).IsEqualTo(2);
        await Assert.That(result.Value.Summary).IsEqualTo(ValidReply);
    }

    [Test]
    public async Task CompactAsync_AlwaysTruncated_RefusesAfterOneRetry()
    {
        var client = new ScriptedSummaryClient(TruncatedReply, TruncatedReply);
        var svc = CreateService(client, keepRecentTokens: 60);

        var result = await svc.CompactAsync("session-1", SixMessageHistory(), TestModel());

        await Assert.That(result.IsFailure).IsTrue();
        await Assert.That(result.Error).Contains("Compaction refused");
        await Assert.That(client.Calls).IsEqualTo(2);
    }

    [Test]
    public async Task CompactionBehavior_FirstReplyTruncatedThenValid_DoesNotEngageFallback()
    {
        var client = new ScriptedSummaryClient(TruncatedReply, ValidReply);
        var svc = CreateService(client, keepRecentTokens: 60);
        var session = new TestSessionContext(
            Session.Create("/tmp/harbor-validation", "code", "test", "test-model"),
            SixMessageHistory());
        var bus = new FakeEventBus();
        var behavior = new CompactionBehavior(
            svc, new ForcedCompactTracker(new TokenTracker()), bus,
            NullMetrics.Instance, NullLogger.Instance);

        CompactionOutcome outcome = await behavior.BeforeTurnAsync(
            session, session.Messages, TestModel(), truncationFallback: false, CancellationToken.None);

        await Assert.That(outcome.TruncationFallback).IsFalse();
        await Assert.That(client.Calls).IsEqualTo(2);
        await Assert.That(session.Messages.OfType<AssistantMessage>().Any(m => m.IsSummary)).IsTrue();
        await Assert.That(bus.Events.OfType<CompactionCompletedEvent>().Count()).IsEqualTo(1);
        await Assert.That(bus.Events.OfType<CompactionFailedEvent>()).IsEmpty();
    }

    private sealed class ScriptedSummaryClient : ILlmClient
    {
        private readonly Queue<string> _replies;

        public ScriptedSummaryClient(params string[] replies)
        {
            _replies = new Queue<string>(replies);
        }

        public int Calls { get; private set; }

        public ProviderId ProviderId => ProviderId.Create("test");

        public async IAsyncEnumerable<LlmEvent> StreamAsync(
            LlmRequest request,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Calls++;
            string reply = _replies.Count > 0 ? _replies.Dequeue() : string.Empty;
            yield return TestEvents.TextDelta("0", reply);
            await Task.Yield();
            yield return TestEvents.StepFinish(usage: new Usage(1, 1));
        }

        public Task<Result<IReadOnlyList<ModelInfo>>> GetModelsAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(Result.Success<IReadOnlyList<ModelInfo>>([TestModel()]));
    }
}
