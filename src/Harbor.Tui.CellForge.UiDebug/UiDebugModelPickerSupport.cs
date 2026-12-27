using CSharpFunctionalExtensions;
using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Tools;
using Harbor.Ipc;
using Harbor.Ui.App.ModelPicker;

namespace Harbor.Tui.CellForge.UiDebug;

/// <summary>Deterministic catalog role stub for the headless UI debug model picker.</summary>
internal sealed class UiDebugModelPickerCatalog : IHarborCatalogClient
{
    public Task<Result<IReadOnlyList<AgentDefinition>>> ListAgentsAsync(CancellationToken ct = default) =>
        Task.FromResult(Result.Success<IReadOnlyList<AgentDefinition>>([]));

    public Task<Result<IReadOnlyList<ProviderId>>> ListProvidersAsync(CancellationToken ct = default)
    {
        ProviderId[] ids = [.. UiDebugFixtures.ModelProviders.Select(static p => ProviderId.Create(p.Id))];
        return Task.FromResult(Result.Success<IReadOnlyList<ProviderId>>(ids));
    }

    public Task<Result<IReadOnlyList<ModelInfo>>> ListModelsAsync(
        string? providerId = null,
        CancellationToken ct = default) =>
        Task.FromResult(Result.Success<IReadOnlyList<ModelInfo>>([]));

    public Task<Result<IReadOnlyList<ToolDescriptor>>> ListToolsAsync(CancellationToken ct = default) =>
        Task.FromResult(Result.Success<IReadOnlyList<ToolDescriptor>>([]));
}

/// <summary>Deterministic host port/projector for the headless UI debug model picker.</summary>
internal sealed class UiDebugModelPickerPort(UiDebugScenario scenario) :
    IModelPickerHostPort,
    IModelPickerCatalogProjector
{
    public bool IsAgentRunning => false;

    public string CurrentProviderId => scenario.Provider;

    public string CurrentModelId => scenario.Model;

    public Task<IReadOnlyList<ModelPickerProviderInfo>> BuildProvidersAsync(CancellationToken ct) =>
        Task.FromResult(UiDebugFixtures.ModelProviders);

    public void PrepareForOpen()
    {
    }

    public Task ApplySelectionAsync(ModelPickerModel model, CancellationToken ct) => Task.CompletedTask;

    public void AppendSystemLine(string line)
    {
    }

    public void WakeUp()
    {
    }

    public void ReportSelectionFailure(Exception error)
    {
    }

    public void ReportLoadFailure(Exception error)
    {
    }

    public ModelPickerModel Project(ModelInfo model, bool isLocalProvider) =>
        new(model.Id,
            model.ProviderId,
            model.DisplayName,
            model.ContextWindow,
            "$0.00 / $0.00",
            isLocalProvider,
            isLocalProvider);
}
