using CSharpFunctionalExtensions;

namespace Harbor.Ipc;

/// <summary>
///     Panel-data role: typed queries backing diagnostics, usage, file tree,
///     git/worktree, logs and other panel surfaces.
/// </summary>
public interface IHarborPanelDataClient
{
    /// <summary>Run one typed panel-data query.</summary>
    Task<Result<PanelDataResult>> QueryPanelDataAsync(
        PanelDataQuery query,
        CancellationToken ct = default) =>
        HarborClientErrors.UnsupportedAsync<PanelDataResult>(nameof(QueryPanelDataAsync));
}
