using System.Collections.Immutable;
using System.Text;

namespace Harbor.Ui.App.Auth;

/// <summary>
///     Immutable provider-auth modal state (ADR-088 S5). Holds only masked
///     summaries — key length, provider flags and fingerprints. The raw key
///     lives in <see cref="ProviderAuthSecretBuffer" /> outside the store, and
///     no field on this record may carry it.
/// </summary>
public sealed record ProviderAuthUiState
{
    public const string StoragePathBase = "~/.harbor/config.json";
    public const string StoragePathArrow = "→";

    public static readonly ProviderAuthUiState Empty = new();

    public bool Visible { get; init; }

    public ImmutableArray<ProviderAuthProvider> Providers { get; init; } = ImmutableArray<ProviderAuthProvider>.Empty;

    public string Query { get; init; } = string.Empty;

    public int SelectedIndex { get; init; } = -1;

    public string SelectedProviderId { get; init; } = string.Empty;

    public int KeyLength { get; init; }

    public ProviderAuthState State { get; init; } = ProviderAuthState.Entry;

    public ProviderAuthConfirm Confirmation { get; init; } = ProviderAuthConfirm.None;

    public ProviderAuthFocusTarget Focus { get; init; } = ProviderAuthFocusTarget.KeyField;

    public string ErrorMessage { get; init; } = string.Empty;

    public string InlineNotice { get; init; } = string.Empty;

    public string? FailedRemoveProviderId { get; init; }

    public string? PendingSaveProviderId { get; init; }

    public string? PendingRemoveProviderId { get; init; }

    public bool IsRemovingKey => PendingRemoveProviderId is not null;

    public bool IsKeyEntryState => State is ProviderAuthState.Entry or ProviderAuthState.Error;

    public string KeyFieldMask => new('•', Math.Max(0, KeyLength));

    public int FilteredCount
    {
        get
        {
            int count = 0;
            string q = Query.Trim();
            for (int i = 0; i < Providers.Length; i++)
            {
                if (Matches(Providers[i], q))
                {
                    count++;
                }
            }

            return count;
        }
    }

    public IReadOnlyList<ProviderAuthProvider> FilteredProviders
    {
        get
        {
            int count = FilteredCount;
            if (count == 0)
            {
                return Array.Empty<ProviderAuthProvider>();
            }

            var result = new List<ProviderAuthProvider>(count);
            string q = Query.Trim();
            for (int i = 0; i < Providers.Length; i++)
            {
                ProviderAuthProvider provider = Providers[i];
                if (Matches(provider, q))
                {
                    result.Add(provider);
                }
            }

            return result;
        }
    }

    public ProviderAuthProvider? SelectedProvider
    {
        get
        {
            if (SelectedProviderId.Length == 0)
            {
                return null;
            }

            for (int i = 0; i < Providers.Length; i++)
            {
                if (string.Equals(Providers[i].Id, SelectedProviderId, StringComparison.OrdinalIgnoreCase))
                {
                    return Providers[i];
                }
            }

            return null;
        }
    }

    public string ResolvedKeyPageUrl => SelectedProvider?.ResolvedKeyPageUrl ?? string.Empty;

    public string KeyStorageNote
    {
        get
        {
            ProviderAuthProvider? selected = SelectedProvider;
            return selected is null
                ? $"{StoragePathBase} {StoragePathArrow} apiKeys"
                : $"{StoragePathBase} {StoragePathArrow} apiKeys.{selected.Id}";
        }
    }

    public ProviderAuthProvider FilteredProviderAt(int filteredIndex)
    {
        string q = Query.Trim();
        int seen = 0;
        for (int i = 0; i < Providers.Length; i++)
        {
            if (!Matches(Providers[i], q))
            {
                continue;
            }

            if (seen == filteredIndex)
            {
                return Providers[i];
            }

            seen++;
        }

        throw new ArgumentOutOfRangeException(nameof(filteredIndex));
    }

    internal static bool Matches(ProviderAuthProvider provider, string query) =>
        query.Length == 0
        || provider.Id.Contains(query, StringComparison.OrdinalIgnoreCase)
        || provider.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase)
        || provider.Description.Contains(query, StringComparison.OrdinalIgnoreCase);
}

