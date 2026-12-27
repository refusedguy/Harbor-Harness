using CSharpFunctionalExtensions;
using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Tools;

namespace Harbor.Ipc;

/// <summary>
///     Catalog role: agents, providers, models and tools.
/// </summary>
public interface IHarborCatalogClient
{
    /// <summary>List all registered agents.</summary>
    Task<Result<IReadOnlyList<AgentDefinition>>> ListAgentsAsync(CancellationToken ct = default);

    /// <summary>List all registered provider ids.</summary>
    Task<Result<IReadOnlyList<ProviderId>>> ListProvidersAsync(CancellationToken ct = default);

    /// <summary>List models, optionally filtered by provider id.</summary>
    Task<Result<IReadOnlyList<ModelInfo>>> ListModelsAsync(string? providerId = null, CancellationToken ct = default);

    /// <summary>List all registered tools.</summary>
    Task<Result<IReadOnlyList<ToolDescriptor>>> ListToolsAsync(CancellationToken ct = default);
}
