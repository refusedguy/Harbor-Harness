using System.Globalization;
using System.Text;
using CSharpFunctionalExtensions;

namespace Harbor.Tui.CellForge.Widgets;

/// <summary>
///     Owns the model picker catalogue: providers and model entries, recent and
///     favorite caches, the provider rail, scope/free-only/query filtering,
///     selection, scroll offsets, phase/error state and readout text. The overlay
///     routes input and paints from this state.
/// </summary>
internal sealed class ModelPickerCatalogState
{
    private const int PageFallbackRows = 10;
    private const int RecentLimit = 8;

    private readonly List<ModelPickerEntry> _entries = [];
    private ModelPickerEntry[] _allEntries = [];
    private ModelPickerEntry[] _allFreeEntries = [];
    private readonly Dictionary<string, ModelPickerEntry[]> _byProviderAll = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ModelPickerEntry[]> _byProviderFree = new(StringComparer.OrdinalIgnoreCase);
    private ModelPickerEntry[] _recentEntries = [];
    private ModelPickerEntry[] _recentFreeEntries = [];
    private ModelPickerEntry[] _favoriteEntries = [];
    private ModelPickerEntry[] _favoriteFreeEntries = [];
    private readonly List<ModelPickerProviderInfo> _providers = [];
    private readonly Dictionary<string, ModelPickerProviderInfo> _providerMap = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _recentProviders = [];
    private readonly HashSet<string> _favoriteProviders = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<ModelPickerRailItem> _rail = [];

    private IReadOnlyList<ModelPickerEntry> _visible = Array.Empty<ModelPickerEntry>();
    private string _query = string.Empty;
    private string _currentProviderId = string.Empty;
    private string _currentModelId = string.Empty;
    private string _activeProviderId = string.Empty;
    private string _errorMessage = string.Empty;
    private ModelPickerPhase _phase = ModelPickerPhase.Ready;
    private ModelPickerScope _scope = ModelPickerScope.All;
    private bool _freeOnly;
    private int _selected;
    private int _offset;
    private int _activeRailIndex;
    private int _lastVisibleRows = PageFallbackRows;
    private int _scopeTotalCount;
    private int _scopeFreeCount;
    private int _railOffset;

    internal ModelPickerPhase Phase => _phase;

    internal string ErrorMessage => _errorMessage;

    internal string Query => _query;

    internal bool FreeOnly => _freeOnly;

    internal ModelPickerScope Scope => _scope;

    internal string ActiveProviderId => _activeProviderId;

    internal int SelectedIndex => _selected;

    internal int VisibleCount => _visible.Count;

    internal int ScopeTotalCount => _scopeTotalCount;

    internal int ScopeFreeCount => _scopeFreeCount;

    internal IReadOnlyList<ModelPickerModel> VisibleModels
    {
        get
        {
            if (_visible.Count == 0)
            {
                return Array.Empty<ModelPickerModel>();
            }

            var models = new ModelPickerModel[_visible.Count];
            for (int i = 0; i < _visible.Count; i++)
            {
                models[i] = _visible[i].Model;
            }

            return models;
        }
    }

    internal Maybe<ModelPickerModel> SelectedModel
    {
        get
        {
            if (_visible.Count == 0)
            {
                return Maybe<ModelPickerModel>.None;
            }

            int index = Math.Clamp(_selected, 0, _visible.Count - 1);
            return Maybe.From(_visible[index].Model);
        }
    }

    internal string SummaryText
    {
        get
        {
            if (_phase == ModelPickerPhase.Loading)
            {
                return "loading…";
            }

            if (_phase == ModelPickerPhase.Error)
            {
                return "error";
            }

            if (_freeOnly)
            {
                return $"{_scopeFreeCount} free of {_scopeTotalCount}";
            }

            if (_query.Trim().Length > 0)
            {
                return $"{_visible.Count} of {_scopeTotalCount} models";
            }

            if (_scope == ModelPickerScope.All)
            {
                return $"{_scopeTotalCount} models · {_scopeFreeCount} free";
            }

            return $"{ScopeLabel} · {_scopeTotalCount} models · {_scopeFreeCount} free";
        }
    }

    internal string PositionText
    {
        get
        {
            if (_visible.Count == 0)
            {
                return "0 / 0";
            }

            int selected = Math.Clamp(_selected, 0, _visible.Count - 1) + 1;
            return selected.ToString(CultureInfo.InvariantCulture) + " / " + _visible.Count.ToString(CultureInfo.InvariantCulture);
        }
    }

