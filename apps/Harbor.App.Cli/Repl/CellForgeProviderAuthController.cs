using System.Collections.Concurrent;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Providers;
using Harbor.Abstractions.Tools;
using Harbor.Application.Configuration;
using Harbor.Tui.CellForge.Widgets;

namespace Harbor.App.Cli.Repl;

/// <summary>
///     Host-side wiring for the provider auth modal: projects ProviderPresets +
///     AuthStore status into plain rows, persists saves/removes through AuthStore,
///     and feeds the optional non-blocking health probe back into the widget.
/// </summary>
internal sealed class CellForgeProviderAuthController
{
    private readonly CellForgeReplRunner _host;
    private readonly ConcurrentQueue<(string ProviderId, string Text)> _pendingLiveChecks = new();
    private ProviderAuthOverlay? _overlay;
    private ProviderAuthOverlayLayer? _layer;
    private readonly IUrlLauncher _urlLauncher = new SystemUrlLauncher();

    internal CellForgeProviderAuthController(CellForgeReplRunner host)
    {
        _host = host;
    }

    internal ProviderAuthOverlay Overlay => _overlay ??= CreateOverlay();

    internal ProviderAuthOverlayLayer Layer => _layer ??= new ProviderAuthOverlayLayer(Overlay);

    internal bool Visible => _overlay is { Visible: true };

    internal void SetShowHints(bool showHints)
    {
        if (_overlay is not null)
        {
            _overlay.ShowHints = showHints;
        }
    }

    private ProviderAuthOverlay CreateOverlay()
    {
        var overlay = new ProviderAuthOverlay { UrlLauncher = _urlLauncher };
        overlay.CopyRequested = text => TaskFireAndForget.Forget(
            _host.Annotate.CopyToClipboardAsync(text, CancellationToken.None),
            ex => CellForgeReplRunnerLog.ProviderAuthBackgroundFailed(_host.Log, ex));
        return overlay;
    }

    internal async Task OpenAsync(string? providerId, CancellationToken ct)
    {
        _host._palette.Model.Hide();
        if (_host.Overlays.SessionPicker.Visible)
        {
            _host.Overlays.SessionPicker.Hide();
        }

        var providers = new List<ProviderAuthProvider>(ProviderPresets.All.Count);
        foreach (ProviderPresets.Preset preset in ProviderPresets.All)
        {
            bool hasKey = false;
            ProviderKeyFingerprint? fingerprint = null;
            if (preset.RequiresApiKey)
            {
                var keyResult = await _host.AuthStore.GetApiKeyAsync(preset.Id, ct).ConfigureAwait(false);
                hasKey = keyResult.IsSuccess;
                var configKey = await _host.ConfigStore.GetApiKeyAsync(preset.Id, ct).ConfigureAwait(false);
                if (configKey.IsSuccess)
                {
                    string configValue = configKey.Value;
                    if (!string.IsNullOrWhiteSpace(configValue))
                    {
                        fingerprint = ProviderKeyFingerprint.FromKey(configValue);
                    }
                }
                else
                {
                    // No config-file key (env-only or unreadable); AuthStore already decided HasKey.
                }
            }

            providers.Add(new ProviderAuthProvider(
                preset.Id,
                preset.DisplayName,
                preset.Description,
                preset.RequiresApiKey,
                HasKey: hasKey,
                IsAvailable: true,
                KeyPageUrl: preset.KeyPageUrl,
                SetupHint: preset.SetupHint,
                Fingerprint: fingerprint));
        }

        Overlay.Show(providers, providerId);
        Overlay.ShowHints = _host.SettingsFlow.Current.Hints;
        _host._replStore.DamageAll();
        _host._wake.Writer.TryWrite(null);
    }

    internal async Task HandleKeyAsync(Harbor.Ui.Framework.Rendering.Input.KeyEvent key, CancellationToken ct)
    {
        if (!Visible)
        {
            return;
        }

        _ = Overlay.HandleKey(key);
        await DrainPendingAsync(ct).ConfigureAwait(false);
        _host._replStore.DamageAll();
        _host._wake.Writer.TryWrite(null);
    }

