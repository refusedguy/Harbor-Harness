using System.Globalization;
using System.Text;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Models;
using Harbor.Tui.CellForge.Generic.Widgets;
using Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Widgets;

/// <summary>Loading phase of the unified model picker.</summary>
public enum ModelPickerPhase : byte
{
    /// <summary>The catalogue request is in flight.</summary>
    Loading,

    /// <summary>The catalogue loaded and can be filtered.</summary>
    Ready,

    /// <summary>The catalogue request failed; the host can retry.</summary>
    Error,
}

/// <summary>Which model slice the provider rail currently shows.</summary>
public enum ModelPickerScope : byte
{
    /// <summary>All providers.</summary>
    All,

    /// <summary>Providers whose models were selected most recently.</summary>
    Recent,

    /// <summary>Providers marked as favorites by the host.</summary>
    Favorites,

    /// <summary>One provider selected from the rail.</summary>
    Provider,
}

/// <summary>One model row supplied to <see cref="ModelPickerOverlay" />.</summary>
/// <param name="ModelId">Model id as returned by the provider.</param>
/// <param name="ProviderId">Owning provider id.</param>
/// <param name="DisplayName">Human-readable model name.</param>
/// <param name="ContextWindow">Maximum input context in tokens.</param>
/// <param name="Pricing">Per-million-token pricing from the catalogue.</param>
/// <param name="IsLocalProvider">True for a key-less local provider.</param>
public sealed record ModelPickerModel(
    string ModelId,
    string ProviderId,
    string DisplayName,
    int ContextWindow,
    Pricing Pricing,
    bool IsLocalProvider = false)
{
    /// <summary>Provider-qualified model id.</summary>
    public string CanonicalId => ProviderId + "/" + ModelId;

    /// <summary>True when the row is offered at no cost.</summary>
    public bool IsFree => ModelPickerFormat.IsFree(this);
}

/// <summary>One provider rail entry supplied to the picker.</summary>
/// <param name="Id">Stable provider id.</param>
/// <param name="DisplayName">Human-readable provider name.</param>
/// <param name="RequiresApiKey">Whether the provider needs an API key.</param>
/// <param name="HasApiKey">Whether a key is present in config or the environment.</param>
/// <param name="IsLocal">Whether the provider runs locally and needs no key.</param>
public sealed record ModelPickerProviderInfo(
    string Id,
    string DisplayName,
    bool RequiresApiKey = true,
    bool HasApiKey = true,
    bool IsLocal = false);

/// <summary>Formatting and free-model rules shared by the picker and its tests.</summary>
public static class ModelPickerFormat
{
    /// <summary>
    ///     A model is free when its provider is local, its id carries the
    ///     <c>:free</c> suffix, or both published input and output prices are
    ///     zero.
    /// </summary>
    public static bool IsFree(ModelPickerModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        return model.IsLocalProvider
            || model.ModelId.EndsWith(":free", StringComparison.OrdinalIgnoreCase)
            || (model.Pricing.InputPerMillion == 0m && model.Pricing.OutputPerMillion == 0m);
    }

    /// <summary>Formats a model's <c>$in / $out</c> price per million tokens.</summary>
    public static string FormatPrice(ModelPickerModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        return IsFree(model) ? "$0.00 / $0.00" : FormatPrice(model.Pricing);
    }

    /// <summary>Formats the two per-million rates as <c>$in / $out</c>.</summary>
    public static string FormatPrice(Pricing pricing)
    {
        ArgumentNullException.ThrowIfNull(pricing);
        return "$" + FormatRate(pricing.InputPerMillion)
            + " / $" + FormatRate(pricing.OutputPerMillion);
    }

    /// <summary>Formats a context window as a compact token count (for example <c>128k</c> or <c>1M</c>).</summary>
    public static string FormatContextWindow(int tokens)
    {
        if (tokens <= 0)
        {
            return "-";
        }

        if (tokens >= 1_000_000)
        {
            decimal millions = tokens / 1_000_000m;
            return millions.ToString("0.#", CultureInfo.InvariantCulture) + "M";
        }

        long thousands = (tokens + 500L) / 1000L;
        if (thousands >= 1000)
        {
            decimal millions = thousands / 1000m;
            return millions.ToString("0.#", CultureInfo.InvariantCulture) + "M";
        }

        if (thousands > 0)
        {
            return thousands.ToString(CultureInfo.InvariantCulture) + "k";
        }

        return tokens.ToString(CultureInfo.InvariantCulture);
    }

    private static string FormatRate(decimal rate) =>
        rate.ToString("0.00##", CultureInfo.InvariantCulture);
}