    internal string EmptyTitle
    {
        get
        {
            if (_phase == ModelPickerPhase.Loading)
            {
                return "Loading models…";
            }

            if (_phase == ModelPickerPhase.Error)
            {
                return "Failed to load models";
            }

            if (_visible.Count > 0)
            {
                return string.Empty;
            }

            if (_query.Trim().Length > 0)
            {
                return $"No models match \"{_query.Trim()}\"";
            }

            if (_scope == ModelPickerScope.Provider)
            {
                ModelPickerProviderInfo? info = FindProvider(_activeProviderId);
                if (info is { RequiresApiKey: true, HasApiKey: false })
                {
                    return $"No API key for {_activeProviderId}";
                }

                if (_freeOnly && _scopeTotalCount > 0)
                {
                    return $"No free models in {_activeProviderId}";
                }

                if (_scopeTotalCount == 0)
                {
                    return $"No models for {_activeProviderId}";
                }
            }

            if (_freeOnly && _scopeTotalCount > 0)
            {
                return _scope == ModelPickerScope.All
                    ? "No free models available"
                    : "No free models in this view";
            }

            if (_scope == ModelPickerScope.Recent)
            {
                return "No recent models";
            }

            if (_scope == ModelPickerScope.Favorites)
            {
                return "No favorites yet";
            }

            return _allEntries.Length == 0
                ? "No providers connected"
                : "No models available";
        }
    }

    internal string EmptyHint
    {
        get
        {
            if (_phase == ModelPickerPhase.Loading)
            {
                return "Fetching the provider catalogue";
            }

            if (_phase == ModelPickerPhase.Error)
            {
                return _errorMessage.Length > 0
                    ? _errorMessage + " · Enter or R to retry"
                    : "Enter or R to retry";
            }

            if (_visible.Count > 0)
            {
                return string.Empty;
            }

            if (_query.Trim().Length > 0)
            {
                return "Esc clears search";
            }

            if (_scope == ModelPickerScope.Provider)
            {
                ModelPickerProviderInfo? info = FindProvider(_activeProviderId);
                if (info is { RequiresApiKey: true, HasApiKey: false })
                {
                    return "Run /providers to set a key";
                }

                if (_freeOnly && _scopeTotalCount > 0)
                {
                    return "F or Esc clears Free only";
                }
            }

            if (_freeOnly && _scopeTotalCount > 0)
            {
                return "F or Esc clears Free only";
            }

            if (_scope == ModelPickerScope.Recent)
            {
                return "Pick a model to populate Recent";
            }

            if (_scope == ModelPickerScope.Favorites)
            {
                return "Favorite providers appear here";
            }

            return "Run /providers to connect a provider";
        }
    }

    internal string ScopeLabel
    {
        get
        {
            switch (_scope)
            {
                case ModelPickerScope.Recent:
                    return "Recent";
                case ModelPickerScope.Favorites:
                    return "Favorites";
                case ModelPickerScope.Provider:
                    return _activeProviderId;
                default:
                    return "All";
            }
        }
    }

    internal IReadOnlyList<ModelPickerEntry> VisibleEntries => _visible;

    internal IReadOnlyList<ModelPickerRailItem> Rail => _rail;

    internal int RailCount => _rail.Count;

    internal int ActiveRailIndex => _activeRailIndex;

    internal int RailOffset => _railOffset;

    internal int Offset => _offset;

    internal int LastVisibleRows => _lastVisibleRows;

    internal string CurrentProviderId => _currentProviderId;

    internal string CurrentModelId => _currentModelId;

    internal void ShowLoading(
        IReadOnlyList<ModelPickerProviderInfo>? providers,
        string currentProviderId = "",
        string currentModelId = "")
    {
        ResetOpenState(providers, currentProviderId, currentModelId);
        _phase = ModelPickerPhase.Loading;
        RebuildRail();
        RebuildVisible(resetSelection: true);
    }

    internal void Show(
        IReadOnlyList<ModelPickerModel> models,
        IReadOnlyList<ModelPickerProviderInfo>? providers,
        string currentProviderId = "",
        string currentModelId = "")
    {
        ArgumentNullException.ThrowIfNull(models);
        ResetOpenState(providers, currentProviderId, currentModelId);
        _phase = ModelPickerPhase.Ready;
        BuildCatalog(models);
        RebuildRail();
        RebuildVisible(resetSelection: true);
    }

