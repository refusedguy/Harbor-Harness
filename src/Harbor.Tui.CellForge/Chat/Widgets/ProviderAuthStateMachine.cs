using System.Text;

namespace Harbor.Tui.CellForge.Widgets;

/// <summary>
///     Owns the provider auth form state machine: providers and filter, selection,
///     key buffer, phase/confirmation, errors/notices and pending save/remove
///     requests. Transitions report focus changes through the optional sink; the
///     overlay owns key/mouse focus and paints from this state.
/// </summary>
internal sealed class ProviderAuthStateMachine
{
    internal const string StoragePathBase = "~/.harbor/config.json";
    internal const string StoragePathArrow = "→";

    private readonly List<ProviderAuthProvider> _providers = new();
    private readonly List<int> _filtered = new();
    private readonly Action<ProviderAuthFocusTarget>? _focusSink;
    private string _query = string.Empty;
    private int _selectedIndex = -1;
    private string _selectedProviderId = string.Empty;
    private string _key = string.Empty;
    private string _errorMessage = string.Empty;
    private string? _failedRemoveProviderId;
    private string _notice = string.Empty;
    private ProviderAuthState _state = ProviderAuthState.Entry;
    private ProviderAuthConfirm _confirm = ProviderAuthConfirm.None;
    private ProviderAuthSaveRequest? _pendingSave;
    private ProviderAuthRemoveRequest? _pendingRemove;

    internal ProviderAuthStateMachine(Action<ProviderAuthFocusTarget>? focusSink = null)
    {
        _focusSink = focusSink;
    }

    internal ProviderAuthState State => _state;

    internal ProviderAuthConfirm Confirmation => _confirm;

    internal string Query => _query;

    internal int SelectedIndex => _selectedIndex;

    internal string SelectedProviderId => _selectedProviderId;

    internal string KeyFieldMask => new string('•', _key.Length);

    internal int KeyLength => _key.Length;

    internal string ErrorMessage => _errorMessage;

    internal string InlineNotice => _notice;

    internal bool IsRemovingKey => _pendingRemove is not null;

    internal bool IsKeyEntryState => _state is ProviderAuthState.Entry or ProviderAuthState.Error;

    internal string ResolvedKeyPageUrl => SelectedProvider?.ResolvedKeyPageUrl ?? string.Empty;

    internal string KeyStorageNote
    {
        get
        {
            ProviderAuthProvider? selected = SelectedProvider;
            return selected is null
                ? $"{StoragePathBase} {StoragePathArrow} apiKeys"
                : $"{StoragePathBase} {StoragePathArrow} apiKeys.{selected.Id}";
        }
    }

    internal IReadOnlyList<ProviderAuthProvider> Providers => _providers;

    internal int FilteredCount => _filtered.Count;

    internal IReadOnlyList<ProviderAuthProvider> FilteredProviders
    {
        get
        {
            var result = new List<ProviderAuthProvider>(_filtered.Count);
            for (int i = 0; i < _filtered.Count; i++)
            {
                result.Add(_providers[_filtered[i]]);
            }

            return result;
        }
    }

    internal ProviderAuthProvider? SelectedProvider
    {
        get
        {
            if (_selectedProviderId.Length == 0)
            {
                return null;
            }

            for (int i = 0; i < _providers.Count; i++)
            {
                if (string.Equals(_providers[i].Id, _selectedProviderId, StringComparison.OrdinalIgnoreCase))
                {
                    return _providers[i];
                }
            }

            return null;
        }
    }

    internal ProviderAuthProvider FilteredProviderAt(int filteredIndex) => _providers[_filtered[filteredIndex]];