/// <summary>Pure transitions for the provider auth modal; never carries raw key text.</summary>
public abstract record ProviderAuthMsg
{
    public sealed record Show(ImmutableArray<ProviderAuthProvider> Providers, string? InitialProviderId = null) : ProviderAuthMsg;

    public sealed record Hide : ProviderAuthMsg;

    public sealed record KeyLengthChanged(int KeyLength) : ProviderAuthMsg;

    public sealed record PasteKey(int KeyLength) : ProviderAuthMsg;

    public sealed record RemoveLastKey(int KeyLength) : ProviderAuthMsg;

    public sealed record AppendQueryChar(Rune Rune) : ProviderAuthMsg;

    public sealed record RemoveLastQueryChar : ProviderAuthMsg;

    public sealed record MoveSelection(int Delta) : ProviderAuthMsg;

    public sealed record SelectFiltered(int FilteredIndex, bool FocusKeyField, bool ClearKey) : ProviderAuthMsg;

    public sealed record SelectFirstFiltered : ProviderAuthMsg;

    public sealed record BeginConfirmReplace : ProviderAuthMsg;

    public sealed record BeginConfirmRemove : ProviderAuthMsg;

    public sealed record ApplyConfirmReplace : ProviderAuthMsg;

    public sealed record ApplyConfirmRemove : ProviderAuthMsg;

    public sealed record CancelConfirmation : ProviderAuthMsg;

    public sealed record CancelError : ProviderAuthMsg;

    public sealed record AttemptSave(int KeyLength) : ProviderAuthMsg;

    public sealed record CompleteSave(string ProviderId, ProviderKeyFingerprint Fingerprint) : ProviderAuthMsg;

    public sealed record FailSave(string Error) : ProviderAuthMsg;

    public sealed record CompleteRemove(string ProviderId) : ProviderAuthMsg;

    public sealed record FailRemove(string ProviderId, string Error) : ProviderAuthMsg;

    public sealed record SetLiveCheck(string ProviderId, string Text) : ProviderAuthMsg;

    public sealed record SetNotice(string Notice) : ProviderAuthMsg;

    public sealed record SetFocus(ProviderAuthFocusTarget Focus) : ProviderAuthMsg;

    public sealed record RetrySaveOrRemove(int KeyLength) : ProviderAuthMsg;
}

