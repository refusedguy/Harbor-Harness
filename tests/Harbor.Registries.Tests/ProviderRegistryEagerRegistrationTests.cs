using CSharpFunctionalExtensions;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Providers;
using Harbor.Registries.Providers;
using Microsoft.Extensions.Logging.Abstractions;
using TUnit.Assertions;

namespace Harbor.Registries.Tests;

/// <summary>
///     HC-25 / V2-11: the obsolete eager <see cref="IProviderRegistryBuilder" />
///     overload invokes the factory once for the id and registers that same
///     instance, instead of constructing a second client on first resolution.
/// </summary>
public sealed class ProviderRegistryEagerRegistrationTests
{
    [Test]
    public async Task AddProvider_EagerOverload_InvokesFactoryOnceAndReusesInstance()
    {
        var registry = new ProviderRegistry(NullLogger<ProviderRegistry>.Instance);
        IProviderRegistryBuilder builder = new ProviderRegistryBuilder(registry, NullLoggerFactory.Instance);
        ProviderId providerId = ProviderId.Create("eager-provider");
        int constructions = 0;
        ILlmClient? built = null;

        builder.AddProvider(() =>
        {
            Interlocked.Increment(ref constructions);
            built = new CountingClient(providerId);
            return built;
        });

        await Assert.That(constructions).IsEqualTo(1)
            .Because("the eager overload reads the id by invoking the factory once at registration.");

        Result<ILlmClient> first = registry.GetClient(providerId);
        Result<ILlmClient> second = registry.GetClient(providerId);

        await Assert.That(first.IsSuccess).IsTrue();
        await Assert.That(second.IsSuccess).IsTrue();
        await Assert.That(constructions).IsEqualTo(1)
            .Because("resolution must reuse the already-built client, not construct a second one.");
        await Assert.That(ReferenceEquals(first.Value, built)).IsTrue();
        await Assert.That(ReferenceEquals(second.Value, first.Value)).IsTrue();
    }

    private sealed class CountingClient(ProviderId providerId) : ILlmClient
    {
        public ProviderId ProviderId { get; } = providerId;

        public async IAsyncEnumerable<LlmEvent> StreamAsync(
            LlmRequest request,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.CompletedTask;
            yield break;
        }

        public Task<Result<IReadOnlyList<ModelInfo>>> GetModelsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Success<IReadOnlyList<ModelInfo>>([]));
    }
}