/// <summary>
///     Unified model picker: provider rail with live counts on the left, a flat
///     model table on the right, and a free-only toggle and search in the
///     header. Global (all providers) is always the first view; provider,
///     recent and favorite scopes narrow it without hiding the provider
///     column. Selection + application stay with the host callbacks.
/// </summary>
public sealed class ModelPickerOverlay
{
    /// <summary>Modal width floor; narrower terminals promote the picker to a full page.</summary>
    public const int MinModalWidth = 100;

    /// <summary>Maximum modal width.</summary>
    public const int MaxWidth = 124;

    /// <summary>Minimum viewport height for a centered modal.</summary>
    public const int MinModalHeight = 14;

    private const int Padding = 1;
    private const int PageFallbackRows = 10;
    private const int RecentLimit = 8;
    private static readonly string[] SpinnerFrames = ["⠋", "⠙", "⠹", "⠸", "⠼", "⠴", "⠦", "⠧", "⠇", "⠏"];

    private enum RailKind : byte
    {
        All,
        Recent,
        Favorites,
        Provider,
    }

    private sealed record RailItem(RailKind Kind, string ProviderId, string Label, int Count);

    private sealed class Entry
    {
        public Entry(ModelPickerModel model)
        {
            Model = model;
            DisplayName = string.IsNullOrWhiteSpace(model.DisplayName) ? model.ModelId : model.DisplayName;
            SearchText = DisplayName + " " + model.ModelId + " " + model.ProviderId;
            ContextText = ModelPickerFormat.FormatContextWindow(model.ContextWindow);
            PriceText = ModelPickerFormat.FormatPrice(model);
            IsFree = ModelPickerFormat.IsFree(model);
            AccessText = IsFree ? "FREE" : "paid";
        }

        public ModelPickerModel Model { get; }
        public string DisplayName { get; }
        public string SearchText { get; }
        public string ContextText { get; }
        public string PriceText { get; }
        public bool IsFree { get; }
        public string AccessText { get; }
    }

    private readonly List<Entry> _entries = [];
    private Entry[] _allEntries = [];
    private Entry[] _allFreeEntries = [];
    private readonly Dictionary<string, Entry[]> _byProviderAll = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Entry[]> _byProviderFree = new(StringComparer.OrdinalIgnoreCase);
    private Entry[] _recentEntries = [];
    private Entry[] _recentFreeEntries = [];
    private Entry[] _favoriteEntries = [];
    private Entry[] _favoriteFreeEntries = [];
    private readonly List<ModelPickerProviderInfo> _providers = [];
    private readonly Dictionary<string, ModelPickerProviderInfo> _providerMap = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _recentProviders = [];
    private readonly HashSet<string> _favoriteProviders = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<RailItem> _rail = [];

    private IReadOnlyList<Entry> _visible = Array.Empty<Entry>();
    private string _query = string.Empty;
    private string _currentProviderId = string.Empty;
    private string _currentModelId = string.Empty;
    private string _activeProviderId = string.Empty;
    private string _errorMessage = string.Empty;
    private ModelPickerPhase _phase = ModelPickerPhase.Ready;
    private ModelPickerScope _scope = ModelPickerScope.All;
    private bool _freeOnly;
    private bool _visibleFlag;
    private int _selected;
    private int _offset;
    private int _activeRailIndex;
    private int _lastVisibleRows = PageFallbackRows;
    private int _scopeTotalCount;
    private int _scopeFreeCount;
    private int _railOffset;

    private Rect _lastBox;
    private Rect _freeToggleHit;
    private readonly List<(Rect Rect, int Index)> _railHits = [];
    private readonly List<(Rect Rect, int Index)> _rowHits = [];

    /// <summary>True while the picker is up.</summary>
    public bool Visible => _visibleFlag;

    /// <summary>Current loading phase.</summary>
    public ModelPickerPhase Phase => _phase;

    /// <summary>Error text while <see cref="Phase" /> is <see cref="ModelPickerPhase.Error" />.</summary>
    public string ErrorMessage => _errorMessage;

    /// <summary>Search buffer.</summary>
    public string Query => _query;

    /// <summary>True while the free-only toggle is active.</summary>
    public bool FreeOnly => _freeOnly;

    /// <summary>Active rail scope.</summary>
    public ModelPickerScope Scope => _scope;

    /// <summary>Selected provider id when <see cref="Scope" /> is <see cref="ModelPickerScope.Provider" />.</summary>
    public string ActiveProviderId => _activeProviderId;

    /// <summary>Selected row index in the current result list.</summary>
    public int SelectedIndex => _selected;

    /// <summary>Number of rows after provider, free and query filters.</summary>
    public int VisibleCount => _visible.Count;

    /// <summary>Models in the active provider scope before the free and query filters.</summary>
    public int ScopeTotalCount => _scopeTotalCount;

    /// <summary>Free models in the active provider scope before the query filter.</summary>
    public int ScopeFreeCount => _scopeFreeCount;

