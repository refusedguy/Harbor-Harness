using System.Runtime.CompilerServices;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Providers;
using Harbor.Application.Sessions;
using Harbor.Registries.Providers;
using Harbor.TestKit;
using Microsoft.Extensions.Logging.Abstractions;
using TUnit.Assertions;

namespace Harbor.Core.Tests;

/// <summary>
///     Focused coverage for <see cref="CompactionModelResolver" /> ownership:
///     secondary configuration parsing, successful-pair caching, failed-attempt
///     retry, ordinal model matching and primary fallback.
/// </summary>
public class CompactionModelResolverTests : CompactionTestBase
{
    private static ModelInfo PrimaryModel => TestModel(displayName: "Primary Test Model");

    private static ModelInfo CheapModel => TestModel(id: "cheap-model", provider: "cheap", displayName: "Cheap Test Model");

    private static ProviderRegistry Providers(params (string Provider, ILlmClient Client)[] registrations)
    {
        var providers = new ProviderRegistry();
        foreach (var (provider, client) in registrations)
        {
            providers.Register(ProviderId.Create(provider), () => client);
        }

        return providers;
    }

    [Test]
    public async Task ResolveSummaryTargetAsync_NoSecondaryConfigured_ReturnsPrimary()
    {
        var primary = new CapturingLlmClient("primary summary", [PrimaryModel]);
        var resolver = new CompactionModelResolver(
            Providers(("test", primary)), NullLogger.Instance, secondaryModel: null);

        var (client, model) = await resolver.ResolveSummaryTargetAsync(primary, PrimaryModel, CancellationToken.None);

        await Assert.That(ReferenceEquals(client, primary)).IsTrue();
        await Assert.That(model.Id).IsEqualTo("test-model");
    }

    [Test]
    public async Task ResolveSummaryTargetAsync_SecondaryConfigured_ReturnsSecondaryAndCachesPair()
    {
        var primary = new CapturingLlmClient("primary summary", [PrimaryModel]);
        var cheap = new CountingCatalogClient(ProviderId.Create("cheap"), [CheapModel]);
        var resolver = new CompactionModelResolver(
            Providers(("cheap", cheap)), NullLogger.Instance, "cheap/cheap-model");

        var first = await resolver.ResolveSummaryTargetAsync(primary, PrimaryModel, CancellationToken.None);
        var second = await resolver.ResolveSummaryTargetAsync(primary, PrimaryModel, CancellationToken.None);

        await Assert.That(ReferenceEquals(first.Client, cheap)).IsTrue();
        await Assert.That(ReferenceEquals(second.Client, cheap)).IsTrue();
        await Assert.That(first.Model.Id).IsEqualTo("cheap-model");
        await Assert.That(cheap.CatalogCalls).IsEqualTo(1)
            .Because("a successful secondary resolution is cached for the resolver lifetime");
    }

    [Test]
    public async Task ResolveSummaryTargetAsync_SecondaryProviderMissing_FallsBackAndLogsWarning()
    {
        var primary = new CapturingLlmClient("primary summary", [PrimaryModel]);
        var log = new CapturingLogger<CompactionService>();
        var resolver = new CompactionModelResolver(
            Providers(), log, "cheap/cheap-model");

        var (client, model) = await resolver.ResolveSummaryTargetAsync(primary, PrimaryModel, CancellationToken.None);

        await Assert.That(ReferenceEquals(client, primary)).IsTrue();
        await Assert.That(model.Id).IsEqualTo("test-model");
        await Assert.That(log.Warnings.Any(
            w => w.Contains("could not be resolved") && w.Contains("test-model"))).IsTrue();
        await Assert.That(log.MessagesFor(1)).Contains("could not be resolved");
    }

    [Test]
    public async Task ResolveSummaryTargetAsync_ModelAbsentFromCatalog_FallsBackToPrimary()
    {
        var primary = new CapturingLlmClient("primary summary", [PrimaryModel]);
        var cheap = new CountingCatalogClient(ProviderId.Create("cheap"), [CheapModel]);
        var log = new CapturingLogger<CompactionService>();
        var resolver = new CompactionModelResolver(
            Providers(("cheap", cheap)), log, "cheap/missing-model");

        var (client, model) = await resolver.ResolveSummaryTargetAsync(primary, PrimaryModel, CancellationToken.None);

        await Assert.That(ReferenceEquals(client, primary)).IsTrue();
        await Assert.That(model.Id).IsEqualTo("test-model");
        await Assert.That(log.Warnings.Any(w => w.Contains("could not be resolved"))).IsTrue();
    }