    internal void ShowError(
        string error,
        IReadOnlyList<ModelPickerProviderInfo>? providers,
        string currentProviderId = "",
        string currentModelId = "")
    {
        ResetOpenState(providers, currentProviderId, currentModelId);
        _phase = ModelPickerPhase.Error;
        _errorMessage = string.IsNullOrWhiteSpace(error) ? "Unknown error" : error.Trim();
        RebuildRail();
        RebuildVisible(resetSelection: true);
    }

    internal void Hide()
    {
        _visible = Array.Empty<ModelPickerEntry>();
        _selected = 0;
        _offset = 0;
    }

    internal void SetCurrentModel(string providerId, string modelId)
    {
        _currentProviderId = providerId ?? string.Empty;
        _currentModelId = modelId ?? string.Empty;
    }

    internal void SetFavoriteProviders(IEnumerable<string> providerIds)
    {
        ArgumentNullException.ThrowIfNull(providerIds);
        _favoriteProviders.Clear();
        foreach (string id in providerIds)
        {
            if (!string.IsNullOrWhiteSpace(id))
            {
                _favoriteProviders.Add(id.Trim());
            }
        }

        RebuildRecentAndFavoriteCaches();
        RebuildRail();
        if (_scope == ModelPickerScope.Favorites)
        {
            RebuildVisible(resetSelection: true);
        }
    }

    internal void MoveRail(int delta)
    {
        if (_rail.Count == 0)
        {
            return;
        }

        int next = ((_activeRailIndex + delta) % _rail.Count + _rail.Count) % _rail.Count;
        SelectRail(_rail[next]);
    }

    internal void SelectRailAt(int index)
    {
        if (index < 0 || index >= _rail.Count)
        {
            return;
        }

        SelectRail(_rail[index]);
    }

    internal void MoveSelection(int delta)
    {
        if (_visible.Count == 0)
        {
            return;
        }

        _selected = Math.Clamp(_selected + delta, 0, _visible.Count - 1);
        EnsureVisible();
    }

    internal void MoveSelectionPage(int direction)
    {
        MoveSelection((direction < 0 ? -1 : 1) * Math.Max(1, _lastVisibleRows));
    }

    internal void MoveSelectionTo(int index)
    {
        if (_visible.Count == 0)
        {
            return;
        }

        _selected = Math.Clamp(index, 0, _visible.Count - 1);
        EnsureVisible();
    }

    internal void ToggleFreeOnly()
    {
        _freeOnly = !_freeOnly;
        RebuildVisible(resetSelection: true);
    }

    internal void ClearFreeOnly()
    {
        if (!_freeOnly)
        {
            return;
        }

        _freeOnly = false;
        RebuildVisible(resetSelection: true);
    }

    internal void AppendQuery(Rune rune)
    {
        _query += rune.ToString();
        RebuildVisible(resetSelection: true);
    }

    internal void RemoveLastQueryChar()
    {
        if (_query.Length == 0)
        {
            return;
        }

        _query = _query[..^1];
        RebuildVisible(resetSelection: true);
    }

    internal void ClearQuery()
    {
        if (_query.Length == 0)
        {
            return;
        }

        _query = string.Empty;
        RebuildVisible(resetSelection: true);
    }

    internal Maybe<ModelPickerModel> CommitSelected(int? visibleRowIndex = null)
    {
        if (visibleRowIndex is int index)
        {
            _selected = index;
        }

        if (_visible.Count == 0)
        {
            return Maybe<ModelPickerModel>.None;
        }

        ModelPickerEntry chosen = _visible[Math.Clamp(_selected, 0, _visible.Count - 1)];
        RememberRecent(chosen.Model.ProviderId);
        _visible = Array.Empty<ModelPickerEntry>();
        return Maybe.From(chosen.Model);
    }

    internal void SetViewportRows(int visibleRows)
    {
        _lastVisibleRows = Math.Max(1, visibleRows);
    }

    internal void EnsureVisible()
    {
        if (_visible.Count == 0)
        {
            _offset = 0;
            return;
        }

        int viewport = Math.Max(1, _lastVisibleRows);
        if (_selected < _offset)
        {
            _offset = _selected;
        }
        else if (_selected >= _offset + viewport)
        {
            _offset = _selected - viewport + 1;
        }

        _offset = Math.Clamp(_offset, 0, Math.Max(0, _visible.Count - viewport));
    }

