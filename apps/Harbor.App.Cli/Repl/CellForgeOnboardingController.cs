using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Providers;
using Harbor.Application.Configuration;
using Harbor.App.Cli.Repl.Commands;
using Harbor.Ipc;
using Harbor.Ui.App.Onboarding;
using Harbor.Ui.Framework.Rendering.Input;

namespace Harbor.App.Cli.Repl;

/// <summary>
///     Thin TUI adapter for first-run onboarding (ADR-088 S5): gathers the host
///     catalogues (providers/live models/agents/configured ids), forwards keys to
///     the app <see cref="OnboardingController" />, mirrors its dialog slice onto
///     <c>Screen.Dialog</c> for painting and appends its persisted outcome line.
/// </summary>
internal sealed class CellForgeOnboardingController
{
    private readonly CellForgeReplRunner _host;
    private readonly OnboardingController _controller;

    internal CellForgeOnboardingController(CellForgeReplRunner host)
    {
        _host = host;
        _controller = OnboardingController.Create(host.StoreState, host.SettingsClient);
    }

    internal OnboardingController Controller => _controller;

    /// <summary>True while the flow is up and owns the keyboard.</summary>
    internal bool Active => _controller.Active;

    /// <summary>
    /// Open the flow (the <c>/setup</c> entry). Always starts at Welcome — a
    /// finished run never resumes mid-step, it restarts.
    /// </summary>
    internal async Task OpenAsync(CancellationToken ct)
    {
        try
        {
            var host = (ITuiCommandSurface)_host;
            var catalogue = new List<OnboardingProvider>(ProviderPresets.All.Count);
            var configured = new List<string>();
            var liveProviders = new List<OnboardingProvider>();

            AuthStatusSnapshot? statuses = null;
            if (host is Harbor.App.Cli.Repl.CellForgeReplRunner runner && runner.SettingsClient is { } settings)
            {
                var status = await settings.GetAuthStatusAsync(ct).ConfigureAwait(false);
                if (status.IsFailure)
                {
                    _host.Bridge.AppendSystemLine($"! Could not read provider auth status: {status.Error}");
                }
                else
                {
                    statuses = status.Value;
                }
            }

            foreach (var preset in ProviderPresets.All)
            {
                var entry = new OnboardingProvider(
                    preset.Id, preset.DisplayName, preset.DefaultModel,
                    preset.RequiresApiKey, preset.SetupHint);
                catalogue.Add(entry);
                if (!preset.RequiresApiKey)
                {
                    continue;
                }

                bool hasKey;
                if (statuses is not null)
                {
                    hasKey = statuses.Providers.Any(p =>
                        p.Configured && string.Equals(p.ProviderId, preset.Id, StringComparison.OrdinalIgnoreCase));
                }
                else
                {
                    var existing = await host.AuthStore.GetApiKeyAsync(preset.Id, ct).ConfigureAwait(false);
                    hasKey = existing.IsSuccess;
                }

                if (!hasKey)
                {
                    continue;
                }

                configured.Add(preset.Id);
                liveProviders.Add(entry);
            }

            _controller.Start(
                catalogue,
                configured,
                await FetchLiveModelsAsync(host, liveProviders, ct).ConfigureAwait(false),
                SelectableAgents(host));
            if (_controller.IsComplete)
            {
                await FinishAsync(ct).ConfigureAwait(false);
                return;
            }

            SyncDialog();
            _host._wake.Writer.TryWrite(null);
        }
        catch (OperationCanceledException)
        {
            // Shutting down — never leave a half-opened flow behind.
            _controller.Cancel();
            SyncDialog();
        }
    }

    private static async Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> FetchLiveModelsAsync(
        ITuiCommandSurface host,
        IReadOnlyList<OnboardingProvider> catalogue,
        CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(IProviderHealthCheck.DefaultTimeout);
        var token = cts.Token;

        var tasks = new Task<(string Id, IReadOnlyList<string>? Models)>[catalogue.Count];
        for (int i = 0; i < catalogue.Count; i++)
        {
            string id = catalogue[i].Id;
            tasks[i] = FetchOneAsync(host, id, token);
        }

        var live = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        var results = await Task.WhenAll(tasks).ConfigureAwait(false);
        for (int i = 0; i < results.Length; i++)
        {
            if (results[i].Models is { Count: > 0 } models)
            {
                live[results[i].Id] = models;
            }
        }
        return live;
    }