    internal void Show(IReadOnlyList<ProviderAuthProvider> providers, string? initialProviderId = null)
    {
        ArgumentNullException.ThrowIfNull(providers);
        _providers.Clear();
        for (int i = 0; i < providers.Count; i++)
        {
            _providers.Add(providers[i]);
        }

        _query = string.Empty;
        _key = string.Empty;
        _errorMessage = string.Empty;
        _failedRemoveProviderId = null;
        _notice = string.Empty;
        _confirm = ProviderAuthConfirm.None;
        _pendingSave = null;
        _pendingRemove = null;
        RebuildFilter();

        int index = 0;
        if (!string.IsNullOrWhiteSpace(initialProviderId))
        {
            for (int i = 0; i < _filtered.Count; i++)
            {
                if (string.Equals(_providers[_filtered[i]].Id, initialProviderId, StringComparison.OrdinalIgnoreCase))
                {
                    index = i;
                    break;
                }
            }
        }

        if (_filtered.Count == 0)
        {
            _selectedIndex = -1;
            _selectedProviderId = string.Empty;
            _state = ProviderAuthState.Entry;
            _focusSink?.Invoke(ProviderAuthFocusTarget.ProviderList);
            return;
        }

        SelectFiltered(index, focusKeyField: true, clearKey: true);
    }

    internal void Hide()
    {
        _key = string.Empty;
        _query = string.Empty;
        _errorMessage = string.Empty;
        _failedRemoveProviderId = null;
        _notice = string.Empty;
        _confirm = ProviderAuthConfirm.None;
        _pendingSave = null;
        _pendingRemove = null;
        _state = ProviderAuthState.Entry;
        _providers.Clear();
        _filtered.Clear();
        _selectedIndex = -1;
        _selectedProviderId = string.Empty;
        _focusSink?.Invoke(ProviderAuthFocusTarget.KeyField);
    }

    internal ProviderAuthSaveRequest? TakePendingSave()
    {
        ProviderAuthSaveRequest? request = _pendingSave;
        _pendingSave = null;
        return request;
    }

    internal ProviderAuthRemoveRequest? TakePendingRemove()
    {
        ProviderAuthRemoveRequest? request = _pendingRemove;
        _pendingRemove = null;
        return request;
    }

    internal void CompleteSave(string providerId, string key)
    {
        UpdateProvider(providerId, provider => provider with
        {
            HasKey = true,
            Fingerprint = ProviderKeyFingerprint.FromKey(key),
            LiveCheck = string.Empty,
        });

        if (string.Equals(_selectedProviderId, providerId, StringComparison.OrdinalIgnoreCase))
        {
            _state = ProviderAuthState.Saved;
            _confirm = ProviderAuthConfirm.None;
            _focusSink?.Invoke(ProviderAuthFocusTarget.Done);
            _key = string.Empty;
            _errorMessage = string.Empty;
            _failedRemoveProviderId = null;
            _notice = string.Empty;
        }
    }

    internal void FailSave(string error)
    {
        _state = ProviderAuthState.Error;
        _errorMessage = string.IsNullOrWhiteSpace(error) ? "Could not save API key" : error;
        _failedRemoveProviderId = null;
        _focusSink?.Invoke(ProviderAuthFocusTarget.KeyField);
        _notice = string.Empty;
    }

    internal void CompleteRemove(string providerId)
    {
        UpdateProvider(providerId, provider => provider with
        {
            HasKey = false,
            Fingerprint = null,
            LiveCheck = string.Empty,
        });

        if (string.Equals(_selectedProviderId, providerId, StringComparison.OrdinalIgnoreCase))
        {
            _state = ProviderAuthState.Entry;
            _confirm = ProviderAuthConfirm.None;
            _focusSink?.Invoke(ProviderAuthFocusTarget.KeyField);
            _key = string.Empty;
            _errorMessage = string.Empty;
            _failedRemoveProviderId = null;
            _notice = "Key removed.";
        }
    }

    internal void FailRemove(string providerId, string error)
    {
        _state = ProviderAuthState.Error;
        _errorMessage = string.IsNullOrWhiteSpace(error) ? "Could not remove API key" : error;
        _failedRemoveProviderId = providerId;
        _focusSink?.Invoke(ProviderAuthFocusTarget.KeyField);
        _notice = string.Empty;
    }

    internal void SetLiveCheck(string providerId, string text)
    {
        UpdateProvider(providerId, provider => provider with { LiveCheck = text });
    }

    internal void SetNotice(string notice)
    {
        _notice = notice;
    }

