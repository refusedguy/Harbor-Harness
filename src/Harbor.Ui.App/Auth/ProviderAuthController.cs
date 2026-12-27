using System.Text;
using System.Collections.Concurrent;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Tools;
using Harbor.Ipc;
using Harbor.Ui.App.State;

namespace Harbor.Ui.App.Auth;

/// <summary>
///     Renderer-neutral provider-auth controller (ADR-088 S5): owns the host
///     <see cref="ProviderAuthSecretBuffer" />, folds pure transitions into the
///     <see cref="HarborUiStore" /> and runs save/remove/test effects through
///     <see cref="IHarborSettingsClient" />. Raw keys never enter UI state.
/// </summary>
public sealed class ProviderAuthController
{
    private readonly HarborUiStore _store;
    private readonly IHarborSettingsClient? _settings;
    private readonly ProviderAuthSecretBuffer _buffer;
    private readonly Action? _wake;
    private readonly ConcurrentQueue<(string ProviderId, string Text)> _pendingLiveChecks = new();

    public ProviderAuthController(
        HarborUiStore store,
        ProviderAuthSecretBuffer? buffer = null,
        Action? wake = null)
        : this(store, settings: null, buffer, wake)
    {
    }

    private ProviderAuthController(
        HarborUiStore store,
        object? settings,
        ProviderAuthSecretBuffer? buffer,
        Action? wake)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _settings = settings as IHarborSettingsClient;
        if (settings is not null && _settings is null)
        {
            throw new ArgumentException("settings must implement IHarborSettingsClient", nameof(settings));
        }