    internal void EnsureRailVisible(int rows)
    {
        if (rows <= 0 || _rail.Count == 0)
        {
            return;
        }

        if (_activeRailIndex < _railOffset)
        {
            _railOffset = _activeRailIndex;
        }
        else if (_activeRailIndex >= _railOffset + rows)
        {
            _railOffset = _activeRailIndex - rows + 1;
        }

        _railOffset = Math.Clamp(_railOffset, 0, Math.Max(0, _rail.Count - rows));
    }

    private void ResetOpenState(
        IReadOnlyList<ModelPickerProviderInfo>? providers,
        string currentProviderId,
        string currentModelId)
    {
        _phase = ModelPickerPhase.Ready;
        _errorMessage = string.Empty;
        _query = string.Empty;
        _freeOnly = false;
        _scope = ModelPickerScope.All;
        _activeProviderId = string.Empty;
        _activeRailIndex = 0;
        _railOffset = 0;
        _currentProviderId = currentProviderId ?? string.Empty;
        _currentModelId = currentModelId ?? string.Empty;
        _providers.Clear();
        _providerMap.Clear();
        if (providers is not null)
        {
            for (int i = 0; i < providers.Count; i++)
            {
                ModelPickerProviderInfo info = providers[i];
                if (string.IsNullOrWhiteSpace(info.Id) || _providerMap.ContainsKey(info.Id))
                {
                    continue;
                }

                _providers.Add(info);
                _providerMap[info.Id] = info;
            }
        }

        _entries.Clear();
        _allEntries = [];
        _allFreeEntries = [];
        _byProviderAll.Clear();
        _byProviderFree.Clear();
        _recentEntries = [];
        _recentFreeEntries = [];
        _favoriteEntries = [];
        _favoriteFreeEntries = [];
        _visible = Array.Empty<ModelPickerEntry>();
        _selected = 0;
        _offset = 0;
        _scopeTotalCount = 0;
        _scopeFreeCount = 0;
    }

    private void BuildCatalog(IReadOnlyList<ModelPickerModel> models)
    {
        _entries.Clear();
        _byProviderAll.Clear();
        _byProviderFree.Clear();
        var order = new List<string>(_providers.Count);
        var providerLists = new Dictionary<string, List<ModelPickerEntry>>(StringComparer.OrdinalIgnoreCase);
        var providerFreeLists = new Dictionary<string, List<ModelPickerEntry>>(StringComparer.OrdinalIgnoreCase);
        var allFree = new List<ModelPickerEntry>();

        for (int i = 0; i < models.Count; i++)
        {
            ModelPickerModel model = models[i];
            if (string.IsNullOrWhiteSpace(model.ProviderId) || string.IsNullOrWhiteSpace(model.ModelId))
            {
                continue;
            }

            bool local = model.IsLocalProvider || FindProvider(model.ProviderId)?.IsLocal == true;
            if (local != model.IsLocalProvider)
            {
                model = model with { IsLocalProvider = local };
            }

            if (!_providerMap.ContainsKey(model.ProviderId))
            {
                var info = new ModelPickerProviderInfo(model.ProviderId, model.ProviderId, false, true, local);
                _providers.Add(info);
                _providerMap[info.Id] = info;
            }

            var entry = new ModelPickerEntry(model);
            _entries.Add(entry);
            if (entry.IsFree)
            {
                allFree.Add(entry);
            }

            if (!providerLists.TryGetValue(model.ProviderId, out List<ModelPickerEntry>? list))
            {
                list = [];
                providerLists[model.ProviderId] = list;
                providerFreeLists[model.ProviderId] = [];
                order.Add(model.ProviderId);
            }

            list.Add(entry);
            if (entry.IsFree)
            {
                providerFreeLists[model.ProviderId].Add(entry);
            }
        }

        _allEntries = _entries.ToArray();
        _allFreeEntries = allFree.ToArray();
        for (int i = 0; i < order.Count; i++)
        {
            string providerId = order[i];
            _byProviderAll[providerId] = providerLists[providerId].ToArray();
            _byProviderFree[providerId] = providerFreeLists[providerId].ToArray();
        }

        // Providers with no models still appear in the rail.
        for (int i = 0; i < _providers.Count; i++)
        {
            string providerId = _providers[i].Id;
            if (!_byProviderAll.ContainsKey(providerId))
            {
                _byProviderAll[providerId] = [];
                _byProviderFree[providerId] = [];
            }
        }

        RebuildRecentAndFavoriteCaches();
    }

