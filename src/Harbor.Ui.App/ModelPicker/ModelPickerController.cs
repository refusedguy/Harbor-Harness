using System.Collections.Immutable;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Tools;
using Harbor.Ipc;
using Harbor.Ui.App.State;
using Harbor.Ui.Framework.Rendering.Input;

namespace Harbor.Ui.App.ModelPicker;

/// <summary>
///     Renderer-neutral controller for the unified model picker. Loads the model
///     and provider catalogues through <see cref="IHarborCatalogClient" />, folds
///     every transition into the shared <see cref="HarborUiStore" /> through
///     <see cref="HarborAppMsg.ModelPicker" />, and applies a selected model
///     through <see cref="IModelPickerHostPort" />. No renderer callback reaches
///     the host for catalogue work.
/// </summary>
public sealed class ModelPickerController
{
    private readonly IHarborCatalogClient _catalog;
    private readonly IModelPickerCatalogProjector _projector;
    private readonly HarborUiStore _store;
    private readonly IModelPickerHostPort _host;
    private int _generation;

    /// <summary>Create a controller over a catalog client, projector, store and host port.</summary>
    public ModelPickerController(
        IHarborCatalogClient catalog,
        IModelPickerCatalogProjector projector,
        HarborUiStore store,
        IModelPickerHostPort host)
    {
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _projector = projector ?? throw new ArgumentNullException(nameof(projector));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _host = host ?? throw new ArgumentNullException(nameof(host));
    }

    /// <summary>Current picker slice from the shared UI store.</summary>
    public ModelPickerUiState State => _store.State.ModelPicker;

    /// <summary>True while the picker is open.</summary>
    public bool IsVisible => State.IsOpen;

    /// <summary>Fold one semantic picker message into the shared store.</summary>
    public void Dispatch(ModelPickerMsg message)
    {
        ArgumentNullException.ThrowIfNull(message);
        _ = _store.Dispatch(new HarborAppMsg.ModelPicker(message));
    }

    /// <summary>Open the picker over a loading state (preview/test helper).</summary>
    public void ShowLoading(
        IReadOnlyList<ModelPickerProviderInfo> providers,
        string currentProviderId = "",
        string currentModelId = "") =>
        Dispatch(new ModelPickerMsg.ShowLoading([.. providers], currentProviderId, currentModelId));

    /// <summary>Open the picker over a already-loaded catalogue (preview/test helper).</summary>
    public void Show(
        IReadOnlyList<ModelPickerModel> models,
        IReadOnlyList<ModelPickerProviderInfo> providers,
        string currentProviderId = "",
        string currentModelId = "") =>
        Dispatch(new ModelPickerMsg.Show([.. models], [.. providers], currentProviderId, currentModelId));

    /// <summary>Open the picker in its error phase (preview/test helper).</summary>
    public void ShowError(
        string error,
        IReadOnlyList<ModelPickerProviderInfo> providers,
        string currentProviderId = "",
        string currentModelId = "") =>
        Dispatch(new ModelPickerMsg.ShowError(error, [.. providers], currentProviderId, currentModelId));

    /// <summary>Replace the favorite provider set.</summary>
    public void SetFavoriteProviders(IEnumerable<string> providerIds)
    {
        ArgumentNullException.ThrowIfNull(providerIds);
        Dispatch(new ModelPickerMsg.SetFavoriteProviders([.. providerIds]));
    }

    /// <summary>Close the picker without selecting.</summary>
    public void Hide() => Dispatch(new ModelPickerMsg.Close());

    /// <summary>Dismiss the picker (same state transition as <see cref="Hide" />).</summary>
    public void Dismiss() => Dispatch(new ModelPickerMsg.Close());

    /// <summary>
    ///     Load providers/models through the catalog role and open the picker in
    ///     the loading phase, then apply the loaded catalogue. Busy agents reject
    ///     the open with the host's warning line.
    /// </summary>
    public async Task OpenAsync(CancellationToken ct = default)
    {
        if (_host.IsAgentRunning)
        {
            _host.AppendSystemLine("⚠ Agent is busy — wait for completion or press Esc / Ctrl+C to abort.");
            _host.WakeUp();
            return;
        }

        _host.PrepareForOpen();
        int generation = ++_generation;
        IReadOnlyList<ModelPickerProviderInfo> built = await _host.BuildProvidersAsync(ct).ConfigureAwait(false);
        IReadOnlyList<ProviderId> catalogProviders = await ListCatalogProvidersAsync(ct).ConfigureAwait(false);
        ImmutableArray<ModelPickerProviderInfo> providers = MergeProviders(built, catalogProviders);
        Dispatch(new ModelPickerMsg.ShowLoading(providers, _host.CurrentProviderId, _host.CurrentModelId));
        _host.WakeUp();
        await LoadAsync(generation, providers, ct).ConfigureAwait(false);
    }

    /// <summary>Reload the model catalogue using the current provider snapshot.</summary>
    public async Task RefreshAsync(CancellationToken ct = default)
    {
        int generation = ++_generation;
        ImmutableArray<ModelPickerProviderInfo> providers = State.Providers;
        Dispatch(new ModelPickerMsg.ShowLoading(providers, _host.CurrentProviderId, _host.CurrentModelId));
        _host.WakeUp();
        await LoadAsync(generation, providers, ct).ConfigureAwait(false);
    }

