using CSharpFunctionalExtensions;
using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Tools;
using Harbor.Application.Configuration;
using Harbor.Application.Models;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.State;

namespace Harbor.App.Cli.Repl;

/// <summary>
///     Owns the unified model picker: lazy overlay/layer creation, the provider
///     snapshot and local-provider set, the async load generation guard, and
///     applying a picked model to config, session, sidebar and agent.
/// </summary>
internal sealed class ReplModelPickerController(CellForgeReplRunner host)
{
    private ModelPickerOverlay? _overlay;
    private ModelPickerOverlayLayer? _layer;
    private IReadOnlyList<ModelPickerProviderInfo> _providers = Array.Empty<ModelPickerProviderInfo>();
    private HashSet<string> _localProviders = new(StringComparer.OrdinalIgnoreCase);
    private int _generation;

    /// <summary>Unified model picker (/model, Ctrl+M, later Settings Model row).</summary>
    internal ModelPickerOverlay Overlay => _overlay ??= CreateOverlay();

    /// <summary>Overlay layer that paints and hit-tests the model picker.</summary>
    internal ModelPickerOverlayLayer Layer => _layer ??= new ModelPickerOverlayLayer(Overlay);

    /// <summary>True while the model picker is open.</summary>
    internal bool Visible => Overlay.Visible;

    private ModelPickerOverlay CreateOverlay()
    {
        var picker = new ModelPickerOverlay { ShowHints = host.SettingsFlow.Current.Hints };
        picker.OnSelect = selected => TaskFireAndForget.Forget(
            ApplySelectionAsync(selected),
            ex => CellForgeReplRunnerLog.ModelPickerSwitchFailed(host.Log, ex));
        picker.OnRetry = () => TaskFireAndForget.Forget(
            LoadAsync(CancellationToken.None),
            ex => CellForgeReplRunnerLog.ModelPickerLoadFailed(host.Log, ex));
        return picker;
    }

    internal void SetShowHints(bool showHints)
    {
        if (_overlay is not null)
        {
            _overlay.ShowHints = showHints;
        }
    }

    internal async Task OpenAsync(CancellationToken ct)
    {
        if (host.Agent.IsRunning())
        {
            host.Bridge.AppendSystemLine("⚠ Agent is busy — wait for completion or press Esc / Ctrl+C to abort.");
            host._wake.Writer.TryWrite(null);
            return;
        }

        host._palette.Model.Hide();
        if (host.Overlays.SessionPicker.Visible)
        {
            host.Overlays.SessionPicker.Hide();
        }

        _providers = await BuildProvidersAsync(ct).ConfigureAwait(false);
        var local = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < _providers.Count; i++)
        {
            if (_providers[i].IsLocal)
            {
                local.Add(_providers[i].Id);
            }
        }

        _localProviders = local;
        _generation++;
        Overlay.ShowLoading(_providers, host.SessionModel.ProviderId, host.SessionModel.Model);
        host._replStore.DamageAll();
        host._wake.Writer.TryWrite(null);
        await LoadAsync(ct).ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<ModelPickerProviderInfo>> BuildProvidersAsync(CancellationToken ct)
    {
        IReadOnlyDictionary<string, bool> keys;
        Result<IReadOnlyDictionary<string, bool>> listed = await host.AuthStore.ListApiKeysAsync(ct).ConfigureAwait(false);
        if (listed.IsSuccess)
        {
            keys = listed.Value;
        }
        else
        {
            host.Bridge.AppendSystemLine($"! Could not read provider keys: {listed.Error}");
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

        foreach (ProviderId pid in host.ProviderRegistry.GetRegisteredProviderIds())
        {
            if (string.IsNullOrWhiteSpace(pid.Value) || !seen.Add(pid.Value))
            {
                continue;
            }

            providers.Add(new ModelPickerProviderInfo(pid.Value, pid.Value, false, true, false));
        }

        return providers;
    }

    private async Task LoadAsync(CancellationToken ct)
    {
        int generation = _generation;
        Overlay.ShowLoading(_providers, host.SessionModel.ProviderId, host.SessionModel.Model);
        host._replStore.DamageAll();
        host._wake.Writer.TryWrite(null);

        Result<IReadOnlyList<ModelInfo>> loaded =
            await host.ProviderRegistry.GetAllModelsAsync(ct).ConfigureAwait(false);
        if (generation != _generation || !Overlay.Visible)
        {
            return;
        }

        if (loaded.IsFailure)
        {
            Overlay.ShowError(loaded.Error, _providers, host.SessionModel.ProviderId, host.SessionModel.Model);
            host._replStore.DamageAll();
            host._wake.Writer.TryWrite(null);
            return;
        }

        var models = new List<ModelPickerModel>(loaded.Value.Count);
        foreach (ModelInfo model in loaded.Value)
        {
            bool local = _localProviders.Contains(model.ProviderId);
            ModelCatalogDisplayRow row = ModelCatalogDisplay.Project(model, local);
            models.Add(new ModelPickerModel(
                row.ModelId,
                row.ProviderId,
                row.DisplayName,
                row.ContextWindow,
                row.PriceText,
                row.IsFree,
                row.IsLocalProvider));
        }

        Overlay.Show(models, _providers, host.SessionModel.ProviderId, host.SessionModel.Model);
        host._replStore.DamageAll();
        host._wake.Writer.TryWrite(null);
    }

    private async Task ApplySelectionAsync(ModelPickerModel picked)
    {
        string providerId = picked.ProviderId;
        string modelId = picked.ModelId;
        string canonicalModel = picked.CanonicalId;

        Result result = await host.ConfigStore.UpdateAsync(c =>
        {
            c.Provider = providerId;
            c.Model = canonicalModel;
            return c;
        }, CancellationToken.None).ConfigureAwait(false);

        if (result.IsSuccess)
        {
            host.Bridge.AppendSystemLine($"✓ Model switched to {canonicalModel}");
            host._status.Model = canonicalModel;
            if (host.Screen.Sidebar is { } sb)
            {
                sb.State = sb.State with
                {
                    Model = canonicalModel,
                    ContextWindow = await host.Lifecycle.ResolveContextWindowAsync(providerId, modelId, CancellationToken.None).ConfigureAwait(false),
                };
            }

            host._selection.Clear();
            var agentDef = host.AgentRegistry.GetAgent(AgentName.Create(host.SessionModel.Agent));
            if (agentDef.IsSuccess)
            {
                Session updated = host.SessionModel with { ProviderId = providerId, Model = modelId };
                host.SessionModel = updated;
                host.Agent.Initialize(updated, agentDef.Value.WithModel(modelId, providerId));
                _ = host._replStore.Dispatch(new ChatAppMsg.ConfigureRuntime(updated.Model, providerId, updated.Agent));
            }
            else
            {
                host.Bridge.AppendSystemLine($"! Model saved, but active agent rebind failed: {agentDef.Error}");
            }
        }
        else
        {
            host.Bridge.AppendSystemLine($"✗ Failed: {result.Error}");
        }

        host._replStore.DamageAll();
        host._wake.Writer.TryWrite(null);
    }
}