    internal bool HandlePaste(string text)
    {
        if (!Visible)
        {
            return false;
        }

        return Overlay.HandlePaste(text);
    }

    internal async Task<bool> TryHandleMouseAsync(int column, int row, CancellationToken ct)
    {
        if (!Visible)
        {
            return false;
        }

        bool handled = Overlay.TryHandleMouse(column, row);
        await DrainPendingAsync(ct).ConfigureAwait(false);
        _host._replStore.DamageAll();
        _host._wake.Writer.TryWrite(null);
        return handled;
    }

    internal void DrainPendingUpdates()
    {
        if (_overlay is null)
        {
            return;
        }

        while (_pendingLiveChecks.TryDequeue(out (string ProviderId, string Text) update))
        {
            _overlay.StateMachine.SetLiveCheck(update.ProviderId, update.Text);
        }
    }

    internal void CloseIfVisible()
    {
        if (_overlay is { Visible: true })
        {
            _overlay.Hide();
        }
    }

    private async Task DrainPendingAsync(CancellationToken ct)
    {
        ProviderAuthSaveRequest? save = Overlay.StateMachine.TakePendingSave();
        if (save is not null)
        {
            var result = await _host.AuthStore.SetApiKeyAsync(save.ProviderId, save.Key, ct).ConfigureAwait(false);
            if (result.IsSuccess)
            {
                Overlay.StateMachine.CompleteSave(save.ProviderId, save.Key);
                StartHealthCheck(_host.HealthCheck, save.ProviderId);
            }
            else
            {
                Overlay.StateMachine.FailSave(result.Error);
            }

            return;
        }

        ProviderAuthRemoveRequest? remove = Overlay.StateMachine.TakePendingRemove();
        if (remove is not null)
        {
            var result = await _host.AuthStore.RemoveApiKeyAsync(remove.ProviderId, ct).ConfigureAwait(false);
            if (result.IsSuccess)
            {
                Overlay.StateMachine.CompleteRemove(remove.ProviderId);
            }
            else
            {
                Overlay.StateMachine.FailRemove(remove.ProviderId, result.Error);
            }
        }
    }

    private void StartHealthCheck(IProviderHealthCheck? healthCheck, string providerId)
    {
        if (healthCheck is null)
        {
            Overlay.StateMachine.SetLiveCheck(providerId, "skipped (no health probe configured)");
            return;
        }

        Overlay.StateMachine.SetLiveCheck(providerId, "checking…");
        TaskFireAndForget.Forget(
            RunHealthCheckAsync(healthCheck, providerId),
            ex => CellForgeReplRunnerLog.ProviderAuthBackgroundFailed(_host.Log, ex));
    }

    private async Task RunHealthCheckAsync(IProviderHealthCheck healthCheck, string providerId)
    {
        string text;
        try
        {
            var parsed = ProviderId.TryCreate(providerId);
            if (parsed.IsSuccess)
            {
                using var timeout = new CancellationTokenSource(IProviderHealthCheck.DefaultTimeout);
                var result = await healthCheck.CheckAsync(parsed.Value, timeout.Token).ConfigureAwait(false);
                if (result.IsSuccess)
                {
                    ProviderHealth health = result.Value;
                    text = $"ok · {health.ModelsCount} model(s) reachable ({health.LatencyMs} ms)";
                }
                else
                {
                    text = $"failed — {result.Error} (key stays saved)";
                }
            }
            else
            {
                text = $"failed — {parsed.Error} (key stays saved)";
            }
        }
        catch (Exception ex)
        {
            text = $"failed — {ex.Message} (key stays saved)";
        }

        _pendingLiveChecks.Enqueue((providerId, text));
        _host._wake.Writer.TryWrite(null);
    }
}