    [Test]
    public async Task ResolveSummaryTargetAsync_ModelIdMatchIsOrdinal_FallsBackOnCaseMismatch()
    {
        var primary = new CapturingLlmClient("primary summary", [PrimaryModel]);
        var cheap = new CountingCatalogClient(ProviderId.Create("cheap"), [CheapModel]);
        var log = new CapturingLogger<CompactionService>();
        var resolver = new CompactionModelResolver(
            Providers(("cheap", cheap)), log, "cheap/CHEAP-MODEL");

        var (client, model) = await resolver.ResolveSummaryTargetAsync(primary, PrimaryModel, CancellationToken.None);

        await Assert.That(ReferenceEquals(client, primary)).IsTrue();
        await Assert.That(model.Id).IsEqualTo("test-model");
    }

    [Test]
    public async Task ResolveSummaryTargetAsync_FailedResolutionIsNotCached_NextCallRetries()
    {
        var primary = new CapturingLlmClient("primary summary", [PrimaryModel]);
        var cheap = new CountingCatalogClient(
            ProviderId.Create("cheap"), [CheapModel], failFirstCatalog: true);
        var log = new CapturingLogger<CompactionService>();
        var resolver = new CompactionModelResolver(
            Providers(("cheap", cheap)), log, "cheap/cheap-model");

        var first = await resolver.ResolveSummaryTargetAsync(primary, PrimaryModel, CancellationToken.None);
        var second = await resolver.ResolveSummaryTargetAsync(primary, PrimaryModel, CancellationToken.None);

        await Assert.That(ReferenceEquals(first.Client, primary)).IsTrue();
        await Assert.That(ReferenceEquals(second.Client, cheap)).IsTrue();
        await Assert.That(second.Model.Id).IsEqualTo("cheap-model");
        await Assert.That(cheap.CatalogCalls).IsEqualTo(2)
            .Because("a failed resolution must not pin the primary fallback for the resolver lifetime");
        await Assert.That(log.Warnings.Count).IsEqualTo(1)
            .Because("only the unresolved first attempt logs the fallback warning");
    }

    [Test]
    public async Task Constructor_InvalidSecondary_LogsWarningAndDisablesSecondary()
    {
        var primary = new CapturingLlmClient("primary summary", [PrimaryModel]);
        var log = new CapturingLogger<CompactionService>();
        var resolver = new CompactionModelResolver(
            Providers(("test", primary)), log, "no-slash-here");

        await Assert.That(log.Warnings.Any(
            w => w.Contains("no-slash-here") && w.Contains("Invalid model reference"))).IsTrue();
        await Assert.That(log.MessagesFor(7)).Contains("no-slash-here");

        var (client, model) = await resolver.ResolveSummaryTargetAsync(primary, PrimaryModel, CancellationToken.None);

        await Assert.That(ReferenceEquals(client, primary)).IsTrue();
        await Assert.That(model.Id).IsEqualTo("test-model");
    }

    [Test]
    public async Task Constructor_BlankSecondary_LogsNothingAndUsesPrimary()
    {
        var primary = new CapturingLlmClient("primary summary", [PrimaryModel]);
        var log = new CapturingLogger<CompactionService>();
        var resolver = new CompactionModelResolver(
            Providers(("test", primary)), log, " ");

        var (client, model) = await resolver.ResolveSummaryTargetAsync(primary, PrimaryModel, CancellationToken.None);

        await Assert.That(ReferenceEquals(client, primary)).IsTrue();
        await Assert.That(model.Id).IsEqualTo("test-model");
        await Assert.That(log.Messages.Count).IsEqualTo(0);
    }

    private sealed class CountingCatalogClient(
        ProviderId providerId,
        ModelInfo[] catalog,
        bool failFirstCatalog = false) : ILlmClient
    {
        private int _catalogCalls;

        public int CatalogCalls => Volatile.Read(ref _catalogCalls);

        public ProviderId ProviderId { get; } = providerId;

        public Task<Result<IReadOnlyList<ModelInfo>>> GetModelsAsync(
            CancellationToken cancellationToken = default)
        {
            int call = Interlocked.Increment(ref _catalogCalls);
            if (failFirstCatalog && call == 1)
            {
                return Task.FromResult(Result.Failure<IReadOnlyList<ModelInfo>>("catalog outage"));
            }

            return Task.FromResult(Result.Success<IReadOnlyList<ModelInfo>>(catalog));
        }

        public async IAsyncEnumerable<LlmEvent> StreamAsync(
            LlmRequest request,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            yield return TestEvents.TextDelta("0", "cheap summary");
            await Task.Yield();
        }
    }
}