/// <summary>Pure reducer for <see cref="ProviderAuthUiState" />.</summary>
public static class ProviderAuthReducer
{
    public static ProviderAuthUiState Reduce(ProviderAuthUiState state, ProviderAuthMsg msg) => msg switch
    {
        ProviderAuthMsg.Show show => Show(state, show.Providers, show.InitialProviderId),
        ProviderAuthMsg.Hide => ProviderAuthUiState.Empty with { Visible = false, Focus = ProviderAuthFocusTarget.KeyField },
        ProviderAuthMsg.KeyLengthChanged key => state with
        {
            KeyLength = Math.Max(0, key.KeyLength),
            ErrorMessage = string.Empty,
            InlineNotice = string.Empty,
        },
        ProviderAuthMsg.PasteKey paste => state with
        {
            KeyLength = Math.Max(0, paste.KeyLength),
            ErrorMessage = string.Empty,
            InlineNotice = string.Empty,
            Focus = ProviderAuthFocusTarget.KeyField,
        },
        ProviderAuthMsg.RemoveLastKey remove => !state.IsKeyEntryState || state.KeyLength == 0
            ? state
            : state with
            {
                KeyLength = Math.Max(0, remove.KeyLength),
                ErrorMessage = string.Empty,
                InlineNotice = string.Empty,
            },
        ProviderAuthMsg.AppendQueryChar append => AppendQuery(state, append.Rune.ToString()),
        ProviderAuthMsg.RemoveLastQueryChar remove => RemoveLastQuery(state),
        ProviderAuthMsg.MoveSelection move => MoveSelection(state, move.Delta),
        ProviderAuthMsg.SelectFiltered select => SelectFiltered(state, select.FilteredIndex, select.FocusKeyField, select.ClearKey),
        ProviderAuthMsg.SelectFirstFiltered first => SelectFirstFiltered(first: state),
        ProviderAuthMsg.BeginConfirmReplace replace => state with
        {
            Confirmation = ProviderAuthConfirm.ReplaceKey,
            Focus = ProviderAuthFocusTarget.ConfirmReplace,
            InlineNotice = string.Empty,
        },
        ProviderAuthMsg.BeginConfirmRemove remove => state with
        {
            Confirmation = ProviderAuthConfirm.RemoveKey,
            Focus = ProviderAuthFocusTarget.ConfirmRemove,
            InlineNotice = string.Empty,
        },
        ProviderAuthMsg.ApplyConfirmReplace => state with
        {
            Confirmation = ProviderAuthConfirm.None,
            State = ProviderAuthState.Entry,
            KeyLength = 0,
            ErrorMessage = string.Empty,
            InlineNotice = string.Empty,
            Focus = ProviderAuthFocusTarget.KeyField,
        },
        ProviderAuthMsg.ApplyConfirmRemove remove => ApplyConfirmRemove(state),
        ProviderAuthMsg.CancelConfirmation => state with
        {
            Confirmation = ProviderAuthConfirm.None,
            State = ProviderAuthState.Saved,
            Focus = ProviderAuthFocusTarget.Done,
        },
        ProviderAuthMsg.CancelError => state with
        {
            State = ProviderAuthState.Entry,
            ErrorMessage = string.Empty,
            FailedRemoveProviderId = null,
            InlineNotice = string.Empty,
            Focus = ProviderAuthFocusTarget.KeyField,
        },
        ProviderAuthMsg.AttemptSave save => AttemptSave(state, save.KeyLength),
        ProviderAuthMsg.CompleteSave save => CompleteSave(state, save.ProviderId, save.Fingerprint),
        ProviderAuthMsg.FailSave fail => state with
        {
            State = ProviderAuthState.Error,
            ErrorMessage = string.IsNullOrWhiteSpace(fail.Error) ? "Could not save API key" : fail.Error,
            FailedRemoveProviderId = null,
            Focus = ProviderAuthFocusTarget.KeyField,
            InlineNotice = string.Empty,
            PendingSaveProviderId = null,
        },
        ProviderAuthMsg.CompleteRemove remove => CompleteRemove(state, remove.ProviderId),
        ProviderAuthMsg.FailRemove fail => state with
        {
            State = ProviderAuthState.Error,
            ErrorMessage = string.IsNullOrWhiteSpace(fail.Error) ? "Could not remove API key" : fail.Error,
            FailedRemoveProviderId = fail.ProviderId,
            Focus = ProviderAuthFocusTarget.KeyField,
            InlineNotice = string.Empty,
            PendingRemoveProviderId = null,
        },
        ProviderAuthMsg.SetLiveCheck live => state with
        {
            Providers = UpdateProvider(state.Providers, live.ProviderId, p => p with { LiveCheck = live.Text }),
        },
        ProviderAuthMsg.SetNotice notice => state with { InlineNotice = notice },
        ProviderAuthMsg.SetFocus focus => state with { Focus = focus.Focus },
        ProviderAuthMsg.RetrySaveOrRemove retry => RetrySaveOrRemove(state, retry.KeyLength),
        _ => state,
    };

    private static ProviderAuthUiState Show(ProviderAuthUiState state, ImmutableArray<ProviderAuthProvider> providers, string? initialProviderId)
    {
        var next = state with
        {
            Visible = true,
            Providers = providers,
            Query = string.Empty,
            KeyLength = 0,
            ErrorMessage = string.Empty,
            FailedRemoveProviderId = null,
            InlineNotice = string.Empty,
            Confirmation = ProviderAuthConfirm.None,
            PendingSaveProviderId = null,
            PendingRemoveProviderId = null,
        };
        if (next.FilteredCount == 0)
        {
            return next with
            {
                SelectedIndex = -1,
                SelectedProviderId = string.Empty,
                State = ProviderAuthState.Entry,
                Focus = ProviderAuthFocusTarget.ProviderList,
            };
        }

        int index = 0;
        if (!string.IsNullOrWhiteSpace(initialProviderId))
        {
            for (int i = 0; i < next.FilteredCount; i++)
            {
                if (string.Equals(next.FilteredProviderAt(i).Id, initialProviderId, StringComparison.OrdinalIgnoreCase))
                {
                    index = i;
                    break;
                }
            }
        }

        return SelectFilteredCore(next, index, focusKeyField: true, clearKey: true);
    }