        _buffer = buffer ?? new ProviderAuthSecretBuffer();
        _wake = wake;
    }

    /// <summary>Create a controller wired to the daemon-owned settings/auth client.</summary>
    public static ProviderAuthController Create(
        HarborUiStore store,
        IHarborSettingsClient? settings,
        ProviderAuthSecretBuffer? buffer = null,
        Action? wake = null) => new(store, settings, buffer, wake);

    /// <summary>Masked auth state projected from the store.</summary>
    public ProviderAuthUiState State => _store.State.ProviderAuth;

    /// <summary>True while the auth modal is visible.</summary>
    public bool Visible => State.Visible;

    /// <summary>Host-owned raw-key buffer (never stored in UI state).</summary>
    public ProviderAuthSecretBuffer Buffer => _buffer;

    public void Show(IReadOnlyList<ProviderAuthProvider> providers, string? initialProviderId = null)
    {
        ArgumentNullException.ThrowIfNull(providers);
        _buffer.Clear();
        Dispatch(new ProviderAuthMsg.Show([.. providers], initialProviderId));
    }

    /// <summary>
    ///     Load masked provider statuses through <see cref="IHarborSettingsClient" />
    ///     and open the modal over the host-supplied preset catalogue.
    /// </summary>
    public async Task OpenAsync(
        IReadOnlyList<ProviderAuthPreset> presets,
        string? initialProviderId,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(presets);
        var statuses = new Dictionary<string, ProviderAuthStatusInfo>(StringComparer.OrdinalIgnoreCase);
        if (_settings is not null)
        {
            Result<AuthStatusSnapshot> snapshot = await _settings.GetAuthStatusAsync(ct).ConfigureAwait(false);
            if (snapshot.IsSuccess)
            {
                foreach (ProviderAuthStatusInfo status in snapshot.Value.Providers)
                {
                    statuses[status.ProviderId] = status;
                }
            }
        }

        var rows = new List<ProviderAuthProvider>(presets.Count);
        for (int i = 0; i < presets.Count; i++)
        {
            ProviderAuthPreset preset = presets[i];
            bool hasKey = false;
            ProviderKeyFingerprint? fingerprint = null;
            if (preset.RequiresApiKey && statuses.TryGetValue(preset.Id, out ProviderAuthStatusInfo? status))
            {
                hasKey = status.Configured;
                fingerprint = hasKey
                    ? ProviderKeyFingerprint.FromMasked(status.KeyLength, status.MaskedKey)
                    : null;
            }

            rows.Add(new ProviderAuthProvider(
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

        Show(rows, initialProviderId);
    }

    public void Hide()
    {
        _buffer.Clear();
        Dispatch(new ProviderAuthMsg.Hide());
    }

    public void AppendKeyChar(Rune rune)
    {
        _buffer.Append(rune);
        Dispatch(new ProviderAuthMsg.KeyLengthChanged(_buffer.Length));
    }

    public void RemoveLastKeyChar()
    {
        if (!State.IsKeyEntryState || _buffer.Length == 0)
        {
            return;
        }

        _buffer.RemoveLast();
        Dispatch(new ProviderAuthMsg.RemoveLastKey(_buffer.Length));
    }

    public void PasteKey(string text)
    {
        if (State.State is ProviderAuthState.Saving or ProviderAuthState.Saved)
        {
            return;
        }

        ProviderAuthProvider? selected = State.SelectedProvider;
        if (selected is null || !selected.IsAvailable || !selected.RequiresApiKey)
        {
            return;
        }

        if (_buffer.AppendSanitized(text) == 0)
        {
            return;
        }

        Dispatch(new ProviderAuthMsg.PasteKey(_buffer.Length));
    }

    public void AppendQueryChar(Rune rune)
    {
        Dispatch(new ProviderAuthMsg.AppendQueryChar(rune));
        SyncAfterSelection();
    }

    public void RemoveLastQueryChar()
    {
        if (State.Query.Length == 0)
        {
            return;
        }

        Dispatch(new ProviderAuthMsg.RemoveLastQueryChar());
        SyncAfterSelection();
    }

    public void MoveSelection(int delta)
    {
        Dispatch(new ProviderAuthMsg.MoveSelection(delta));
        SyncAfterSelection();
    }

    public void SelectFiltered(int filteredIndex, bool focusKeyField, bool clearKey)
    {
        Dispatch(new ProviderAuthMsg.SelectFiltered(filteredIndex, focusKeyField, clearKey));
        SyncAfterSelection();
    }

    public void SelectFirstFiltered()
    {
        Dispatch(new ProviderAuthMsg.SelectFirstFiltered());
        SyncAfterSelection();
    }

    public void BeginConfirmReplace() => Dispatch(new ProviderAuthMsg.BeginConfirmReplace());

    public void BeginConfirmRemove() => Dispatch(new ProviderAuthMsg.BeginConfirmRemove());

    public void ApplyConfirmReplace()
    {
        Dispatch(new ProviderAuthMsg.ApplyConfirmReplace());
        _buffer.Clear();
    }

    public void ApplyConfirmRemove()
    {
        Dispatch(new ProviderAuthMsg.ApplyConfirmRemove());
        _buffer.Clear();
    }

    public void CancelConfirmation() => Dispatch(new ProviderAuthMsg.CancelConfirmation());

    public void CancelError() => Dispatch(new ProviderAuthMsg.CancelError());

    public void AttemptSave()
    {
        int trimmedLength = _buffer.Trimmed().Length;
        if (trimmedLength > 0)
        {
            _ = _buffer.Trim();
        }

        Dispatch(new ProviderAuthMsg.AttemptSave(trimmedLength));
    }

    public void RetrySaveOrRemove()
    {
        if (State.FailedRemoveProviderId is { Length: > 0 })
        {
            Dispatch(new ProviderAuthMsg.RetrySaveOrRemove(0));
        }
        else
        {
            AttemptSave();
        }
    }

    public async Task RetrySaveOrRemoveAsync(CancellationToken ct)
    {
        RetrySaveOrRemove();
        await DrainPendingAsync(ct).ConfigureAwait(false);
    }

    public void SetFocus(ProviderAuthFocusTarget focus) => Dispatch(new ProviderAuthMsg.SetFocus(focus));

    /// <summary>Complete a save with a non-secret fingerprint (tests / UiDebug / host completion).</summary>
    public void CompleteSave(string providerId, ProviderKeyFingerprint fingerprint)
    {
        bool selected = string.Equals(State.SelectedProviderId, providerId, StringComparison.OrdinalIgnoreCase);
        Dispatch(new ProviderAuthMsg.CompleteSave(providerId, fingerprint));
        if (selected)
        {
            _buffer.Clear();
        }
    }

    public void FailSave(string error) => Dispatch(new ProviderAuthMsg.FailSave(error));

    public void CompleteRemove(string providerId)
    {
        bool selected = string.Equals(State.SelectedProviderId, providerId, StringComparison.OrdinalIgnoreCase);
        Dispatch(new ProviderAuthMsg.CompleteRemove(providerId));
        if (selected)
        {
            _buffer.Clear();
        }
    }

    public void FailRemove(string providerId, string error) => Dispatch(new ProviderAuthMsg.FailRemove(providerId, error));

    public void SetLiveCheck(string providerId, string text) =>
        Dispatch(new ProviderAuthMsg.SetLiveCheck(providerId, text));

    public void SetNotice(string notice) => Dispatch(new ProviderAuthMsg.SetNotice(notice));

    /// <summary>Apply queued background test results onto the store.</summary>
    public void DrainPendingUpdates()
    {
        while (_pendingLiveChecks.TryDequeue(out (string ProviderId, string Text) update))
        {
            Dispatch(new ProviderAuthMsg.SetLiveCheck(update.ProviderId, update.Text));
        }
    }

    /// <summary>
    ///     Execute the pending daemon-bound save/remove request through
    ///     <see cref="IHarborSettingsClient" />. The raw key travels only from the
    ///     host buffer to that call.
    /// </summary>
    public async Task DrainPendingAsync(CancellationToken ct)
    {
        ProviderAuthUiState state = State;
        if (state.PendingSaveProviderId is { Length: > 0 } saveId)
        {
            if (_settings is null)
            {
                FailSave("Provider auth is unavailable in this host.");
                _buffer.Clear();
                return;
            }

            string key = _buffer.Trimmed();
            if (key.Length == 0)
            {
                FailSave("API key cannot be empty");
                return;
            }

            ProviderKeyFingerprint fingerprint = _buffer.Fingerprint();
            Result<ProviderAuthStatusInfo> result = await _settings
                .SetProviderApiKeyAsync(saveId, key, ct).ConfigureAwait(false);
            if (result.IsSuccess)
            {
                CompleteSave(saveId, fingerprint);
                StartLiveCheck(saveId);
            }
            else
            {
                FailSave(result.Error);
            }

            return;
        }

        if (state.PendingRemoveProviderId is { Length: > 0 } removeId)
        {
            if (_settings is null)
            {
                FailRemove(removeId, "Provider auth is unavailable in this host.");
                return;
            }

            Result<ProviderAuthStatusInfo> result = await _settings
                .ClearProviderApiKeyAsync(removeId, ct).ConfigureAwait(false);
            if (result.IsSuccess)
            {
                CompleteRemove(removeId);
            }
            else
            {
                FailRemove(removeId, result.Error);
            }
        }
    }

    private void StartLiveCheck(string providerId)
    {
        if (_settings is null)
        {
            SetLiveCheck(providerId, "skipped (no health probe configured)");
            return;
        }

        SetLiveCheck(providerId, "checking…");
        TaskFireAndForget.Forget(RunLiveCheckAsync(providerId));
    }

    private async Task RunLiveCheckAsync(string providerId)
    {
        string text;
        try
        {
            Result<ProviderTestResult> result = await _settings!
                .TestProviderAsync(providerId, CancellationToken.None).ConfigureAwait(false);
            if (result.IsSuccess)
            {
                ProviderTestResult probe = result.Value;
                text = probe.Ok
                    ? $"ok · {(string.IsNullOrWhiteSpace(probe.Model) ? "reachable" : probe.Model)} ({probe.LatencyMs} ms)"
                    : $"failed — {probe.Error ?? "connection test failed"} (key stays saved)";
            }
            else
            {
                text = $"failed — {result.Error} (key stays saved)";
            }
        }
        catch (Exception ex)
        {
            text = $"failed — {ex.Message} (key stays saved)";
        }

        _pendingLiveChecks.Enqueue((providerId, text));
        _wake?.Invoke();
    }

    private void SyncAfterSelection()
    {
        if (State.KeyLength == 0)
        {
            _buffer.Clear();
        }
    }

    private void Dispatch(ProviderAuthMsg msg) => _ = _store.Dispatch(new HarborAppMsg.ProviderAuth(msg));
}
