using System.Collections.Immutable;
using Harbor.Ui.Framework.Overlays;

namespace Harbor.Ui.App.ModelPicker;

/// <summary>
///     Pure reducer for <see cref="ModelPickerUiState" />. Every state transition
///     is a function of the current snapshot and a <see cref="ModelPickerMsg" />;
///     catalogue I/O and selection application live in
///     <see cref="ModelPickerController" />.
/// </summary>
public static class ModelPickerReducer
{
    /// <summary>Fold one model-picker message into the picker state.</summary>
    public static ModelPickerUiState Reduce(ModelPickerUiState state, ModelPickerMsg msg)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(msg);

        return msg switch
        {
            ModelPickerMsg.ShowLoading loading => ShowLoading(
                state, loading.Providers, loading.CurrentProviderId, loading.CurrentModelId),
            ModelPickerMsg.Show show => Show(
                state, show.Models, show.Providers, show.CurrentProviderId, show.CurrentModelId),
            ModelPickerMsg.ShowError error => ShowError(
                state, error.Error, error.Providers, error.CurrentProviderId, error.CurrentModelId),
            ModelPickerMsg.Close => Hide(state),
            ModelPickerMsg.SetCurrentModel current => state with
            {
                CurrentProviderId = current.ProviderId ?? string.Empty,
                CurrentModelId = current.ModelId ?? string.Empty,
            },
            ModelPickerMsg.SetFavoriteProviders favorites => SetFavoriteProviders(state, favorites.ProviderIds),
            ModelPickerMsg.MoveRail rail => MoveRail(state, rail.Delta),
            ModelPickerMsg.SelectRailAt rail => SelectRailAt(state, rail.Index),
            ModelPickerMsg.MoveSelection selection => MoveSelection(state, selection.Delta),
            ModelPickerMsg.MoveSelectionPage page => MoveSelectionPage(state, page.Direction),
            ModelPickerMsg.MoveSelectionTo selection => MoveSelectionTo(state, selection.Index),
            ModelPickerMsg.ToggleFreeOnly => ToggleFreeOnly(state),
            ModelPickerMsg.ClearFreeOnly => ClearFreeOnly(state),
            ModelPickerMsg.AppendQuery query => AppendQuery(state, query.Text),
            ModelPickerMsg.BackspaceQuery => RemoveLastQueryChar(state),
            ModelPickerMsg.ClearQuery => ClearQuery(state),
            ModelPickerMsg.SetViewportRows viewport => SetViewportRows(state, viewport.Rows),
            ModelPickerMsg.EnsureVisible => EnsureVisibleState(state),
            ModelPickerMsg.EnsureRailVisible rail => EnsureRailVisible(state, rail.Rows),
            ModelPickerMsg.CommitSelection commit => CommitSelection(state, commit.VisibleRowIndex),
            _ => state,
        };
    }

    private static ModelPickerUiState ShowLoading(
        ModelPickerUiState state,
        ImmutableArray<ModelPickerProviderInfo> providers,
        string currentProviderId,
        string currentModelId)
    {
        ModelPickerUiState next = ResetOpen(state, ModelPickerPhase.Loading, string.Empty, providers, currentProviderId, currentModelId);
        next = RebuildRecentAndFavoriteCaches(next);
        next = RebuildRail(next);
        return RebuildVisible(next, resetSelection: true);
    }

    private static ModelPickerUiState Show(
        ModelPickerUiState state,
        ImmutableArray<ModelPickerModel> models,
        ImmutableArray<ModelPickerProviderInfo> providers,
        string currentProviderId,
        string currentModelId)
    {
        ModelPickerUiState next = ResetOpen(state, ModelPickerPhase.Ready, string.Empty, providers, currentProviderId, currentModelId);
        next = BuildCatalog(next, models);
        next = RebuildRecentAndFavoriteCaches(next);
        next = RebuildRail(next);
        return RebuildVisible(next, resetSelection: true);
    }

    private static ModelPickerUiState ShowError(
        ModelPickerUiState state,
        string error,
        ImmutableArray<ModelPickerProviderInfo> providers,
        string currentProviderId,
        string currentModelId)
    {
        string message = string.IsNullOrWhiteSpace(error) ? "Unknown error" : error.Trim();
        ModelPickerUiState next = ResetOpen(state, ModelPickerPhase.Error, message, providers, currentProviderId, currentModelId);
        next = RebuildRecentAndFavoriteCaches(next);
        next = RebuildRail(next);
        return RebuildVisible(next, resetSelection: true);
    }

    private static ModelPickerUiState ResetOpen(
        ModelPickerUiState state,
        ModelPickerPhase phase,
        string error,
        ImmutableArray<ModelPickerProviderInfo> providersInput,
        string currentProviderId,
        string currentModelId)
    {
        var providers = new List<ModelPickerProviderInfo>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < providersInput.Length; i++)
        {
            ModelPickerProviderInfo info = providersInput[i];
            if (string.IsNullOrWhiteSpace(info.Id) || !seen.Add(info.Id))
            {
                continue;
            }

            providers.Add(info);
        }

        return state with
        {
            IsOpen = true,
            Phase = phase,
            ErrorMessage = error,
            Query = string.Empty,
            FreeOnly = false,
            Scope = ModelPickerScope.All,
            ActiveProviderId = string.Empty,
            ActiveRailIndex = 0,
            RailOffset = 0,
            SelectedIndex = 0,
            Offset = 0,
            ScopeTotalCount = 0,
            ScopeFreeCount = 0,
            CurrentProviderId = currentProviderId ?? string.Empty,
            CurrentModelId = currentModelId ?? string.Empty,
            Providers = [.. providers],
            Models = [],
            VisibleEntries = [],
            Rail = [],
            AllEntries = [],
            AllFreeEntries = [],
            ByProviderAll = ImmutableDictionary<string, ImmutableArray<ModelPickerEntry>>.Empty
                .WithComparers(StringComparer.OrdinalIgnoreCase),
            ByProviderFree = ImmutableDictionary<string, ImmutableArray<ModelPickerEntry>>.Empty
                .WithComparers(StringComparer.OrdinalIgnoreCase),
            RecentEntries = [],
            RecentFreeEntries = [],
            FavoriteEntries = [],
            FavoriteFreeEntries = [],
        };
    }

    private static ModelPickerUiState BuildCatalog(
        ModelPickerUiState state,
        ImmutableArray<ModelPickerModel> modelsInput)
    {
        var providers = new List<ModelPickerProviderInfo>(state.Providers);
        var providerMap = new Dictionary<string, ModelPickerProviderInfo>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < providers.Count; i++)
        {
            providerMap[providers[i].Id] = providers[i];
        }

        var all = new List<ModelPickerEntry>();
        var allFree = new List<ModelPickerEntry>();
        var storedModels = new List<ModelPickerModel>();
        var providerOrder = new List<string>();
        var providerLists = new Dictionary<string, List<ModelPickerEntry>>(StringComparer.OrdinalIgnoreCase);
        var providerFreeLists = new Dictionary<string, List<ModelPickerEntry>>(StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < modelsInput.Length; i++)
        {
            ModelPickerModel model = modelsInput[i];
            if (string.IsNullOrWhiteSpace(model.ProviderId) || string.IsNullOrWhiteSpace(model.ModelId))
            {
                continue;
            }

            providerMap.TryGetValue(model.ProviderId, out ModelPickerProviderInfo? known);
            bool local = model.IsLocalProvider || known?.IsLocal == true;
            if (local != model.IsLocalProvider)
            {
                model = model with { IsLocalProvider = local };
            }

            if (!providerMap.ContainsKey(model.ProviderId))
            {
                var info = new ModelPickerProviderInfo(model.ProviderId, model.ProviderId, false, true, local);
                providers.Add(info);
                providerMap[info.Id] = info;
            }

            storedModels.Add(model);
            ModelPickerEntry entry = ModelPickerEntry.FromModel(model);
            all.Add(entry);
            if (entry.IsFree)
            {
                allFree.Add(entry);
            }

            if (!providerLists.TryGetValue(model.ProviderId, out List<ModelPickerEntry>? list))
            {
                list = [];
                providerLists[model.ProviderId] = list;
                providerFreeLists[model.ProviderId] = [];
                providerOrder.Add(model.ProviderId);
            }

            list.Add(entry);
            if (entry.IsFree)
            {
                providerFreeLists[model.ProviderId].Add(entry);
            }
        }

        var byProviderAll = ImmutableDictionary.CreateBuilder<string, ImmutableArray<ModelPickerEntry>>(StringComparer.OrdinalIgnoreCase);
        var byProviderFree = ImmutableDictionary.CreateBuilder<string, ImmutableArray<ModelPickerEntry>>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < providerOrder.Count; i++)
        {
            string providerId = providerOrder[i];
            byProviderAll[providerId] = [.. providerLists[providerId]];
            byProviderFree[providerId] = [.. providerFreeLists[providerId]];
        }

        // Providers with no models still appear in the rail.
        for (int i = 0; i < providers.Count; i++)
        {
            string providerId = providers[i].Id;
            if (!byProviderAll.ContainsKey(providerId))
            {
                byProviderAll[providerId] = [];
                byProviderFree[providerId] = [];
            }
        }

        return state with
        {
            Providers = [.. providers],
            Models = [.. storedModels],
            AllEntries = [.. all],
            AllFreeEntries = [.. allFree],
            ByProviderAll = byProviderAll.ToImmutable(),
            ByProviderFree = byProviderFree.ToImmutable(),
        };
    }

    private static ModelPickerUiState RebuildRecentAndFavoriteCaches(ModelPickerUiState state)
    {
        var recentAll = new List<ModelPickerEntry>();
        var recentFree = new List<ModelPickerEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < state.RecentProviders.Length; i++)
        {
            string providerId = state.RecentProviders[i];
            if (!seen.Add(providerId))
            {
                continue;
            }

            if (state.ByProviderAll.TryGetValue(providerId, out ImmutableArray<ModelPickerEntry> all))
            {
                recentAll.AddRange(all);
            }

            if (state.ByProviderFree.TryGetValue(providerId, out ImmutableArray<ModelPickerEntry> free))
            {
                recentFree.AddRange(free);
            }
        }

        var favoriteAll = new List<ModelPickerEntry>();
        var favoriteFree = new List<ModelPickerEntry>();
        for (int i = 0; i < state.Providers.Length; i++)
        {
            string providerId = state.Providers[i].Id;
            if (!state.FavoriteProviders.Contains(providerId, StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }

            if (state.ByProviderAll.TryGetValue(providerId, out ImmutableArray<ModelPickerEntry> all))
            {
                favoriteAll.AddRange(all);
            }

            if (state.ByProviderFree.TryGetValue(providerId, out ImmutableArray<ModelPickerEntry> free))
            {
                favoriteFree.AddRange(free);
            }
        }

        // Favorites may name a provider discovered after SetFavoriteProviders.
        for (int i = 0; i < state.FavoriteProviders.Length; i++)
        {
            string providerId = state.FavoriteProviders[i];
            if (state.FindProvider(providerId) is not null)
            {
                continue;
            }

            if (state.ByProviderAll.TryGetValue(providerId, out ImmutableArray<ModelPickerEntry> all))
            {
                favoriteAll.AddRange(all);
            }

            if (state.ByProviderFree.TryGetValue(providerId, out ImmutableArray<ModelPickerEntry> free))
            {
                favoriteFree.AddRange(free);
            }
        }

        return state with
        {
            RecentEntries = [.. recentAll],
            RecentFreeEntries = [.. recentFree],
            FavoriteEntries = [.. favoriteAll],
            FavoriteFreeEntries = [.. favoriteFree],
        };
    }

    private static ModelPickerUiState RebuildRail(ModelPickerUiState state)
    {
        var rail = new List<ModelPickerRailItem>(state.Providers.Length + 3)
        {
            new(ModelPickerRailKind.All, string.Empty, "All providers", state.AllEntries.Length),
            new(ModelPickerRailKind.Recent, string.Empty, "Recent", state.RecentEntries.Length),
            new(ModelPickerRailKind.Favorites, string.Empty, "Favorites", state.FavoriteEntries.Length),
        };
        for (int i = 0; i < state.Providers.Length; i++)
        {
            ModelPickerProviderInfo provider = state.Providers[i];
            int count = state.ByProviderAll.TryGetValue(provider.Id, out ImmutableArray<ModelPickerEntry> rows)
                ? rows.Length
                : 0;
            rail.Add(new ModelPickerRailItem(ModelPickerRailKind.Provider, provider.Id, provider.Id, count));
        }

        return state with
        {
            Rail = [.. rail],
            ActiveRailIndex = FindRailIndex(state.Scope, state.ActiveProviderId, rail),
        };
    }

    private static int FindRailIndex(
        ModelPickerScope scope,
        string providerId,
        IReadOnlyList<ModelPickerRailItem> rail)
    {
        for (int i = 0; i < rail.Count; i++)
        {
            ModelPickerRailItem item = rail[i];
            if (scope == ModelPickerScope.Provider
                && item.Kind == ModelPickerRailKind.Provider
                && string.Equals(item.ProviderId, providerId, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }

            if (scope != ModelPickerScope.Provider
                && ((scope == ModelPickerScope.All && item.Kind == ModelPickerRailKind.All)
                    || (scope == ModelPickerScope.Recent && item.Kind == ModelPickerRailKind.Recent)
                    || (scope == ModelPickerScope.Favorites && item.Kind == ModelPickerRailKind.Favorites)))
            {
                return i;
            }
        }

        return 0;
    }

    private static ModelPickerUiState SelectRail(ModelPickerUiState state, ModelPickerRailItem item)
    {
        ModelPickerScope scope;
        string activeProvider;
        switch (item.Kind)
        {
            case ModelPickerRailKind.All:
                scope = ModelPickerScope.All;
                activeProvider = string.Empty;
                break;
            case ModelPickerRailKind.Recent:
                scope = ModelPickerScope.Recent;
                activeProvider = string.Empty;
                break;
            case ModelPickerRailKind.Favorites:
                scope = ModelPickerScope.Favorites;
                activeProvider = string.Empty;
                break;
            default:
                scope = ModelPickerScope.Provider;
                activeProvider = item.ProviderId;
                break;
        }

        int railIndex = FindRailIndex(scope, activeProvider, state.Rail);
        ModelPickerUiState next = state with
        {
            Scope = scope,
            ActiveProviderId = activeProvider,
            ActiveRailIndex = railIndex,
        };
        return RebuildVisible(next, resetSelection: true);
    }

    private static ModelPickerUiState MoveRail(ModelPickerUiState state, int delta)
    {
        if (state.Rail.IsEmpty)
        {
            return state;
        }

        int next = ((state.ActiveRailIndex + delta) % state.Rail.Length + state.Rail.Length) % state.Rail.Length;
        return SelectRail(state, state.Rail[next]);
    }

    private static ModelPickerUiState SelectRailAt(ModelPickerUiState state, int index)
    {
        if (index < 0 || index >= state.Rail.Length)
        {
            return state;
        }

        return SelectRail(state, state.Rail[index]);
    }

    private static ModelPickerUiState MoveSelection(ModelPickerUiState state, int delta)
    {
        if (state.VisibleEntries.IsEmpty)
        {
            return state;
        }

        int selected = Math.Clamp(state.SelectedIndex + delta, 0, state.VisibleEntries.Length - 1);
        if (selected == state.SelectedIndex)
        {
            return state;
        }

        return EnsureVisibleState(state with { SelectedIndex = selected });
    }

    private static ModelPickerUiState MoveSelectionPage(ModelPickerUiState state, int direction)
    {
        int page = Math.Max(1, state.LastVisibleRows);
        return MoveSelection(state, (direction < 0 ? -1 : 1) * page);
    }

    private static ModelPickerUiState MoveSelectionTo(ModelPickerUiState state, int index)
    {
        if (state.VisibleEntries.IsEmpty)
        {
            return state;
        }

        int selected = Math.Clamp(index, 0, state.VisibleEntries.Length - 1);
        if (selected == state.SelectedIndex)
        {
            return EnsureVisibleState(state);
        }

        return EnsureVisibleState(state with { SelectedIndex = selected });
    }

    private static ModelPickerUiState ToggleFreeOnly(ModelPickerUiState state)
    {
        ModelPickerUiState next = state with { FreeOnly = !state.FreeOnly };
        return RebuildVisible(next, resetSelection: true);
    }

    private static ModelPickerUiState ClearFreeOnly(ModelPickerUiState state)
    {
        if (!state.FreeOnly)
        {
            return state;
        }

        return RebuildVisible(state with { FreeOnly = false }, resetSelection: true);
    }

    private static ModelPickerUiState AppendQuery(ModelPickerUiState state, string text)
    {
        if (text.Length == 0)
        {
            return state;
        }

        return RebuildVisible(state with { Query = state.Query + text }, resetSelection: true);
    }

    private static ModelPickerUiState RemoveLastQueryChar(ModelPickerUiState state)
    {
        if (state.Query.Length == 0)
        {
            return state;
        }

        return RebuildVisible(state with { Query = state.Query[..^1] }, resetSelection: true);
    }

    private static ModelPickerUiState ClearQuery(ModelPickerUiState state)
    {
        if (state.Query.Length == 0)
        {
            return state;
        }

        return RebuildVisible(state with { Query = string.Empty }, resetSelection: true);
    }

    private static ModelPickerUiState SetViewportRows(ModelPickerUiState state, int rows)
    {
        int visibleRows = Math.Max(1, rows);
        if (visibleRows == state.LastVisibleRows)
        {
            return state;
        }

        return EnsureVisibleState(state with { LastVisibleRows = visibleRows });
    }

    private static ModelPickerUiState EnsureVisibleState(ModelPickerUiState state)
    {
        if (state.VisibleEntries.IsEmpty)
        {
            return state.Offset == 0 ? state : state with { Offset = 0 };
        }

        int viewport = Math.Max(1, state.LastVisibleRows);
        int selected = state.SelectedIndex;
        int offset = state.Offset;
        if (selected < offset)
        {
            offset = selected;
        }
        else if (selected >= offset + viewport)
        {
            offset = selected - viewport + 1;
        }

        offset = Math.Clamp(offset, 0, Math.Max(0, state.VisibleEntries.Length - viewport));
        return offset == state.Offset ? state : state with { Offset = offset };
    }

    private static ModelPickerUiState EnsureRailVisible(ModelPickerUiState state, int rows)
    {
        if (rows <= 0 || state.Rail.IsEmpty)
        {
            return state;
        }

        int offset = state.RailOffset;
        if (state.ActiveRailIndex < offset)
        {
            offset = state.ActiveRailIndex;
        }
        else if (state.ActiveRailIndex >= offset + rows)
        {
            offset = state.ActiveRailIndex - rows + 1;
        }

        offset = Math.Clamp(offset, 0, Math.Max(0, state.Rail.Length - rows));
        return offset == state.RailOffset ? state : state with { RailOffset = offset };
    }

    private static ModelPickerUiState CommitSelection(ModelPickerUiState state, int? visibleRowIndex)
    {
        if (state.VisibleEntries.IsEmpty)
        {
            return state;
        }

        int selected = visibleRowIndex is int index
            ? Math.Clamp(index, 0, state.VisibleEntries.Length - 1)
            : Math.Clamp(state.SelectedIndex, 0, state.VisibleEntries.Length - 1);
        ModelPickerEntry chosen = state.VisibleEntries[selected];
        ModelPickerUiState next = RememberRecent(state, chosen.Model.ProviderId);
        return next with
        {
            IsOpen = false,
            SelectedIndex = selected,
            VisibleEntries = [],
        };
    }

    private static ModelPickerUiState RememberRecent(ModelPickerUiState state, string providerId)
    {
        if (string.IsNullOrWhiteSpace(providerId))
        {
            return state;
        }

        var recent = new List<string>(state.RecentProviders.Length + 1);
        recent.Add(providerId);
        for (int i = 0; i < state.RecentProviders.Length; i++)
        {
            string existing = state.RecentProviders[i];
            if (string.Equals(existing, providerId, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            recent.Add(existing);
        }

        if (recent.Count > ModelPickerUiState.RecentLimit)
        {
            recent.RemoveRange(ModelPickerUiState.RecentLimit, recent.Count - ModelPickerUiState.RecentLimit);
        }

        ModelPickerUiState next = state with { RecentProviders = [.. recent] };
        next = RebuildRecentAndFavoriteCaches(next);
        return RebuildRail(next);
    }

    private static ModelPickerUiState SetFavoriteProviders(
        ModelPickerUiState state,
        ImmutableArray<string> providerIds)
    {
        var favorites = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < providerIds.Length; i++)
        {
            string id = providerIds[i];
            if (string.IsNullOrWhiteSpace(id))
            {
                continue;
            }

            string trimmed = id.Trim();
            if (seen.Add(trimmed))
            {
                favorites.Add(trimmed);
            }
        }

        ModelPickerUiState next = state with { FavoriteProviders = [.. favorites] };
        next = RebuildRecentAndFavoriteCaches(next);
        next = RebuildRail(next);
        return state.Scope == ModelPickerScope.Favorites
            ? RebuildVisible(next, resetSelection: true)
            : next;
    }

    private static ModelPickerUiState Hide(ModelPickerUiState state) =>
        state with
        {
            IsOpen = false,
            VisibleEntries = [],
            SelectedIndex = 0,
            Offset = 0,
        };

    private static ImmutableArray<ModelPickerEntry> CurrentBaseEntries(ModelPickerUiState state)
    {
        switch (state.Scope)
        {
            case ModelPickerScope.Recent:
                return state.FreeOnly ? state.RecentFreeEntries : state.RecentEntries;
            case ModelPickerScope.Favorites:
                return state.FreeOnly ? state.FavoriteFreeEntries : state.FavoriteEntries;
            case ModelPickerScope.Provider:
                if (state.ByProviderAll.TryGetValue(state.ActiveProviderId, out ImmutableArray<ModelPickerEntry> all))
                {
                    if (state.FreeOnly)
                    {
                        return state.ByProviderFree.TryGetValue(state.ActiveProviderId, out ImmutableArray<ModelPickerEntry> free)
                            ? free
                            : ImmutableArray<ModelPickerEntry>.Empty;
                    }

                    return all;
                }

                return ImmutableArray<ModelPickerEntry>.Empty;
            default:
                return state.FreeOnly ? state.AllFreeEntries : state.AllEntries;
        }
    }

    private static void ScopeCounts(ModelPickerUiState state, out int total, out int free)
    {
        switch (state.Scope)
        {
            case ModelPickerScope.Recent:
                total = state.RecentEntries.Length;
                free = state.RecentFreeEntries.Length;
                return;
            case ModelPickerScope.Favorites:
                total = state.FavoriteEntries.Length;
                free = state.FavoriteFreeEntries.Length;
                return;
            case ModelPickerScope.Provider:
                total = state.ByProviderAll.TryGetValue(state.ActiveProviderId, out ImmutableArray<ModelPickerEntry> all)
                    ? all.Length
                    : 0;
                free = state.ByProviderFree.TryGetValue(state.ActiveProviderId, out ImmutableArray<ModelPickerEntry> freeRows)
                    ? freeRows.Length
                    : 0;
                return;
            default:
                total = state.AllEntries.Length;
                free = state.AllFreeEntries.Length;
                return;
        }
    }

    private static ModelPickerUiState RebuildVisible(ModelPickerUiState state, bool resetSelection)
    {
        ImmutableArray<ModelPickerEntry> baseEntries = CurrentBaseEntries(state);
        ScopeCounts(state, out int total, out int free);

        string query = state.Query.Trim();
        ImmutableArray<ModelPickerEntry> visible;
        if (query.Length == 0)
        {
            visible = baseEntries;
        }
        else
        {
            var ranked = new List<(ModelPickerEntry Entry, int Score, int Index)>(baseEntries.Length);
            for (int i = 0; i < baseEntries.Length; i++)
            {
                ModelPickerEntry entry = baseEntries[i];
                int score = PanelFuzzy.Score(entry.SearchText, query);
                if (score >= 0)
                {
                    ranked.Add((entry, score, i));
                }
            }

            ranked.Sort(static (left, right) =>
            {
                int byScore = right.Score.CompareTo(left.Score);
                return byScore != 0 ? byScore : left.Index.CompareTo(right.Index);
            });

            var filtered = ImmutableArray.CreateBuilder<ModelPickerEntry>(ranked.Count);
            for (int i = 0; i < ranked.Count; i++)
            {
                filtered.Add(ranked[i].Entry);
            }

            visible = filtered.ToImmutable();
        }

        int selected = resetSelection ? 0 : state.SelectedIndex;
        int offset = resetSelection ? 0 : state.Offset;
        if (visible.IsEmpty)
        {
            selected = 0;
            offset = 0;
        }
        else
        {
            selected = Math.Clamp(selected, 0, visible.Length - 1);
        }

        ModelPickerUiState next = state with
        {
            VisibleEntries = visible,
            ScopeTotalCount = total,
            ScopeFreeCount = free,
            SelectedIndex = selected,
            Offset = offset,
        };
        return visible.IsEmpty ? next : EnsureVisibleState(next);
    }
}