    /// <summary>Route one key through the renderer-neutral picker key router.</summary>
    public bool HandleKey(in KeyEvent key)
    {
        ModelPickerKeyResult result = ModelPickerKeyRouter.Route(State, key);
        if (!result.Handled)
        {
            return false;
        }

        if (result.Message is not null)
        {
            Dispatch(result.Message);
        }

        switch (result.Action)
        {
            case ModelPickerKeyAction.Commit:
                CommitSelected();
                break;
            case ModelPickerKeyAction.Dismiss:
                Dismiss();
                break;
            case ModelPickerKeyAction.Retry:
                TaskFireAndForget.Forget(
                    RefreshAsync(CancellationToken.None),
                    _host.ReportLoadFailure);
                break;
        }

        return true;
    }

    /// <summary>Toggle the free-only filter from a mouse hit on the header checkbox.</summary>
    public void ActivateFreeToggle() => Dispatch(new ModelPickerMsg.ToggleFreeOnly());

    /// <summary>Select a provider rail row from a mouse hit.</summary>
    public void ActivateRail(int index) => Dispatch(new ModelPickerMsg.SelectRailAt(index));

    /// <summary>Commit a visible model row from a mouse hit.</summary>
    public void ActivateRow(int index) => CommitSelected(index);

    /// <summary>Record the list viewport height reported by the renderer.</summary>
    public void SetViewportRows(int rows) => Dispatch(new ModelPickerMsg.SetViewportRows(rows));

    /// <summary>Clamp the list scroll window so the selected row remains visible.</summary>
    public void EnsureVisible() => Dispatch(new ModelPickerMsg.EnsureVisible());

    /// <summary>Clamp the provider rail scroll window so the active row remains visible.</summary>
    public void EnsureRailVisible(int rows) => Dispatch(new ModelPickerMsg.EnsureRailVisible(rows));

    /// <summary>Commit the highlighted row (or an explicit visible row), close, and apply it through the host port.</summary>
    public void CommitSelected(int? visibleRowIndex = null)
    {
        ModelPickerUiState state = State;
        if (!state.IsOpen || state.VisibleEntries.IsEmpty)
        {
            return;
        }

        int selected = visibleRowIndex is int index
            ? Math.Clamp(index, 0, state.VisibleEntries.Length - 1)
            : Math.Clamp(state.SelectedIndex, 0, state.VisibleEntries.Length - 1);
        ModelPickerModel chosen = state.VisibleEntries[selected].Model;
        Dispatch(new ModelPickerMsg.CommitSelection(visibleRowIndex));
        _host.WakeUp();
        TaskFireAndForget.Forget(
            _host.ApplySelectionAsync(chosen, CancellationToken.None),
            _host.ReportSelectionFailure);
    }

    private async Task LoadAsync(
        int generation,
        ImmutableArray<ModelPickerProviderInfo> providers,
        CancellationToken ct)
    {
        Result<IReadOnlyList<ModelInfo>> loaded = await _catalog.ListModelsAsync(null, ct).ConfigureAwait(false);
        if (generation != _generation || !State.IsOpen)
        {
            return;
        }

        if (loaded.IsFailure)
        {
            Dispatch(new ModelPickerMsg.ShowError(loaded.Error, providers, _host.CurrentProviderId, _host.CurrentModelId));
            _host.WakeUp();
            return;
        }

        var localProviders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < providers.Length; i++)
        {
            if (providers[i].IsLocal && !string.IsNullOrWhiteSpace(providers[i].Id))
            {
                localProviders.Add(providers[i].Id);
            }
        }

        IReadOnlyList<ModelInfo> loadedModels = loaded.Value;
        var models = ImmutableArray.CreateBuilder<ModelPickerModel>(loadedModels.Count);
        for (int i = 0; i < loadedModels.Count; i++)
        {
            ModelInfo model = loadedModels[i];
            models.Add(_projector.Project(model, localProviders.Contains(model.ProviderId)));
        }

        Dispatch(new ModelPickerMsg.Show(models.ToImmutable(), providers, _host.CurrentProviderId, _host.CurrentModelId));
        _host.WakeUp();
    }

    private async Task<IReadOnlyList<ProviderId>> ListCatalogProvidersAsync(CancellationToken ct)
    {
        Result<IReadOnlyList<ProviderId>> listed = await _catalog.ListProvidersAsync(ct).ConfigureAwait(false);
        return listed.IsSuccess ? listed.Value : Array.Empty<ProviderId>();
    }

    private static ImmutableArray<ModelPickerProviderInfo> MergeProviders(
        IReadOnlyList<ModelPickerProviderInfo> built,
        IReadOnlyList<ProviderId> catalogProviders)
    {
        var providers = new List<ModelPickerProviderInfo>(built.Count + catalogProviders.Count);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < built.Count; i++)
        {
            ModelPickerProviderInfo info = built[i];
            if (string.IsNullOrWhiteSpace(info.Id) || !seen.Add(info.Id))
            {
                continue;
            }

            providers.Add(info);
        }

        for (int i = 0; i < catalogProviders.Count; i++)
        {
            string id = catalogProviders[i].Value;
            if (string.IsNullOrWhiteSpace(id) || !seen.Add(id))
            {
                continue;
            }

            providers.Add(new ModelPickerProviderInfo(id, id, RequiresApiKey: false, HasApiKey: true, IsLocal: false));
        }

        return [.. providers];
    }
}
