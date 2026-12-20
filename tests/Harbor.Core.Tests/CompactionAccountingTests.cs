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
using Harbor.Registries.Providers;
using Harbor.TestKit;
using Microsoft.Extensions.Logging.Abstractions;
using TUnit.Assertions;
using TestSessionContext = Harbor.TestKit.TestSessionContext;

namespace Harbor.Core.Tests;

/// <summary>
///     Summary spend and the summary append must reach the token tracker:
///     the summarizer call is real provider spend, and the summary message is
///     a real history append.
/// </summary>
public sealed class CompactionAccountingTests : CompactionTestBase
{
    [Test]
    public async Task CompactAsync_RecordsSummaryUsageInTokenTracker()
    {
        var tracker = new RecordingTokenTracker();
        var client = new UsageSummaryClient(new Usage(123, 45));
        var providers = new ProviderRegistry();
        providers.Register(ProviderId.Create("test"), () => client);
        var svc = new CompactionService(
            tracker, providers, NullLogger<CompactionService>.Instance,
            keepRecentTokens: 60, tailTurns: 0);

        var result = await svc.CompactAsync("session-1", SixMessageHistory(), TestModel());

        await Assert.That(result.IsSuccess).IsTrue();
        await Assert.That(tracker.Usages.Count).IsEqualTo(1);
        await Assert.That(tracker.Usages[0].InputTokens).IsEqualTo(123);
        await Assert.That(tracker.Usages[0].OutputTokens).IsEqualTo(45);
        await Assert.That(tracker.GetStats().TotalInputTokens).IsEqualTo(123);
        await Assert.That(tracker.GetStats().TotalOutputTokens).IsEqualTo(45);
    }

    [Test]
    public async Task CompactionBehavior_RecordsSummaryAppendInTokenTracker()
    {
        var tracker = new RecordingTokenTracker();
        var client = new UsageSummaryClient(new Usage(10, 5));
        var providers = new ProviderRegistry();
        providers.Register(ProviderId.Create("test"), () => client);
        var service = new CompactionService(
            tracker, providers, NullLogger<CompactionService>.Instance,
            keepRecentTokens: 60, tailTurns: 0);
        var session = new TestSessionContext(
            Session.Create("/tmp/harbor-accounting", "code", "test", "test-model"),
            SixMessageHistory());
        var bus = new FakeEventBus();
        var behavior = new CompactionBehavior(
            service, new ForcedCompactTracker(tracker), bus,
            NullMetrics.Instance, NullLogger.Instance);

        CompactionOutcome outcome = await behavior.BeforeTurnAsync(
            session, session.Messages, TestModel(), truncationFallback: false, CancellationToken.None);

        await Assert.That(outcome.TruncationFallback).IsFalse();
        await Assert.That(tracker.Appended.Count).IsEqualTo(1);
        await Assert.That(tracker.Appended[0]).IsTypeOf<AssistantMessage>();
        await Assert.That(((AssistantMessage)tracker.Appended[0]).IsSummary).IsTrue();
        await Assert.That(tracker.Usages.Count).IsEqualTo(1);
    }

    private sealed class UsageSummaryClient(Usage usage) : ILlmClient
    {
        public ProviderId ProviderId => ProviderId.Create("test");

        public async IAsyncEnumerable<LlmEvent> StreamAsync(
            LlmRequest request,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            yield return TestEvents.TextDelta("0", "summary text");
            await Task.Yield();
            yield return TestEvents.StepFinish(usage: usage);
        }

        public Task<Result<IReadOnlyList<ModelInfo>>> GetModelsAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(Result.Success<IReadOnlyList<ModelInfo>>([TestModel()]));
    }

    private sealed class RecordingTokenTracker : ITokenTracker
    {
        private readonly TokenTracker _inner = new();

        public List<AgentMessage> Appended { get; } = [];

        public List<Usage> Usages { get; } = [];

        public void RecordTurnUsage(Usage usage)
        {
            Usages.Add(usage);
            _inner.RecordTurnUsage(usage);
        }

        public void RecordAppendedMessage(AgentMessage message)
        {
            Appended.Add(message);
            _inner.RecordAppendedMessage(message);
        }

        public void RecordUpdatedMessage(AgentMessage message) => _inner.RecordUpdatedMessage(message);

        public int Estimate(string text) => _inner.Estimate(text);

        public int EstimateMessage(AgentMessage message) => _inner.EstimateMessage(message);

        public int EstimateTokens(IReadOnlyList<AgentMessage> messages) => _inner.EstimateTokens(messages);

        public bool ShouldCompact(IReadOnlyList<AgentMessage> messages, ModelInfo model) =>
            _inner.ShouldCompact(messages, model);

        public TokenStats GetStats() => _inner.GetStats();
    }
}
