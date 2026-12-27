using Harbor.TestKit;
using System.Runtime.CompilerServices;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Providers;
using Harbor.Abstractions.Sessions;
using Harbor.Application.Sessions;
using Harbor.Registries.Providers;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Harbor.Core.Tests;

/// <summary>
///     Shared fixture for the compaction suites: the summarization request is
///     always driven through a <see cref="CompactionService" /> that talks to a
///     scripted client, against a model with a huge context window so
///     ShouldCompact-style budgeting never interferes.
///     <para>
///         What varies between the suites is WHICH client is scripted (a
///         summarizer, a silent one, a hanging one) and WHAT the service is
///         configured with (the secondary model, the keep-recent budget) —
///         so that is what this base parameterises. The model, the message
///         factories, the history and the capturing client are the invariant,
///         and they live here once.
///     </para>
///     <para>
///         Why this base lives in the test project and NOT in
///         <c>Harbor.TestKit</c>: it composes
///         <c>Harbor.Application.Sessions.CompactionService</c> and
///         <c>Harbor.Registries.Providers.ProviderRegistry</c>, and a
///         TestKit-hosted base would push the registries assembly into the
///         closure of every TestKit consumer — the epic's rule 3 forbids
///         exactly that. A base class in one test project referenced by
///         another would be worse still: a cycle.
///     </para>
/// </summary>
public abstract class CompactionTestBase
{
    /// <summary>
    ///     The model every suite compacts against: a huge context window, so
    ///     the head cut is deterministic and nothing else interferes.
    /// </summary>
    protected internal static ModelInfo TestModel(
        string id = "test-model",
        string provider = "test",
        string displayName = "Test Model") =>
        new(id, provider, displayName, 1_000_000, 1_024, false, false, true, Pricing.Unknown, "openai");

    /// <summary>The passed model with a huge window so ShouldCompact-style budgeting never interferes.</summary>
    protected static ModelInfo HugeWindow(ModelInfo source) => source with { ContextWindow = 1_000_000 };

    protected static UserMessage User(string content) => new(
        Guid.NewGuid().ToString("N"),
        "session-1",
        DateTimeOffset.UtcNow,
        content,
        "code",
        "test-model");

    protected static AssistantMessage Assistant(string text) => new(
        Guid.NewGuid().ToString("N"),
        "session-1",
        DateTimeOffset.UtcNow,
        new[] { new TextPart(text) },
        StopReason.Stop,
        new Usage(0, 0),
        "test-model");

    /// <summary>Six-message history large enough for a deterministic head cut.</summary>
    protected static List<AgentMessage> SixMessageHistory() =>
    [
        User("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"),
        Assistant("bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"),
        User("cccccccccccccccccccccccccccccccccccccccc"),
        Assistant("dddddddddddddddddddddddddddddddddddd"),
        User("eeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeee"),
        Assistant("ffffffffffffffffffffffffffffffffffff")
    ];

    /// <summary>
    ///     A compaction service over the registered providers, with the
    ///     configuration each suite varies made explicit. A null
    ///     <paramref name="client" /> registers no provider at all — the shape
    ///     the constructor-only (#1582) tests need.
    /// </summary>
    protected static CompactionService CreateService(
        ILlmClient? client = null,
        string? secondaryModel = null,
        int keepRecentTokens = 500,
        int tailTurns = 0,
        (string Provider, ILlmClient Client)? extraProvider = null,
        ILogger<CompactionService>? logger = null)
    {
        var providers = new ProviderRegistry();
        if (client is not null)
        {
            providers.Register(ProviderId.Create("test"), () => client!);
        }

        if (extraProvider is { } extra)
        {
            providers.Register(ProviderId.Create(extra.Provider), () => extra.Client);
        }

        return new CompactionService(
            new TokenTracker(),
            providers,
            logger ?? NullLogger<CompactionService>.Instance,
            secondaryModel,
            keepRecentTokens: keepRecentTokens,
            tailTurns: tailTurns);
    }
    /// <summary>
    ///     A tracker that delegates estimates to a real tracker but always says
    ///     "compact". Lets a behavior test drive the real cut-point and
    ///     summarizer paths without sizing a model window around the fixture.
    /// </summary>
    protected sealed class ForcedCompactTracker(ITokenTracker inner) : ITokenTracker
    {
        public void RecordTurnUsage(Usage usage) => inner.RecordTurnUsage(usage);

        public void RecordAppendedMessage(AgentMessage message) => inner.RecordAppendedMessage(message);

        public void RecordUpdatedMessage(AgentMessage message) => inner.RecordUpdatedMessage(message);

        public int Estimate(string text) => inner.Estimate(text);

        public int EstimateMessage(AgentMessage message) => inner.EstimateMessage(message);

        public int EstimateTokens(IReadOnlyList<AgentMessage> messages) => inner.EstimateTokens(messages);

        public bool ShouldCompact(IReadOnlyList<AgentMessage> messages, ModelInfo model) => true;

        public TokenStats GetStats() => inner.GetStats();
    }

    /// <summary>Capturing client bound to a fixed provider id and catalog.</summary>
    protected sealed class CapturingLlmClient(
        string summary,
        ModelInfo[] catalog,
        bool failFirstCatalog = false) : ILlmClient
    {
        private int _catalogCalls;

        public List<LlmRequest> Requests { get; } = [];

        public int CatalogCalls => Volatile.Read(ref _catalogCalls);

        public ProviderId ProviderId { get; init; } = ProviderId.Create("test");

        public async IAsyncEnumerable<LlmEvent> StreamAsync(
            LlmRequest request,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            yield return TestEvents.TextDelta("0", summary);
            await Task.Delay(1, cancellationToken).ConfigureAwait(false);
            yield return TestEvents.StepFinish(usage: new Usage(0, summary.Length / 4));
        }

        public Task<Result<IReadOnlyList<ModelInfo>>> GetModelsAsync(CancellationToken cancellationToken = default)
        {
            int call = Interlocked.Increment(ref _catalogCalls);
            if (failFirstCatalog && call == 1)
            {
                return Task.FromResult(Result.Failure<IReadOnlyList<ModelInfo>>("catalog outage"));
            }

            return Task.FromResult(Result.Success<IReadOnlyList<ModelInfo>>(catalog));
        }
    }
}