    /// <summary>Rows after the active filters, materialized for callers and tests.</summary>
    public IReadOnlyList<ModelPickerModel> VisibleModels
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

    /// <summary>Selected row, or an empty <see cref="Maybe{T}" /> when no row matches.</summary>
    public Maybe<ModelPickerModel> SelectedModel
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

    /// <summary>One-line top summary or <c>N free of M</c> counter.</summary>
    public string SummaryText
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

            return $"{ScopeLabel()} · {_scopeTotalCount} models · {_scopeFreeCount} free";
        }
    }

    /// <summary>Position readout (<c>n / total</c>).</summary>
    public string PositionText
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

    /// <summary>Primary empty or error line for the current state; empty while rows are visible.</summary>
    public string EmptyTitle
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

    /// <summary>Secondary hint line shown under <see cref="EmptyTitle" />.</summary>
    public string EmptyHint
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

    /// <summary>Raised after a row is chosen and the picker closes.</summary>
    public Action<ModelPickerModel> OnSelect { get; set; } = static _ => { };

    /// <summary>Raised when the picker closes without a selection.</summary>
    public Action OnClose { get; set; } = static () => { };

    /// <summary>Raised from the error state when the user asks to retry.</summary>
    public Action OnRetry { get; set; } = static () => { };

    /// <summary>Opens the picker in the global view while the catalogue is loading.</summary>
    public void ShowLoading(
        IReadOnlyList<ModelPickerProviderInfo>? providers,
        string currentProviderId = "",
        string currentModelId = "")
    {
        ResetOpenState(providers, currentProviderId, currentModelId);
        _phase = ModelPickerPhase.Loading;
        RebuildRail();
        RebuildVisible(resetSelection: true);
    }

    /// <summary>Opens the picker in the global view over a loaded catalogue.</summary>
    public void Show(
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

    /// <summary>Opens the picker in the global view with a catalogue load error.</summary>
    public void ShowError(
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

    /// <summary>Closes the picker without firing <see cref="OnClose" />.</summary>
    public void Hide()
    {
        _visibleFlag = false;
        _visible = Array.Empty<Entry>();
        _rowHits.Clear();
        _railHits.Clear();
        _selected = 0;
        _offset = 0;
    }

    /// <summary>Updates the current-model marker without changing the view.</summary>
    public void SetCurrentModel(string providerId, string modelId)
    {
        _currentProviderId = providerId ?? string.Empty;
        _currentModelId = modelId ?? string.Empty;
    }

    /// <summary>Marks providers as favorites for the Favorites rail entry.</summary>
    public void SetFavoriteProviders(IEnumerable<string> providerIds)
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

    private void ResetOpenState(
        IReadOnlyList<ModelPickerProviderInfo>? providers,
        string currentProviderId,
        string currentModelId)
    {
        _visibleFlag = true;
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
        _visible = Array.Empty<Entry>();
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
        var providerLists = new Dictionary<string, List<Entry>>(StringComparer.OrdinalIgnoreCase);
        var providerFreeLists = new Dictionary<string, List<Entry>>(StringComparer.OrdinalIgnoreCase);
        var allFree = new List<Entry>();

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

            var entry = new Entry(model);
            _entries.Add(entry);
            if (entry.IsFree)
            {
                allFree.Add(entry);
            }

            if (!providerLists.TryGetValue(model.ProviderId, out List<Entry>? list))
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
        var recentAll = new List<Entry>();
        var recentFree = new List<Entry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < _recentProviders.Count; i++)
        {
            string providerId = _recentProviders[i];
            if (!seen.Add(providerId))
            {
                continue;
            }

            if (_byProviderAll.TryGetValue(providerId, out Entry[]? all))
            {
                recentAll.AddRange(all);
            }

            if (_byProviderFree.TryGetValue(providerId, out Entry[]? free))
            {
                recentFree.AddRange(free);
            }
        }

        _recentEntries = recentAll.ToArray();
        _recentFreeEntries = recentFree.ToArray();

        var favoriteAll = new List<Entry>();
        var favoriteFree = new List<Entry>();
        for (int i = 0; i < _providers.Count; i++)
        {
            string providerId = _providers[i].Id;
            if (!_favoriteProviders.Contains(providerId))
            {
                continue;
            }

            if (_byProviderAll.TryGetValue(providerId, out Entry[]? all))
            {
                favoriteAll.AddRange(all);
            }

            if (_byProviderFree.TryGetValue(providerId, out Entry[]? free))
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

            if (_byProviderAll.TryGetValue(providerId, out Entry[]? all))
            {
                favoriteAll.AddRange(all);
            }

            if (_byProviderFree.TryGetValue(providerId, out Entry[]? free))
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
        _rail.Add(new RailItem(RailKind.All, string.Empty, "All providers", _entries.Count));
        _rail.Add(new RailItem(RailKind.Recent, string.Empty, "Recent", recentCount));
        _rail.Add(new RailItem(RailKind.Favorites, string.Empty, "Favorites", favoriteCount));
        for (int i = 0; i < _providers.Count; i++)
        {
            ModelPickerProviderInfo provider = _providers[i];
            int count = _byProviderAll.TryGetValue(provider.Id, out Entry[]? rows) ? rows.Length : 0;
            _rail.Add(new RailItem(RailKind.Provider, provider.Id, provider.Id, count));
        }

        _activeRailIndex = FindRailIndex(_scope, _activeProviderId);
    }

    private int FindRailIndex(ModelPickerScope scope, string providerId)
    {
        for (int i = 0; i < _rail.Count; i++)
        {
            RailItem item = _rail[i];
            if (scope == ModelPickerScope.Provider && item.Kind == RailKind.Provider
                && string.Equals(item.ProviderId, providerId, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }

            if (scope != ModelPickerScope.Provider && ((scope == ModelPickerScope.All && item.Kind == RailKind.All)
                || (scope == ModelPickerScope.Recent && item.Kind == RailKind.Recent)
                || (scope == ModelPickerScope.Favorites && item.Kind == RailKind.Favorites)))
            {
                return i;
            }
        }

        return 0;
    }

    private void SelectRail(RailItem item)
    {
        switch (item.Kind)
        {
            case RailKind.All:
                _scope = ModelPickerScope.All;
                _activeProviderId = string.Empty;
                break;
            case RailKind.Recent:
                _scope = ModelPickerScope.Recent;
                _activeProviderId = string.Empty;
                break;
            case RailKind.Favorites:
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

    private void MoveRail(int delta)
    {
        if (_rail.Count == 0)
        {
            return;
        }

        int next = ((_activeRailIndex + delta) % _rail.Count + _rail.Count) % _rail.Count;
        SelectRail(_rail[next]);
    }

    private Entry[] CurrentBaseEntries()
    {
        switch (_scope)
        {
            case ModelPickerScope.Recent:
                return _freeOnly ? _recentFreeEntries : _recentEntries;
            case ModelPickerScope.Favorites:
                return _freeOnly ? _favoriteFreeEntries : _favoriteEntries;
            case ModelPickerScope.Provider:
                if (_byProviderAll.TryGetValue(_activeProviderId, out Entry[]? all))
                {
                    if (_freeOnly)
                    {
                        return _byProviderFree.TryGetValue(_activeProviderId, out Entry[]? free) ? free : [];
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
                total = _byProviderAll.TryGetValue(_activeProviderId, out Entry[]? all) ? all.Length : 0;
                free = _byProviderFree.TryGetValue(_activeProviderId, out Entry[]? freeRows) ? freeRows.Length : 0;
                return;
            default:
                total = _allEntries.Length;
                free = _allFreeEntries.Length;
                return;
        }
    }

    private void RebuildVisible(bool resetSelection)
    {
        Entry[] baseEntries = CurrentBaseEntries();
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
            var ranked = new List<(Entry Entry, int Score, int Index)>(baseEntries.Length);
            for (int i = 0; i < baseEntries.Length; i++)
            {
                Entry entry = baseEntries[i];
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

            var filtered = new List<Entry>(ranked.Count);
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

    private void EnsureVisible()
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

    private void MoveSelection(int delta)
    {
        if (_visible.Count == 0)
        {
            return;
        }

        _selected = Math.Clamp(_selected + delta, 0, _visible.Count - 1);
        EnsureVisible();
    }

    private void MoveSelectionTo(int index)
    {
        if (_visible.Count == 0)
        {
            return;
        }

        _selected = Math.Clamp(index, 0, _visible.Count - 1);
        EnsureVisible();
    }

    private void ToggleFreeOnly()
    {
        _freeOnly = !_freeOnly;
        RebuildVisible(resetSelection: true);
    }

    private void CommitSelected()
    {
        if (_visible.Count == 0)
        {
            return;
        }

        Entry chosen = _visible[Math.Clamp(_selected, 0, _visible.Count - 1)];
        RememberRecent(chosen.Model.ProviderId);
        _visibleFlag = false;
        _visible = Array.Empty<Entry>();
        _rowHits.Clear();
        _railHits.Clear();
        OnSelect(chosen.Model);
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

    private void Dismiss()
    {
        Hide();
        OnClose();
    }

    /// <summary>Routes one key while the picker is visible.</summary>
    public bool HandleKey(in KeyEvent key)
    {
        if (!_visibleFlag || key.EventType == KeyEventType.Release)
        {
            return false;
        }

        if (_phase == ModelPickerPhase.Loading)
        {
            if (key.Key == KeyCode.Escape)
            {
                Dismiss();
            }

            return true;
        }

        if (_phase == ModelPickerPhase.Error)
        {
            if (key.Key == KeyCode.Escape)
            {
                Dismiss();
                return true;
            }

            if (key.Key == KeyCode.Enter
                || (key.Key == KeyCode.Char && key.Character.Value == 'R'))
            {
                OnRetry();
            }

            return true;
        }

        if (key.Modifiers.IsCommandModifier())
        {
            return false;
        }

        switch (key.Key)
        {
            case KeyCode.Escape:
                if (_query.Length > 0)
                {
                    _query = string.Empty;
                    RebuildVisible(resetSelection: true);
                }
                else if (_freeOnly)
                {
                    _freeOnly = false;
                    RebuildVisible(resetSelection: true);
                }
                else if (_scope != ModelPickerScope.All)
                {
                    SelectRail(_rail[0]);
                }
                else
                {
                    Dismiss();
                }

                return true;

            case KeyCode.Enter:
                CommitSelected();
                return true;

            case KeyCode.Up:
                MoveSelection(-1);
                return true;

            case KeyCode.Down:
                MoveSelection(1);
                return true;

            case KeyCode.PageUp:
                MoveSelection(-Math.Max(1, _lastVisibleRows));
                return true;

            case KeyCode.PageDown:
                MoveSelection(Math.Max(1, _lastVisibleRows));
                return true;

            case KeyCode.Home:
                MoveSelectionTo(0);
                return true;

            case KeyCode.End:
                MoveSelectionTo(_visible.Count - 1);
                return true;

            case KeyCode.Left:
                MoveRail(-1);
                return true;

            case KeyCode.Right:
                MoveRail(1);
                return true;

            case KeyCode.Backspace:
                if (_query.Length > 0)
                {
                    _query = _query[..^1];
                    RebuildVisible(resetSelection: true);
                }

                return true;

            case KeyCode.Char when key.Modifiers.AcceptsTypedChar():
                if (key.Character.Value == 'F')
                {
                    ToggleFreeOnly();
                    return true;
                }

                if (key.Character.Value < ' ')
                {
                    return false;
                }

                _query += key.Character.ToString();
                RebuildVisible(resetSelection: true);
                return true;

            default:
                return false;
        }
    }

    /// <summary>Handles a left click inside the picker (free toggle, rail, or row).</summary>
    public bool TryHandleMouse(int column, int row)
    {
        if (!_visibleFlag || !_lastBox.Contains(column, row))
        {
            return false;
        }

        if (_freeToggleHit.Width > 0 && _freeToggleHit.Contains(column, row))
        {
            ToggleFreeOnly();
            return true;
        }

        for (int i = 0; i < _railHits.Count; i++)
        {
            if (_railHits[i].Rect.Contains(column, row))
            {
                int index = _railHits[i].Index;
                if (index >= 0 && index < _rail.Count)
                {
                    SelectRail(_rail[index]);
                }

                return true;
            }
        }

        for (int i = 0; i < _rowHits.Count; i++)
        {
            if (_rowHits[i].Rect.Contains(column, row))
            {
                _selected = _rowHits[i].Index;
                CommitSelected();
                return true;
            }
        }

        return true;
    }

    /// <summary>Centered modal box, or the full viewport on narrow terminals.</summary>
    public Rect ComputeBox(Rect viewport)
    {
        if (viewport.Width <= 0 || viewport.Height <= 0)
        {
            return default;
        }

        if (viewport.Width < MinModalWidth || viewport.Height < MinModalHeight)
        {
            return new Rect(viewport.X, viewport.Y, viewport.Width, viewport.Height);
        }

        int width = Math.Min(MaxWidth, Math.Max(40, viewport.Width - 4));
        int height = Math.Max(10, viewport.Height - 2);
        int x = viewport.X + Math.Max(0, (viewport.Width - width) / 2);
        int y = viewport.Y + Math.Max(0, (viewport.Height - height) / 2);
        return new Rect(x, y, width, height);
    }

    /// <summary>Paints the picker centered in <paramref name="viewport" />.</summary>
    public void Paint(ScreenBuffer buffer, Rect viewport)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        if (!_visibleFlag)
        {
            return;
        }

        Rect box = ComputeBox(viewport);
        if (box.Width < 8 || box.Height < 8 || box.X >= buffer.Cols || box.Y >= buffer.Rows)
        {
            return;
        }

        OverlayBackdrop.DimOutside(buffer, viewport, box);
        PanelChrome.PaintBorderBox(buffer, box);
        _lastBox = box;
        _railHits.Clear();
        _rowHits.Clear();
        _freeToggleHit = default;

        int innerX = box.X + Padding + 1;
        int innerW = box.Width - (2 * (Padding + 1));
        if (innerW <= 0)
        {
            return;
        }

        int contentTop = box.Y + Padding;
        int footerY = box.Bottom - 2;
        int footerRuleY = box.Bottom - 3;
        if (footerRuleY <= contentTop)
        {
            return;
        }

        int railW = innerW >= 40 ? Math.Clamp(innerW / 4, 14, 22) : 0;
        int separatorX = innerX + railW;
        int tableX = railW > 0 ? separatorX + 2 : innerX;
        int tableW = Math.Max(0, innerX + innerW - tableX);
        if (tableW < 12)
        {
            return;
        }

        PaintRail(buffer, innerX, contentTop, railW, separatorX, footerY);
        PaintHeader(buffer, tableX, contentTop, tableW);
        PaintTable(buffer, tableX, contentTop + 4, tableW, footerRuleY - (contentTop + 4));
        PaintFooter(buffer, tableX, footerRuleY, footerY, tableW);
    }

    private void PaintRail(ScreenBuffer buffer, int x, int top, int width, int separatorX, int footerY)
    {
        if (width <= 0)
        {
            return;
        }

        var separatorStyle = PanelChrome.BorderStyle;
        for (int y = top; y < footerY; y++)
        {
            buffer.SetRune(separatorX, y, new Rune('│'), in separatorStyle);
        }

        buffer.SetText(x, top, PanelChrome.FitOverlayText("PROVIDERS", width), new CellStyle(ChatPalette.Muted, attrs: StyleAttr.Bold));
        int rows = Math.Max(0, footerY - 1 - (top + 1));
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
        for (int i = 0; i < rows && _railOffset + i < _rail.Count; i++)
        {
            int railIndex = _railOffset + i;
            RailItem item = _rail[railIndex];
            int y = top + 1 + i;
            bool active = railIndex == _activeRailIndex;
            string marker = active ? "▌ " : "  ";
            string count = item.Count.ToString(CultureInfo.InvariantCulture);
            int countWidth = Math.Min(4, Math.Max(1, UnicodeWidth.Width(count)));
            int labelWidth = Math.Max(1, width - 2 - countWidth - 1);
            string label = PanelChrome.FitOverlayText(item.Label, labelWidth);
            CellStyle style = active ? PanelChrome.FocusRingStyle : ChatPalette.ToolArgs;
            buffer.SetText(x, y, PanelChrome.FitOverlayText(marker + label, width - countWidth - 1), style);
            if (width > countWidth + 1)
            {
                string countText = new string(' ', Math.Max(0, countWidth - UnicodeWidth.Width(count))) + count;
                buffer.SetText(x + width - countWidth, y, countText, ChatPalette.Dim);
            }

            _railHits.Add((new Rect(x, y, width, 1), railIndex));
        }
    }

    private void PaintHeader(ScreenBuffer buffer, int x, int top, int tableW)
    {
        string searchText = _query.Length == 0
            ? "Search models  ❯ ▌"
            : "Search models  ❯ " + _query + "▌";
        CellStyle searchStyle = _query.Length == 0
            ? ChatPalette.Dim
            : new CellStyle(ChatPalette.Accent, attrs: StyleAttr.Bold);
        buffer.SetText(x, top, PanelChrome.FitOverlayText(searchText, tableW), searchStyle);

        string summary = SummaryText;
        int summaryWidth = UnicodeWidth.Width(summary);
        int searchWidth = UnicodeWidth.Width(PanelChrome.FitOverlayText(searchText, tableW));
        if (summaryWidth > 0 && summaryWidth + 2 < tableW && searchWidth + 2 + summaryWidth <= tableW)
        {
            buffer.SetText(x + tableW - summaryWidth, top, summary, ChatPalette.Dim);
        }

        int filterY = top + 1;
        const string filterPrefix = "Filter  ";
        const string toggleChecked = "[x] Free only";
        const string toggleUnchecked = "[ ] Free only";
        string toggle = _freeOnly ? toggleChecked : toggleUnchecked;
        CellStyle prefixStyle = ChatPalette.Dim;
        buffer.SetText(x, filterY, PanelChrome.FitOverlayText(filterPrefix, tableW), prefixStyle);
        int prefixWidth = UnicodeWidth.Width(filterPrefix);
        int toggleWidth = Math.Min(UnicodeWidth.Width(toggle), Math.Max(0, tableW - prefixWidth));
        if (toggleWidth > 0)
        {
            CellStyle toggleStyle = _freeOnly ? PanelChrome.FocusRingStyle : ChatPalette.ToolArgs;
            buffer.SetText(x + prefixWidth, filterY, PanelChrome.FitOverlayText(toggle, toggleWidth), toggleStyle);
            _freeToggleHit = new Rect(x + prefixWidth, filterY, toggleWidth, 1);
        }

        int metaX = x + prefixWidth + UnicodeWidth.Width(toggle) + 3;
        if (metaX < x + tableW)
        {
            string meta = "· click or F  · Provider: " + ScopeLabel();
            buffer.SetText(metaX, filterY, PanelChrome.FitOverlayText(meta, x + tableW - metaX), ChatPalette.Dim);
        }
    }

    private string ScopeLabel()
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

    private void PaintTable(ScreenBuffer buffer, int x, int top, int tableW, int listRows)
    {
        int columnsTop = top - 2;
        int ruleY = top - 1;
        ColumnLayout layout = ComputeColumns(tableW);

        var headerStyle = new CellStyle(ChatPalette.Muted, attrs: StyleAttr.Bold);
        buffer.SetText(x + layout.NameX, columnsTop, PanelChrome.FitOverlayText("MODEL", layout.NameW), headerStyle);
        buffer.SetText(x + layout.ProviderX, columnsTop, PanelChrome.FitOverlayText("PROVIDER", layout.ProviderW), headerStyle);
        buffer.SetText(x + layout.CtxX, columnsTop, PanelChrome.FitOverlayText(RightAlign("CTX", layout.CtxW), layout.CtxW), headerStyle);
        buffer.SetText(x + layout.PriceX, columnsTop, PanelChrome.FitOverlayText(RightAlign("PRICE/1M", layout.PriceW), layout.PriceW), headerStyle);
        buffer.SetText(x + layout.AccessX, columnsTop, PanelChrome.FitOverlayText("ACCESS", layout.AccessW), headerStyle);
        buffer.SetText(x, ruleY, new string('─', tableW), PanelChrome.BorderStyle);

        int visibleRows = Math.Max(0, listRows);
        _lastVisibleRows = Math.Max(1, visibleRows);
        if (_visible.Count == 0)
        {
            PaintEmptyState(buffer, x, top, tableW, Math.Max(1, visibleRows));
            return;
        }

        EnsureVisible();
        int painted = 0;
        for (int i = _offset; i < _visible.Count && painted < visibleRows; i++, painted++)
        {
            int rowY = top + painted;
            Entry entry = _visible[i];
            bool focused = i == _selected;
            bool current = !string.IsNullOrEmpty(_currentProviderId)
                && string.Equals(entry.Model.ProviderId, _currentProviderId, StringComparison.OrdinalIgnoreCase)
                && string.Equals(entry.Model.ModelId, _currentModelId, StringComparison.OrdinalIgnoreCase);
            CellStyle primary = focused ? PanelChrome.FocusRingStyle : ChatPalette.ToolArgs;
            CellStyle dim = ChatPalette.Dim;

            buffer.SetText(x, rowY, focused ? "▌" : " ", focused ? PanelChrome.FocusRingStyle : dim);
            buffer.SetText(x + 1, rowY, current ? "●" : " ", current ? new CellStyle(ChatPalette.Success, attrs: StyleAttr.Bold) : dim);
            buffer.SetText(x + layout.NameX, rowY,
                PanelChrome.FitOverlayText(entry.DisplayName, layout.NameW), primary);
            buffer.SetText(x + layout.ProviderX, rowY,
                PanelChrome.FitOverlayText(entry.Model.ProviderId, layout.ProviderW), dim);
            buffer.SetText(x + layout.CtxX, rowY,
                PanelChrome.FitOverlayText(RightAlign(entry.ContextText, layout.CtxW), layout.CtxW), dim);
            buffer.SetText(x + layout.PriceX, rowY,
                PanelChrome.FitOverlayText(RightAlign(entry.PriceText, layout.PriceW), layout.PriceW), dim);
            buffer.SetText(x + layout.AccessX, rowY,
                PanelChrome.FitOverlayText(entry.AccessText, layout.AccessW),
                entry.IsFree ? new CellStyle(ChatPalette.Success, attrs: StyleAttr.Bold) : dim);

            _rowHits.Add((new Rect(x, rowY, tableW, 1), i));
        }

        if (visibleRows > 0)
        {
            _ = Scrollbar.TryPaint(
                buffer,
                new Rect(x + tableW - 1, top, 1, visibleRows),
                _visible.Count,
                _offset,
                visibleRows);
        }
    }

    private void PaintEmptyState(ScreenBuffer buffer, int x, int top, int tableW, int rows)
    {
        string title = EmptyTitle;
        string hint = EmptyHint;
        int y = top + Math.Max(0, Math.Min(2, (rows - 2) / 2));
        CellStyle titleStyle = _phase == ModelPickerPhase.Error
            ? new CellStyle(ChatPalette.Error, attrs: StyleAttr.Bold)
            : ChatPalette.ToolArgs;
        if (_phase == ModelPickerPhase.Loading)
        {
            string frame = SpinnerFrames[(int)((Environment.TickCount64 / 120) % SpinnerFrames.Length)];
            title = frame + " " + title;
        }

        buffer.SetText(x + 1, y, PanelChrome.FitOverlayText(title, Math.Max(0, tableW - 2)), titleStyle);
        if (hint.Length > 0 && y + 1 < top + rows)
        {
            buffer.SetText(x + 1, y + 1, PanelChrome.FitOverlayText(hint, Math.Max(0, tableW - 2)), ChatPalette.Dim);
        }
    }

    private void PaintFooter(ScreenBuffer buffer, int x, int ruleY, int hintsY, int tableW)
    {
        string position = PositionText;
        if (_visible.Count > 0)
        {
            string arrows = (_offset > 0 ? "↑ " : "  ") + position + (_offset + Math.Max(1, _lastVisibleRows) < _visible.Count ? " ↓" : "  ");
            int arrowsWidth = UnicodeWidth.Width(arrows);
            if (arrowsWidth + 2 < tableW)
            {
                buffer.SetText(x + tableW - arrowsWidth, ruleY, arrows, ChatPalette.Dim);
                int ruleWidth = Math.Max(0, tableW - arrowsWidth - 1);
                if (ruleWidth > 0)
                {
                    buffer.SetText(x, ruleY, new string('─', ruleWidth), PanelChrome.BorderStyle);
                }
            }
            else
            {
                buffer.SetText(x, ruleY, new string('─', tableW), PanelChrome.BorderStyle);
            }
        }
        else
        {
            buffer.SetText(x, ruleY, new string('─', tableW), PanelChrome.BorderStyle);
        }

        string hints = _phase == ModelPickerPhase.Loading
            ? "Esc close"
            : _phase == ModelPickerPhase.Error
                ? "Enter or R retry · Esc close"
                : "↑↓ move · ←→ provider · F free-only · Enter pick · Esc back";
        buffer.SetText(x, hintsY, PanelChrome.FitOverlayText(hints, tableW), ChatPalette.Dim);
    }

    private readonly record struct ColumnLayout(
        int NameX,
        int NameW,
        int ProviderX,
        int ProviderW,
        int CtxX,
        int CtxW,
        int PriceX,
        int PriceW,
        int AccessX,
        int AccessW);

    private static ColumnLayout ComputeColumns(int tableW)
    {
        int providerW = Math.Clamp(tableW / 7, 8, 11);
        int ctxW = 5;
        int priceW = tableW >= 55 ? 15 : 13;
        int accessW = 6;
        int fixedW = 3 + 1 + providerW + 1 + ctxW + 2 + priceW + 2 + accessW;
        if (fixedW + 6 > tableW)
        {
            providerW = 8;
            ctxW = 4;
            priceW = 13;
            accessW = 4;
            fixedW = 3 + 1 + providerW + 1 + ctxW + 2 + priceW + 2 + accessW;
        }

        int nameW = Math.Max(4, tableW - fixedW);
        int nameX = 3;
        int providerX = nameX + nameW + 1;
        int ctxX = providerX + providerW + 1;
        int priceX = ctxX + ctxW + 2;
        int accessX = priceX + priceW + 2;
        return new ColumnLayout(nameX, nameW, providerX, providerW, ctxX, ctxW, priceX, priceW, accessX, accessW);
    }

    private static string RightAlign(string text, int width)
    {
        if (width <= 0)
        {
            return string.Empty;
        }

        string fitted = PanelChrome.FitOverlayText(text, width, ellipsis: false);
        int cells = UnicodeWidth.Width(fitted);
        return cells >= width ? fitted : new string(' ', width - cells) + fitted;
    }

    private ModelPickerProviderInfo? FindProvider(string providerId) =>
        _providerMap.TryGetValue(providerId, out ModelPickerProviderInfo? info) ? info : null;
}

/// <summary>Seats <see cref="ModelPickerOverlay" /> on the overlay stack as a modal.</summary>
public sealed class ModelPickerOverlayLayer : OverlayLayerBase<ModelPickerOverlay>
{
    /// <summary>Stable layer id.</summary>
    public const string LayerId = "model-picker";

    /// <summary>Wraps a model picker.</summary>
    public ModelPickerOverlayLayer(ModelPickerOverlay overlay)
        : base(overlay, LayerId, opaque: true, hitTransparent: false, isModal: true)
    {
    }

    /// <inheritdoc />
    public override bool OnKey(in KeyEvent key) => Overlay.HandleKey(key);

    /// <inheritdoc />
    protected override Rect ComputeBoundsCore(Rect viewport) => Overlay.ComputeBox(viewport);

    /// <inheritdoc />
    protected override bool IsShownCore => Overlay.Visible;

    /// <inheritdoc />
    protected override void PaintCore(ScreenBuffer buffer, Rect box) => Overlay.Paint(buffer, Viewport);
}