    private static ProviderAuthUiState AppendQuery(ProviderAuthUiState state, string text)
    {
        var next = state with { Query = state.Query + text };
        next = SelectFirstFilteredCore(next);
        return next with { Focus = ProviderAuthFocusTarget.ProviderList };
    }

    private static ProviderAuthUiState RemoveLastQuery(ProviderAuthUiState state)
    {
        if (state.Query.Length == 0)
        {
            return state;
        }

        var next = state with { Query = state.Query[..^1] };
        next = SelectFirstFilteredCore(next);
        return next with { Focus = ProviderAuthFocusTarget.ProviderList };
    }

    private static ProviderAuthUiState MoveSelection(ProviderAuthUiState state, int delta)
    {
        int count = state.FilteredCount;
        if (count == 0)
        {
            return state;
        }

        int next;
        if (delta == int.MinValue)
        {
            next = 0;
        }
        else if (delta == int.MaxValue)
        {
            next = count - 1;
        }
        else
        {
            next = Math.Clamp(state.SelectedIndex + delta, 0, count - 1);
        }

        var selected = SelectFilteredCore(state, next, focusKeyField: false, clearKey: true);
        return selected with { Focus = ProviderAuthFocusTarget.ProviderList };
    }

    private static ProviderAuthUiState SelectFiltered(ProviderAuthUiState state, int filteredIndex, bool focusKeyField, bool clearKey)
    {
        var next = SelectFilteredCore(state, filteredIndex, focusKeyField, clearKey);
        return next with { Focus = next.Focus };
    }

    private static ProviderAuthUiState SelectFirstFiltered(ProviderAuthUiState state) =>
        SelectFirstFilteredCore(state) with { Focus = ProviderAuthFocusTarget.ProviderList };

    private static ProviderAuthUiState SelectFirstFilteredCore(ProviderAuthUiState state)
    {
        if (state.FilteredCount == 0)
        {
            return state with
            {
                SelectedIndex = -1,
                SelectedProviderId = string.Empty,
                State = ProviderAuthState.Entry,
                KeyLength = 0,
                Focus = ProviderAuthFocusTarget.ProviderList,
            };
        }

        var next = SelectFilteredCore(state with { SelectedIndex = 0 }, 0, focusKeyField: false, clearKey: true);
        return next with { SelectedIndex = 0 };
    }

    private static ProviderAuthUiState SelectFilteredCore(ProviderAuthUiState state, int filteredIndex, bool focusKeyField, bool clearKey)
    {
        int count = state.FilteredCount;
        if (filteredIndex < 0 || filteredIndex >= count)
        {
            return state with
            {
                SelectedIndex = -1,
                SelectedProviderId = string.Empty,
                State = ProviderAuthState.Entry,
                KeyLength = clearKey ? 0 : state.KeyLength,
                Focus = ProviderAuthFocusTarget.ProviderList,
            };
        }

        ProviderAuthProvider provider = state.FilteredProviderAt(filteredIndex);
        var next = state with { SelectedIndex = filteredIndex };
        if (!string.Equals(state.SelectedProviderId, provider.Id, StringComparison.OrdinalIgnoreCase))
        {
            next = next with
            {
                SelectedProviderId = provider.Id,
                ErrorMessage = string.Empty,
                FailedRemoveProviderId = null,
                InlineNotice = string.Empty,
                Confirmation = ProviderAuthConfirm.None,
                KeyLength = clearKey ? 0 : next.KeyLength,
            };
        }

        if (!provider.IsAvailable || !provider.RequiresApiKey)
        {
            return next with
            {
                State = ProviderAuthState.Entry,
                Focus = focusKeyField ? ProviderAuthFocusTarget.OpenKeyPage : ProviderAuthFocusTarget.ProviderList,
            };
        }

        if (provider.HasKey)
        {
            return next with
            {
                State = ProviderAuthState.Saved,
                KeyLength = 0,
                Focus = ProviderAuthFocusTarget.Done,
            };
        }

        return next with
        {
            State = ProviderAuthState.Entry,
            Focus = focusKeyField ? ProviderAuthFocusTarget.KeyField : ProviderAuthFocusTarget.ProviderList,
        };
    }