    internal void RemoveLastKeyChar()
    {
        if (!IsKeyEntryState || _key.Length == 0)
        {
            return;
        }

        _key = _key[..^1];
        _errorMessage = string.Empty;
        _notice = string.Empty;
    }

    internal void RemoveLastQueryChar()
    {
        if (_query.Length == 0)
        {
            return;
        }

        _query = _query[..^1];
        RebuildFilter();
        SelectFirstFiltered();
    }

    internal void AppendKeyChar(Rune rune)
    {
        _key += rune.ToString();
        _errorMessage = string.Empty;
        _notice = string.Empty;
    }

    internal void AppendQueryChar(Rune rune)
    {
        _query += rune.ToString();
        RebuildFilter();
        SelectFirstFiltered();
    }

    internal void PasteKey(string text)
    {
        if (_state is ProviderAuthState.Saving or ProviderAuthState.Saved)
        {
            return;
        }

        ProviderAuthProvider? selected = SelectedProvider;
        if (selected is null || !selected.IsAvailable || !selected.RequiresApiKey)
        {
            return;
        }

        string sanitized = SanitizeKeyPaste(text);
        if (sanitized.Length == 0)
        {
            return;
        }

        _key += sanitized;
        _errorMessage = string.Empty;
        _notice = string.Empty;
        _focusSink?.Invoke(ProviderAuthFocusTarget.KeyField);
    }

    internal static string SanitizeKeyPaste(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c is '\r' or '\n' || char.IsControl(c))
            {
                continue;
            }

