using Harbor.Abstractions.Tools;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.App.Auth;

namespace Harbor.Tui.CellForge.Host;

/// <summary>
///     Thin TUI adapter for the provider auth modal (ADR-088 S5): projects the
///     host preset catalogue, forwards keys/mouse/paste into the shared app
///     controller, and drains its masked status/effects. State and the raw-key
///     buffer live in <see cref="Harbor.Ui.App.Auth.ProviderAuthController" />.
/// </summary>
internal sealed class CellForgeProviderAuthController
{
    private readonly CellForgeReplRunner _host;
    private readonly ProviderAuthController _controller;
    private ProviderAuthOverlay? _overlay;
    private ProviderAuthOverlayLayer? _layer;
    private readonly IUrlLauncher _urlLauncher;

    internal CellForgeProviderAuthController(CellForgeReplRunner host)
    {
        _host = host;
        _urlLauncher = host.Ports.UrlLauncher;
        _controller = ProviderAuthController.Create(host.StoreState, host.SettingsClient, wake: () => host._wake.Writer.TryWrite(null));
    }

    internal ProviderAuthController Controller => _controller;

    internal ProviderAuthOverlay Overlay => _overlay ??= CreateOverlay();

    internal ProviderAuthOverlayLayer Layer => _layer ??= new ProviderAuthOverlayLayer(Overlay);

    internal bool Visible => _controller.Visible;

    internal void SetShowHints(bool showHints)
    {
        if (_overlay is not null)
        {
            _overlay.ShowHints = showHints;
        }
    }

    private ProviderAuthOverlay CreateOverlay()
    {
        var overlay = new ProviderAuthOverlay(_controller) { UrlLauncher = _urlLauncher };
        overlay.CopyRequested = text => TaskFireAndForget.Forget(
            _host.Annotate.CopyToClipboardAsync(text, CancellationToken.None),
            ex => CellForgeReplRunnerLog.ProviderAuthBackgroundFailed(_host.Log, ex));
        return overlay;
    }

    internal async Task OpenAsync(string? providerId, CancellationToken ct)
    {
        _host._palette.Controller.Hide();
        if (_host.Overlays.SessionPicker.Visible)
        {
            _host.Overlays.SessionPicker.Hide();
        }

        IReadOnlyList<ReplProviderPreset> source = _host.Catalog.Presets;
        var presets = new List<ProviderAuthPreset>(source.Count);
        for (int i = 0; i < source.Count; i++)
        {
            ReplProviderPreset preset = source[i];
            presets.Add(new ProviderAuthPreset(
                preset.Id,
                preset.DisplayName,
                preset.Description,
                preset.RequiresApiKey,
                preset.KeyPageUrl,
                preset.SetupHint));
        }

        await _controller.OpenAsync(presets, providerId, ct).ConfigureAwait(false);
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
        await _controller.DrainPendingAsync(ct).ConfigureAwait(false);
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
        await _controller.DrainPendingAsync(ct).ConfigureAwait(false);
        _host._replStore.DamageAll();
        _host._wake.Writer.TryWrite(null);
        return handled;
    }

    internal void DrainPendingUpdates() => _controller.DrainPendingUpdates();

    internal void CloseIfVisible()
    {
        if (Visible)
        {
            Overlay.Hide();
        }
    }
}