    private static async Task<(string Id, IReadOnlyList<string>? Models)> FetchOneAsync(
        ITuiCommandSurface host,
        string providerId,
        CancellationToken ct)
    {
        try
        {
            var pid = ProviderId.TryCreate(providerId);
            if (pid.IsFailure)
            {
                return (providerId, null);
            }
            var models = await host.ProviderRegistry.GetModelsCachedAsync(pid.Value, ct).ConfigureAwait(false);
            if (models.IsFailure)
            {
                return (providerId, null);
            }
            var list = models.Value;
            if (list.Count == 0)
            {
                return (providerId, null);
            }
            var ids = new List<string>(list.Count);
            for (int i = 0; i < list.Count && ids.Count < OnboardingUiState.MaxListedEntries * 5; i++)
            {
                string id = list[i].Id;
                if (!string.IsNullOrWhiteSpace(id))
                {
                    ids.Add(id);
                }
            }
            return (providerId, ids.Count > 0 ? ids : null);
        }
        catch (OperationCanceledException)
        {
            return (providerId, null);
        }
        catch (Exception)
        {
            return (providerId, null);
        }
    }

    private static IReadOnlyList<OnboardingAgent> SelectableAgents(ITuiCommandSurface host)
    {
        var registered = host.AgentRegistry.GetAllAgents();
        if (registered.Count == 0)
        {
            return Array.Empty<OnboardingAgent>();
        }
        string? fallbackDisplay = null;
        var rest = new List<OnboardingAgent>(registered.Count);
        for (int i = 0; i < registered.Count; i++)
        {
            var agent = new OnboardingAgent(registered[i].Name.Value, registered[i].Description);
            if (string.Equals(agent.Id, AgentName.Fallback, StringComparison.OrdinalIgnoreCase))
            {
                fallbackDisplay = agent.DisplayName;
            }
            else
            {
                rest.Add(agent);
            }
        }
        rest.Sort(static (a, b) => string.CompareOrdinal(a.Id, b.Id));
        var ordered = new List<OnboardingAgent>(rest.Count + 1)
        {
            new(fallbackDisplay is null && rest.Count > 0 ? rest[0].Id : AgentName.Fallback,
                fallbackDisplay ?? (rest.Count > 0 ? rest[0].DisplayName : AgentName.Fallback)),
        };
        for (int i = 0; i < rest.Count; i++)
        {
            if (!string.Equals(rest[i].Id, ordered[0].Id, StringComparison.OrdinalIgnoreCase))
            {
                ordered.Add(rest[i]);
            }
        }
        return ordered;
    }

    /// <summary>
    /// Offer a key to the flow. Returns true only while the flow is (or was,
    /// for this key) active — a consumed key must not reach the composer.
    /// </summary>
    internal async Task<bool> HandleKeyAsync(KeyEvent key, CancellationToken ct)
    {
        if (!_controller.Active)
        {
            return false;
        }

        _ = _controller.HandleKey(key);
        if (_controller.IsComplete)
        {
            await FinishAsync(ct).ConfigureAwait(false);
            return true;
        }

        SyncDialog();
        return true;
    }

    private async Task FinishAsync(CancellationToken ct)
    {
        string line = await _controller.FinishAsync(ct).ConfigureAwait(false);
        _host.Bridge.AppendSystemLine(line);
        SyncDialog();
        _host._wake.Writer.TryWrite(null);
    }

    /// <summary>Copy the app dialog slice onto the screen's dialog overlay.</summary>
    private void SyncDialog()
    {
        if (_controller.State.IsActive)
        {
            OnboardingDialogState dialog = _controller.Dialog;
            if (_controller.Step == OnboardingStep.Auth)
            {
                dialog = dialog with { Input = _controller.Buffer.Mask };
            }

            _host.Screen.Dialog.SyncFrom(dialog);
        }
        else
        {
            _host.Screen.Dialog.Dismiss();
        }
    }
}
