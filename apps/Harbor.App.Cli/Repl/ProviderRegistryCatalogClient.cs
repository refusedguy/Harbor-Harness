using CSharpFunctionalExtensions;
using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Providers;
using Harbor.Abstractions.Tools;
using Harbor.Ipc;

namespace Harbor.App.Cli.Repl;

/// <summary>
///     Local-mode <see cref="IHarborCatalogClient" /> over the in-process
///     registries. Used when no daemon client facade is registered (test hosts
///     and minimal local composition) so the model picker controller always
///     talks to the catalog role contract.
/// </summary>
internal sealed class ProviderRegistryCatalogClient(
    IProviderRegistry providers,
    IAgentRegistry agents) : IHarborCatalogClient
{
    public Task<Result<IReadOnlyList<AgentDefinition>>> ListAgentsAsync(CancellationToken ct = default) =>
        Task.FromResult(Result.Success(agents.GetAllAgents()));

    public Task<Result<IReadOnlyList<ProviderId>>> ListProvidersAsync(CancellationToken ct = default) =>
        Task.FromResult(Result.Success(providers.GetRegisteredProviderIds()));

    public async Task<Result<IReadOnlyList<ModelInfo>>> ListModelsAsync(
        string? providerId = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(providerId))
        {
            return await providers.GetAllModelsAsync(ct).ConfigureAwait(false);
        }

        Result<ProviderId> parsed = ProviderId.TryCreate(providerId);
        return parsed.IsSuccess
            ? await providers.GetModelsCachedAsync(parsed.Value, ct).ConfigureAwait(false)
            : parsed.ConvertFailure<IReadOnlyList<ModelInfo>>();
    }

    public Task<Result<IReadOnlyList<ToolDescriptor>>> ListToolsAsync(CancellationToken ct = default) =>
        Task.FromResult(Result.Success<IReadOnlyList<ToolDescriptor>>([]));
}