    private static ProviderAuthUiState ApplyConfirmRemove(ProviderAuthUiState state)
    {
        ProviderAuthProvider? selected = state.SelectedProvider;
        if (selected is null)
        {
            return state with { Confirmation = ProviderAuthConfirm.None };
        }

        return state with
        {
            Confirmation = ProviderAuthConfirm.None,
            PendingRemoveProviderId = selected.Id,
            State = ProviderAuthState.Saving,
            ErrorMessage = string.Empty,
            InlineNotice = string.Empty,
        };
    }

    private static ProviderAuthUiState AttemptSave(ProviderAuthUiState state, int keyLength)
    {
        ProviderAuthProvider? selected = state.SelectedProvider;
        if (selected is null || !selected.RequiresApiKey || !selected.IsAvailable)
        {
            return state;
        }

        if (keyLength <= 0)
        {
            return state with
            {
                ErrorMessage = "API key cannot be empty",
                InlineNotice = string.Empty,
                Focus = ProviderAuthFocusTarget.KeyField,
            };
        }

        return state with
        {
            KeyLength = keyLength,
            State = ProviderAuthState.Saving,
            ErrorMessage = string.Empty,
            InlineNotice = string.Empty,
            FailedRemoveProviderId = null,
            PendingSaveProviderId = selected.Id,
            Focus = ProviderAuthFocusTarget.KeyField,
        };
    }

    private static ProviderAuthUiState RetrySaveOrRemove(ProviderAuthUiState state, int keyLength)
    {
        if (state.FailedRemoveProviderId is { Length: > 0 } removeId)
        {
            return state with
            {
                PendingRemoveProviderId = removeId,
                State = ProviderAuthState.Saving,
            };
        }

        return AttemptSave(state, keyLength);
    }

    private static ProviderAuthUiState CompleteSave(ProviderAuthUiState state, string providerId, ProviderKeyFingerprint fingerprint)
    {
        var next = state with
        {
            Providers = UpdateProvider(state.Providers, providerId, provider => provider with
            {
                HasKey = true,
                Fingerprint = fingerprint,
                LiveCheck = string.Empty,
            }),
            PendingSaveProviderId = string.Equals(state.PendingSaveProviderId, providerId, StringComparison.OrdinalIgnoreCase)
                ? null
                : state.PendingSaveProviderId,
        };

        if (string.Equals(state.SelectedProviderId, providerId, StringComparison.OrdinalIgnoreCase))
        {
            next = next with
            {
                State = ProviderAuthState.Saved,
                Confirmation = ProviderAuthConfirm.None,
                Focus = ProviderAuthFocusTarget.Done,
                KeyLength = 0,
                ErrorMessage = string.Empty,
                FailedRemoveProviderId = null,
                InlineNotice = string.Empty,
            };
        }

        return next;
    }

    private static ProviderAuthUiState CompleteRemove(ProviderAuthUiState state, string providerId)
    {
        var next = state with
        {
            Providers = UpdateProvider(state.Providers, providerId, provider => provider with
            {
                HasKey = false,
                Fingerprint = null,
                LiveCheck = string.Empty,
            }),
            PendingRemoveProviderId = string.Equals(state.PendingRemoveProviderId, providerId, StringComparison.OrdinalIgnoreCase)
                ? null
                : state.PendingRemoveProviderId,
        };

        if (string.Equals(state.SelectedProviderId, providerId, StringComparison.OrdinalIgnoreCase))
        {
            next = next with
            {
                State = ProviderAuthState.Entry,
                Confirmation = ProviderAuthConfirm.None,
                Focus = ProviderAuthFocusTarget.KeyField,
                KeyLength = 0,
                ErrorMessage = string.Empty,
                FailedRemoveProviderId = null,
                InlineNotice = "Key removed.",
            };
        }

        return next;
    }

    private static ImmutableArray<ProviderAuthProvider> UpdateProvider(
        ImmutableArray<ProviderAuthProvider> providers,
        string providerId,
        Func<ProviderAuthProvider, ProviderAuthProvider> update)
    {
        for (int i = 0; i < providers.Length; i++)
        {
            if (string.Equals(providers[i].Id, providerId, StringComparison.OrdinalIgnoreCase))
            {
                return providers.SetItem(i, update(providers[i]));
            }
        }

        return providers;
    }

    /// <summary>Key paste sanitizer: strips newlines/control characters and trims.</summary>
    public static string SanitizePaste(string? text)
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
}
