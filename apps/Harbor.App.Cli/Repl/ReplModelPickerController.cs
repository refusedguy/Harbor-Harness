using CSharpFunctionalExtensions;
using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Tools;
using Harbor.Application.Configuration;
using Harbor.Application.Models;
using Harbor.Ipc;
using Harbor.Registries.Providers;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.App.ModelPicker;
using Harbor.Ui.App.State;

namespace Harbor.App.Cli.Repl;

/// <summary>
///     Thin TUI adapter for the unified model picker (ADR-088 S3): constructs the
///     renderer-neutral <see cref="ModelPickerController" /> over the shared store
///     and catalog role, and implements the host port that prepares the overlay,
///     builds provider metadata and applies the picked model to config, session,
///     sidebar and agent.
/// </summary>
internal sealed class ReplModelPickerController :
    IModelPickerHostPort,
    IModelPickerCatalogProjector
{
    private readonly CellForgeReplRunner _host;
    private ModelPickerController? _controller;
    private ModelPickerOverlay? _overlay;
    private ModelPickerOverlayLayer? _layer;

    internal ReplModelPickerController(CellForgeReplRunner host)
    {
        _host = host;
    }

    /// <summary>Renderer-neutral model picker controller.</summary>
    internal ModelPickerController Controller => _controller ??= CreateController();

    /// <summary>Unified model picker overlay (paint/hit/key adapter).</summary>
    internal ModelPickerOverlay Overlay => _overlay ??= CreateOverlay();

    /// <summary>Overlay layer that paints and hit-tests the model picker.</summary>
    internal ModelPickerOverlayLayer Layer => _layer ??= new ModelPickerOverlayLayer(Overlay);

    /// <summary>True while the model picker is open.</summary>
    internal bool Visible => Controller.IsVisible;

    internal Task OpenAsync(CancellationToken ct) => Controller.OpenAsync(ct);

    internal void SetShowHints(bool showHints)
    {
        if (_overlay is not null)
        {
            _overlay.ShowHints = showHints;
        }
    }

    private ModelPickerController CreateController()
    {
        IHarborCatalogClient catalog = _host.CatalogClient
            ?? new ProviderRegistryCatalogClient(_host.ProviderRegistry, _host.AgentRegistry);
        return new ModelPickerController(catalog, this, _host._replStore, this);
    }

    private ModelPickerOverlay CreateOverlay() =>
        new(Controller) { ShowHints = _host.SettingsFlow.Current.Hints };

    private async Task<IReadOnlyList<ModelPickerProviderInfo>> BuildProvidersAsync(CancellationToken ct)
    {
        IReadOnlyDictionary<string, bool> keys;
        Result<IReadOnlyDictionary<string, bool>> listed = await _host.AuthStore.ListApiKeysAsync(ct).ConfigureAwait(false);
        if (listed.IsSuccess)
        {
            keys = listed.Value;
        }
        else
        {
            _host.Bridge.AppendSystemLine($"! Could not read provider keys: {listed.Error}");
            keys = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        }

        var providers = new List<ModelPickerProviderInfo>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (ProviderPresets.Preset preset in ProviderPresets.All)
        {
            if (!seen.Add(preset.Id))
            {
                continue;
            }

            bool local = !preset.RequiresApiKey;
            bool hasKey = local || (keys.TryGetValue(preset.Id, out bool present) && present);
            providers.Add(new ModelPickerProviderInfo(preset.Id, preset.DisplayName, preset.RequiresApiKey, hasKey, local));
        }

        foreach (ProviderId pid in _host.ProviderRegistry.GetRegisteredProviderIds())
        {
            if (string.IsNullOrWhiteSpace(pid.Value) || !seen.Add(pid.Value))
            {
                continue;
            }

            providers.Add(new ModelPickerProviderInfo(pid.Value, pid.Value, false, true, false));
        }

        return providers;
    }

    private async Task ApplySelectionAsync(ModelPickerModel picked)
    {
        string providerId = picked.ProviderId;
        string modelId = picked.ModelId;
        string canonicalModel = picked.CanonicalId;

        Result result = await _host.ConfigStore.UpdateAsync(c =>
        {
            c.Provider = providerId;
            c.Model = canonicalModel;
            return c;
        }, CancellationToken.None).ConfigureAwait(false);

        if (result.IsSuccess)
        {
            _host.Bridge.AppendSystemLine($"✓ Model switched to {canonicalModel}");
            _host._status.Model = canonicalModel;
            if (_host.Screen.Sidebar is { } sb)
            {
                sb.State = sb.State with
                {
                    Model = canonicalModel,
                    ContextWindow = await _host.ResolveContextWindowAsync(providerId, modelId, CancellationToken.None).ConfigureAwait(false),
                };
            }

            _host._selection.Clear();
            var agentDef = _host.AgentRegistry.GetAgent(AgentName.Create(_host.SessionModel.Agent));
            if (agentDef.IsSuccess)
            {
                Session updated = _host.SessionModel with { ProviderId = providerId, Model = modelId };
                _host.SessionModel = updated;
                _host.Agent.Initialize(updated, agentDef.Value.WithModel(modelId, providerId));
                _ = _host._replStore.Dispatch(new HarborAppMsg.ConfigureRuntime(updated.Model, providerId, updated.Agent));
            }
            else
            {
                _host.Bridge.AppendSystemLine($"! Model saved, but active agent rebind failed: {agentDef.Error}");
            }
        }
        else
        {
            _host.Bridge.AppendSystemLine($"✗ Failed: {result.Error}");
        }

        _host._replStore.DamageAll();
        _host._wake.Writer.TryWrite(null);
    }

    bool IModelPickerHostPort.IsAgentRunning => _host.Agent.IsRunning();

    string IModelPickerHostPort.CurrentProviderId => _host.SessionModel.ProviderId;

    string IModelPickerHostPort.CurrentModelId => _host.SessionModel.Model;

    Task<IReadOnlyList<ModelPickerProviderInfo>> IModelPickerHostPort.BuildProvidersAsync(CancellationToken ct) =>
        BuildProvidersAsync(ct);

    void IModelPickerHostPort.PrepareForOpen()
    {
        _host._palette.Controller.Hide();
        if (_host.Overlays.SessionPicker.Visible)
        {
            _host.Overlays.SessionPicker.Hide();
        }
    }

    Task IModelPickerHostPort.ApplySelectionAsync(ModelPickerModel model, CancellationToken ct) =>
        ApplySelectionAsync(model);

    void IModelPickerHostPort.AppendSystemLine(string line) => _host.Bridge.AppendSystemLine(line);

    void IModelPickerHostPort.WakeUp() => _host._wake.Writer.TryWrite(null);

    void IModelPickerHostPort.ReportSelectionFailure(Exception error) =>
        CellForgeReplRunnerLog.ModelPickerSwitchFailed(_host.Log, error);

    void IModelPickerHostPort.ReportLoadFailure(Exception error) =>
        CellForgeReplRunnerLog.ModelPickerLoadFailed(_host.Log, error);

    ModelPickerModel IModelPickerCatalogProjector.Project(ModelInfo model, bool isLocalProvider)
    {
        ModelCatalogDisplayRow row = ModelCatalogDisplay.Project(model, isLocalProvider);
        return new ModelPickerModel(
            row.ModelId,
            row.ProviderId,
            row.DisplayName,
            row.ContextWindow,
            row.PriceText,
            row.IsFree,
            row.IsLocalProvider);
    }
}
