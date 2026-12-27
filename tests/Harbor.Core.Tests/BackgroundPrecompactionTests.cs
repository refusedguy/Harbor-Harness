using System.Runtime.CompilerServices;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Providers;
using Harbor.Abstractions.Sessions;
using Harbor.Application.Sessions;
using Harbor.Registries.Providers;
using Harbor.TestKit;
using Microsoft.Extensions.Logging.Abstractions;
using TUnit.Assertions;
using FakeLlmClientBase = Harbor.TestKit.Generated.FakeLlmClient;

namespace Harbor.Core.Tests;

/// <summary>
///     #2225 — background precompaction (opencode PRECOMPUTE_LEAD): a summary is
///     warmed while the window still has headroom, then reused by the next
///     <see cref="CompactionService.CompactAsync" /> of the same history without
///     paying for a second summarization.
/// </summary>
public class BackgroundPrecompactionTests
{
    private static ModelInfo Model(int contextWindow) => new(
        "test-model", "test", "Test Model", contextWindow, 1_024,
        false, false, true, Pricing.Unknown, "openai");

    /// <summary>Window = 200k → reserve 30k → threshold 170k → lead band starts at 144.5k.</summary>
    private static ModelInfo WideModel => Model(200_000);

    private static List<AgentMessage> History(int messages) =>
        Enumerable.Range(0, messages)
            .Select(i => (AgentMessage)MessageFixtures.User(new string('x', 4_000) + $"-{i}"))
            .ToList();

    private static (CompactionService Service, CountingSummaryClient Client) CreateService()
    {
        var client = new CountingSummaryClient();
        var providers = new ProviderRegistry();
        providers.Register(ProviderId.Create("test"), () => client);
        var service = new CompactionService(
            new TokenTracker(), providers, NullLogger<CompactionService>.Instance);
        return (service, client);
    }

    [Test]
    public async Task ShouldPrecompute_OnlyInsideTheLeadBand()
    {
        var (service, _) = CreateService();

        // Too short to be worth folding.
        await Assert.That(service.ShouldPrecompute(History(3), WideModel)).IsFalse();

        // 140 × ~1100 = ~154k: under the 170k threshold, over the 144.5k lead.
        await Assert.That(service.ShouldPrecompute(History(140), WideModel)).IsTrue();

        // At/above the threshold the preventive pass summarizes synchronously.
        await Assert.That(service.ShouldPrecompute(History(180), WideModel)).IsFalse();
    }

    [Test]
    public async Task TryPrecomputeAsync_CachesSummary_CompactAsyncReusesIt()
    {
        var (service, client) = CreateService();
        var history = History(140);

        bool warmed = await service.TryPrecomputeAsync("s1", history, WideModel);

        await Assert.That(warmed).IsTrue();
        await Assert.That(client.Calls).IsEqualTo(1)
            .Because("the warm-up is a real summarization call against the provider");

        Result<CompactionResult> result = await service.CompactAsync("s1", history, WideModel);

        await Assert.That(result.IsSuccess).IsTrue();
        await Assert.That(result.Value.Summary).IsEqualTo("warmed summary");
        await Assert.That(client.Calls).IsEqualTo(1)
            .Because("same history → the cached summary is reused, no second provider call");
    }

    [Test]
    public async Task CompactAsync_AppendedTurn_ReusesWarmedSummary()
    {
        var (service, client) = CreateService();
        var history = History(140);
        await Assert.That(await service.TryPrecomputeAsync("s2", history, WideModel)).IsTrue();

        // The next turn appends after the warmed tail; the summarized prefix is
        // unchanged, so the warmed summary still covers it and the appended
        // message stays verbatim after the anchor.
        history.Add(MessageFixtures.User("a message appended after the warm-up"));
        var result = await service.CompactAsync("s2", history, WideModel);

        await Assert.That(result.IsSuccess).IsTrue();
        await Assert.That(result.Value.Summary).IsEqualTo("warmed summary");
        await Assert.That(client.Calls).IsEqualTo(1)
            .Because("an append after the warm-up tail must not discard the paid summary");
    }

    [Test]
    public async Task CompactAsync_ChangedPrefix_Recomputes()
    {
        var (service, client) = CreateService();
        var history = History(140);
        await Assert.That(await service.TryPrecomputeAsync("s3", history, WideModel)).IsTrue();

        history[0] = MessageFixtures.User(new string('z', 4_000) + "-changed");
        var result = await service.CompactAsync("s3", history, WideModel);

        await Assert.That(result.IsSuccess).IsTrue();
        await Assert.That(client.Calls).IsEqualTo(2)
            .Because("a changed summarized prefix must not reuse the stale summary");
    }