    private void RebuildRecentAndFavoriteCaches()
    {
        var recentAll = new List<ModelPickerEntry>();
        var recentFree = new List<ModelPickerEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < _recentProviders.Count; i++)
        {
            string providerId = _recentProviders[i];
            if (!seen.Add(providerId))
            {
                continue;
            }

            if (_byProviderAll.TryGetValue(providerId, out ModelPickerEntry[]? all))
            {
                recentAll.AddRange(all);
            }

            if (_byProviderFree.TryGetValue(providerId, out ModelPickerEntry[]? free))
            {
                recentFree.AddRange(free);
            }
        }

        _recentEntries = recentAll.ToArray();
        _recentFreeEntries = recentFree.ToArray();

        var favoriteAll = new List<ModelPickerEntry>();
        var favoriteFree = new List<ModelPickerEntry>();
        for (int i = 0; i < _providers.Count; i++)
        {
            string providerId = _providers[i].Id;
            if (!_favoriteProviders.Contains(providerId))
            {
                continue;
            }

            if (_byProviderAll.TryGetValue(providerId, out ModelPickerEntry[]? all))
            {
                favoriteAll.AddRange(all);
            }

            if (_byProviderFree.TryGetValue(providerId, out ModelPickerEntry[]? free))
            {
                favoriteFree.AddRange(free);
            }
        }

        // Favorites may name a provider discovered after SetFavoriteProviders.
        foreach (string providerId in _favoriteProviders)
        {
            if (_providerMap.ContainsKey(providerId))
            {
                continue;
            }

            if (_byProviderAll.TryGetValue(providerId, out ModelPickerEntry[]? all))
            {
                favoriteAll.AddRange(all);
            }

            if (_byProviderFree.TryGetValue(providerId, out ModelPickerEntry[]? free))
            {
                favoriteFree.AddRange(free);
            }
        }