            builder.Append(c);
        }

        return builder.ToString().Trim();
    }

    internal void MoveSelection(int delta)
    {
        if (_filtered.Count == 0)
        {
            return;
        }

        int next;
        if (delta == int.MinValue)
        {
            next = 0;
        }
        else if (delta == int.MaxValue)
        {
            next = _filtered.Count - 1;
        }
        else
        {
            next = Math.Clamp(_selectedIndex + delta, 0, _filtered.Count - 1);
        }

        _ = SelectFilteredCore(next, focusKeyField: false, clearKey: true);
        _focusSink?.Invoke(ProviderAuthFocusTarget.ProviderList);
    }

    internal void SelectFiltered(int filteredIndex, bool focusKeyField, bool clearKey)
    {
        ProviderAuthFocusTarget focus = SelectFilteredCore(filteredIndex, focusKeyField, clearKey);
        _focusSink?.Invoke(focus);
    }

    internal void SelectFirstFiltered()
    {
        if (_filtered.Count == 0)
        {
            _selectedIndex = -1;
            _selectedProviderId = string.Empty;
            _state = ProviderAuthState.Entry;
            _key = string.Empty;
            _focusSink?.Invoke(ProviderAuthFocusTarget.ProviderList);
            return;
        }

        _selectedIndex = 0;
        _ = SelectFilteredCore(0, focusKeyField: false, clearKey: true);
        _focusSink?.Invoke(ProviderAuthFocusTarget.ProviderList);
    }

    internal void BeginConfirmReplace()
    {
        _confirm = ProviderAuthConfirm.ReplaceKey;
        _focusSink?.Invoke(ProviderAuthFocusTarget.ConfirmReplace);
        _notice = string.Empty;
    }

    internal void BeginConfirmRemove()
    {
        _confirm = ProviderAuthConfirm.RemoveKey;
        _focusSink?.Invoke(ProviderAuthFocusTarget.ConfirmRemove);
        _notice = string.Empty;
    }

    internal void ApplyConfirmReplace()
    {
        _confirm = ProviderAuthConfirm.None;
        _state = ProviderAuthState.Entry;
        _key = string.Empty;
        _errorMessage = string.Empty;
        _notice = string.Empty;
        _focusSink?.Invoke(ProviderAuthFocusTarget.KeyField);
    }

    internal void ApplyConfirmRemove()
    {
        ProviderAuthProvider? selected = SelectedProvider;
        if (selected is null)
        {
            _confirm = ProviderAuthConfirm.None;
            return;
        }

        _confirm = ProviderAuthConfirm.None;
        _pendingRemove = new ProviderAuthRemoveRequest(selected.Id);
        _state = ProviderAuthState.Saving;
        _errorMessage = string.Empty;
        _notice = string.Empty;
    }

    internal void CancelConfirmation()
    {
        _confirm = ProviderAuthConfirm.None;
        _state = ProviderAuthState.Saved;
        _focusSink?.Invoke(ProviderAuthFocusTarget.Done);
    }

    internal void CancelError()
    {
        _state = ProviderAuthState.Entry;
        _errorMessage = string.Empty;
        _failedRemoveProviderId = null;
        _notice = string.Empty;
        _focusSink?.Invoke(ProviderAuthFocusTarget.KeyField);
    }

    internal void AttemptSave()
    {
        ProviderAuthProvider? selected = SelectedProvider;
        if (selected is null || !selected.RequiresApiKey || !selected.IsAvailable)
        {
            return;
        }

        string trimmed = _key.Trim();
        if (trimmed.Length == 0)
        {
            _errorMessage = "API key cannot be empty";
            _notice = string.Empty;
            _focusSink?.Invoke(ProviderAuthFocusTarget.KeyField);
            return;
        }

        _key = trimmed;
        _state = ProviderAuthState.Saving;
        _errorMessage = string.Empty;
        _notice = string.Empty;
        _failedRemoveProviderId = null;
        _pendingSave = new ProviderAuthSaveRequest(selected.Id, trimmed);
        _focusSink?.Invoke(ProviderAuthFocusTarget.KeyField);
    }

    internal void RetrySaveOrRemove()
    {
        if (_failedRemoveProviderId is { Length: > 0 } removeId)
        {
            _pendingRemove = new ProviderAuthRemoveRequest(removeId);
            _state = ProviderAuthState.Saving;
            return;
        }

        AttemptSave();
    }

    private ProviderAuthFocusTarget SelectFilteredCore(int filteredIndex, bool focusKeyField, bool clearKey)
    {
        if (filteredIndex < 0 || filteredIndex >= _filtered.Count)
        {
            _selectedIndex = -1;
            _selectedProviderId = string.Empty;
            _state = ProviderAuthState.Entry;
            if (clearKey)
            {
                _key = string.Empty;
            }

            return ProviderAuthFocusTarget.ProviderList;
        }

        _selectedIndex = filteredIndex;
        ProviderAuthProvider provider = _providers[_filtered[filteredIndex]];
        if (!string.Equals(_selectedProviderId, provider.Id, StringComparison.OrdinalIgnoreCase))
        {
            _selectedProviderId = provider.Id;
            _errorMessage = string.Empty;
            _failedRemoveProviderId = null;
            _notice = string.Empty;
            _confirm = ProviderAuthConfirm.None;
            if (clearKey)
            {
                _key = string.Empty;
            }
        }

        if (!provider.IsAvailable || !provider.RequiresApiKey)
        {
            _state = ProviderAuthState.Entry;
            return focusKeyField ? ProviderAuthFocusTarget.OpenKeyPage : ProviderAuthFocusTarget.ProviderList;
        }

        if (provider.HasKey)
        {
            _state = ProviderAuthState.Saved;
            _key = string.Empty;
            return ProviderAuthFocusTarget.Done;
        }

        _state = ProviderAuthState.Entry;
        return focusKeyField ? ProviderAuthFocusTarget.KeyField : ProviderAuthFocusTarget.ProviderList;
    }

    private void RebuildFilter()
    {
        _filtered.Clear();
        string q = _query.Trim();
        for (int i = 0; i < _providers.Count; i++)
        {
            ProviderAuthProvider provider = _providers[i];
            if (q.Length == 0
                || provider.Id.Contains(q, StringComparison.OrdinalIgnoreCase)
                || provider.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase)
                || provider.Description.Contains(q, StringComparison.OrdinalIgnoreCase))
            {
                _filtered.Add(i);
            }
        }
    }

    private void UpdateProvider(string providerId, Func<ProviderAuthProvider, ProviderAuthProvider> update)
    {
        for (int i = 0; i < _providers.Count; i++)
        {
            if (string.Equals(_providers[i].Id, providerId, StringComparison.OrdinalIgnoreCase))
            {
                _providers[i] = update(_providers[i]);
                return;
            }
        }
    }
}