    [Test]
    public async Task TryPrecomputeAsync_StaleEntry_RefreshesInsteadOfBlocking()
    {
        var (service, client) = CreateService();
        var history = History(140);
        await Assert.That(await service.TryPrecomputeAsync("s4", history, WideModel)).IsTrue();

        history[0] = MessageFixtures.User(new string('z', 4_000) + "-replaced");
        bool refreshed = await service.TryPrecomputeAsync("s4", history, WideModel);

        await Assert.That(refreshed).IsTrue()
            .Because("a stale precomputed entry must be replaced, not block every later warm-up");
        await Assert.That(client.Calls).IsEqualTo(2);
    }

    [Test]
    public async Task TryPrecomputeAsync_ExistingWarmEntry_IsPeekedNotConsumed()
    {
        var (service, client) = CreateService();
        var history = History(140);
        await Assert.That(await service.TryPrecomputeAsync("s5", history, WideModel)).IsTrue();

        await Assert.That(await service.TryPrecomputeAsync("s5", history, WideModel)).IsFalse()
            .Because("a reusable warm entry makes another warm-up a no-op");

        Result<CompactionResult> result = await service.CompactAsync("s5", history, WideModel);

        await Assert.That(result.IsSuccess).IsTrue();
        await Assert.That(result.Value.Summary).IsEqualTo("warmed summary");
        await Assert.That(client.Calls).IsEqualTo(1)
            .Because("the peek must not consume the warmed entry");
    }

    [Test]
    public async Task CompactAsync_ChangedTail_Recomputes()
    {
        var (service, client) = CreateService();
        var history = History(140);
        await Assert.That(await service.TryPrecomputeAsync("s6", history, WideModel)).IsTrue();

        history[^1] = MessageFixtures.User("changed tail");
        Result<CompactionResult> result = await service.CompactAsync("s6", history, WideModel);

        await Assert.That(result.IsSuccess).IsTrue();
        await Assert.That(client.Calls).IsEqualTo(2)
            .Because("a replaced tail object invalidates the warmed prefix");
    }

    [Test]
    public async Task CompactAsync_ShrunkHistory_Recomputes()
    {
        var (service, client) = CreateService();
        var history = History(140);
        await Assert.That(await service.TryPrecomputeAsync("s7", history, WideModel)).IsTrue();

        history.RemoveAt(history.Count - 1);
        Result<CompactionResult> result = await service.CompactAsync("s7", history, WideModel);

        await Assert.That(result.IsSuccess).IsTrue();
        await Assert.That(client.Calls).IsEqualTo(2)
            .Because("a history shorter than the warmed prefix must not reuse that summary");
    }

    [Test]
    public async Task CompactAsync_AppendedNewerSummary_Recomputes()
    {
        var (service, client) = CreateService();
        var history = History(140);
        await Assert.That(await service.TryPrecomputeAsync("s8", history, WideModel)).IsTrue();

        history.Add(MessageFixtures.Summary("newer summary", firstKeptId: null));
        Result<CompactionResult> result = await service.CompactAsync("s8", history, WideModel);

        await Assert.That(result.IsSuccess).IsTrue();
        await Assert.That(client.Calls).IsEqualTo(2)
            .Because("a newer summary in the appended window invalidates the warmed entry");
    }

    [Test]
    public async Task CompactAsync_WarmedSummaryNoLongerFitsThreshold_Recomputes()
    {
        var (service, client) = CreateService();
        var history = History(140);
        await Assert.That(await service.TryPrecomputeAsync("s9", history, WideModel)).IsTrue();

        Result<CompactionResult> result = await service.CompactAsync("s9", history, Model(20_000));

        await Assert.That(result.IsSuccess).IsTrue();
        await Assert.That(client.Calls).IsEqualTo(2)
            .Because("a kept tail the narrower model cannot fit must not reuse the warmed summary");
    }

    [Test]
    public async Task ShouldPrecompute_UsesCachedEstimate_InsteadOfRescanningHistory()
    {
        var (service, _) = CreateService();
        var history = History(140);
        await Assert.That(service.ShouldPrecompute(history, WideModel)).IsTrue();

        // Replace a middle message without reporting the rewrite. The tracker
        // cache is keyed by count + first/last id and is blind to this rewrite;
        // ShouldPrecompute must answer from that cache, not walk every character
        // of the history again.
        history[70] = MessageFixtures.User(new string('y', 400_000));

        await Assert.That(service.ShouldPrecompute(history, WideModel)).IsTrue()
            .Because("the lead-band check must reuse the tracker's cached estimate");
    }

    /// <summary>Counts summarization calls and returns a fixed summary.</summary>
    private sealed class CountingSummaryClient : FakeLlmClientBase
    {
        public CountingSummaryClient()
        {
            ProviderId = ProviderId.Create("test");
            GetModelsAsyncResult = Result.Success<IReadOnlyList<ModelInfo>>([WideModel]);
        }

        public int Calls { get; private set; }

        public override async IAsyncEnumerable<LlmEvent> StreamAsync(
            LlmRequest request,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Calls++;
            yield return TestEvents.TextDelta("0", "warmed summary");
            await Task.Yield();
            yield return TestEvents.StepFinish(usage: new Usage(0, 4));
        }
    }
}