        _favoriteEntries = favoriteAll.ToArray();
        _favoriteFreeEntries = favoriteFree.ToArray();
    }

    private void RebuildRail()
    {
        _rail.Clear();
        int recentCount = _recentEntries.Length;
        int favoriteCount = _favoriteEntries.Length;
        _rail.Add(new ModelPickerRailItem(ModelPickerRailKind.All, string.Empty, "All providers", _entries.Count));
        _rail.Add(new ModelPickerRailItem(ModelPickerRailKind.Recent, string.Empty, "Recent", recentCount));
        _rail.Add(new ModelPickerRailItem(ModelPickerRailKind.Favorites, string.Empty, "Favorites", favoriteCount));
        for (int i = 0; i < _providers.Count; i++)
        {
            ModelPickerProviderInfo provider = _providers[i];
            int count = _byProviderAll.TryGetValue(provider.Id, out ModelPickerEntry[]? rows) ? rows.Length : 0;
            _rail.Add(new ModelPickerRailItem(ModelPickerRailKind.Provider, provider.Id, provider.Id, count));
        }

        _activeRailIndex = FindRailIndex(_scope, _activeProviderId);
    }

    private int FindRailIndex(ModelPickerScope scope, string providerId)
    {
        for (int i = 0; i < _rail.Count; i++)
        {
            ModelPickerRailItem item = _rail[i];
            if (scope == ModelPickerScope.Provider && item.Kind == ModelPickerRailKind.Provider
                && string.Equals(item.ProviderId, providerId, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }

            if (scope != ModelPickerScope.Provider && ((scope == ModelPickerScope.All && item.Kind == ModelPickerRailKind.All)
                || (scope == ModelPickerScope.Recent && item.Kind == ModelPickerRailKind.Recent)
                || (scope == ModelPickerScope.Favorites && item.Kind == ModelPickerRailKind.Favorites)))
            {
                return i;
            }
        }

        return 0;
    }

    private void SelectRail(ModelPickerRailItem item)
    {
        switch (item.Kind)
        {
            case ModelPickerRailKind.All:
                _scope = ModelPickerScope.All;
                _activeProviderId = string.Empty;
                break;
            case ModelPickerRailKind.Recent:
                _scope = ModelPickerScope.Recent;
                _activeProviderId = string.Empty;
                break;
            case ModelPickerRailKind.Favorites:
                _scope = ModelPickerScope.Favorites;
                _activeProviderId = string.Empty;
                break;
            default:
                _scope = ModelPickerScope.Provider;
                _activeProviderId = item.ProviderId;
                break;
        }

        _activeRailIndex = FindRailIndex(_scope, _activeProviderId);
        RebuildVisible(resetSelection: true);
    }

    private ModelPickerEntry[] CurrentBaseEntries()
    {
        switch (_scope)
        {
            case ModelPickerScope.Recent:
                return _freeOnly ? _recentFreeEntries : _recentEntries;
            case ModelPickerScope.Favorites:
                return _freeOnly ? _favoriteFreeEntries : _favoriteEntries;
            case ModelPickerScope.Provider:
                if (_byProviderAll.TryGetValue(_activeProviderId, out ModelPickerEntry[]? all))
                {
                    if (_freeOnly)
                    {
                        return _byProviderFree.TryGetValue(_activeProviderId, out ModelPickerEntry[]? free) ? free : [];
                    }

                    return all;
                }

                return [];
            default:
                return _freeOnly ? _allFreeEntries : _allEntries;
        }
    }

    private void ScopeCounts(out int total, out int free)
    {
        switch (_scope)
        {
            case ModelPickerScope.Recent:
                total = _recentEntries.Length;
                free = _recentFreeEntries.Length;
                return;
            case ModelPickerScope.Favorites:
                total = _favoriteEntries.Length;
                free = _favoriteFreeEntries.Length;
                return;
            case ModelPickerScope.Provider:
                total = _byProviderAll.TryGetValue(_activeProviderId, out ModelPickerEntry[]? all) ? all.Length : 0;
                free = _byProviderFree.TryGetValue(_activeProviderId, out ModelPickerEntry[]? freeRows) ? freeRows.Length : 0;
                return;
            default:
                total = _allEntries.Length;
                free = _allFreeEntries.Length;
                return;
        }
    }

    private void RebuildVisible(bool resetSelection)
    {
        ModelPickerEntry[] baseEntries = CurrentBaseEntries();
        ScopeCounts(out int total, out int free);
        _scopeTotalCount = total;
        _scopeFreeCount = free;

        string query = _query.Trim();
        if (query.Length == 0)
        {
            _visible = baseEntries;
        }
        else
        {
            var ranked = new List<(ModelPickerEntry Entry, int Score, int Index)>(baseEntries.Length);
            for (int i = 0; i < baseEntries.Length; i++)
            {
                ModelPickerEntry entry = baseEntries[i];
                int? score = FuzzyMatcher.Score(query, entry.SearchText);
                if (score.HasValue)
                {
                    ranked.Add((entry, score.Value, i));
                }
            }

            ranked.Sort(static (left, right) =>
            {
                int byScore = right.Score.CompareTo(left.Score);
                return byScore != 0 ? byScore : left.Index.CompareTo(right.Index);
            });

            var filtered = new List<ModelPickerEntry>(ranked.Count);
            for (int i = 0; i < ranked.Count; i++)
            {
                filtered.Add(ranked[i].Entry);
            }

            _visible = filtered;
        }

        if (resetSelection)
        {
            _selected = 0;
            _offset = 0;
        }

        if (_visible.Count == 0)
        {
            _selected = 0;
            _offset = 0;
            return;
        }

        _selected = Math.Clamp(_selected, 0, _visible.Count - 1);
        EnsureVisible();
    }

    private void RememberRecent(string providerId)
    {
        if (string.IsNullOrWhiteSpace(providerId))
        {
            return;
        }

        for (int i = _recentProviders.Count - 1; i >= 0; i--)
        {
            if (string.Equals(_recentProviders[i], providerId, StringComparison.OrdinalIgnoreCase))
            {
                _recentProviders.RemoveAt(i);
            }
        }

        _recentProviders.Insert(0, providerId);
        if (_recentProviders.Count > RecentLimit)
        {
            _recentProviders.RemoveRange(RecentLimit, _recentProviders.Count - RecentLimit);
        }

        RebuildRecentAndFavoriteCaches();
        RebuildRail();
    }

    private ModelPickerProviderInfo? FindProvider(string providerId) =>
        _providerMap.TryGetValue(providerId, out ModelPickerProviderInfo? info) ? info : null;
}
