using System.Collections.Immutable;
using System.Globalization;
using CSharpFunctionalExtensions;

namespace Harbor.Ui.App.ModelPicker;

/// <summary>
///     Renderer-neutral state of the unified model picker: open/closed state,
///     provider rail, scope, query/free-only filters, visible rows, selection,
///     scroll offsets, loading/error/empty readouts, current-model marker,
///     recent providers and favorites. Stored in <c>HarborUiState.ModelPicker</c>
///     and folded only by <see cref="ModelPickerReducer" />.
/// </summary>
public sealed record ModelPickerUiState
{
    internal const int DefaultPageFallbackRows = 10;
    internal const int RecentLimit = 8;

    /// <summary>Closed, empty picker snapshot.</summary>
    public static readonly ModelPickerUiState Empty = new();

    /// <summary>True while the picker is open.</summary>
    public bool IsOpen { get; init; }

    /// <summary>Loading/ready/error phase.</summary>
    public ModelPickerPhase Phase { get; init; } = ModelPickerPhase.Ready;

    /// <summary>Trimmed catalogue error text, empty outside the error phase.</summary>
    public string ErrorMessage { get; init; } = string.Empty;

    /// <summary>Current search query.</summary>
    public string Query { get; init; } = string.Empty;

    /// <summary>True when only free rows are shown.</summary>
    public bool FreeOnly { get; init; }

    /// <summary>Active provider scope.</summary>
    public ModelPickerScope Scope { get; init; } = ModelPickerScope.All;

    /// <summary>Provider id for <see cref="ModelPickerScope.Provider" />; empty otherwise.</summary>
    public string ActiveProviderId { get; init; } = string.Empty;

    /// <summary>Selected visible-row index.</summary>
    public int SelectedIndex { get; init; }

    /// <summary>First visible-row offset.</summary>
    public int Offset { get; init; }

    /// <summary>Active provider-rail index.</summary>
    public int ActiveRailIndex { get; init; }

    /// <summary>First visible rail-row offset.</summary>
    public int RailOffset { get; init; }

    /// <summary>List viewport rows last reported by the renderer.</summary>
    public int LastVisibleRows { get; init; } = DefaultPageFallbackRows;

    /// <summary>Total rows in the active scope before the free-only filter.</summary>
    public int ScopeTotalCount { get; init; }

    /// <summary>Free rows in the active scope before the free-only filter.</summary>
    public int ScopeFreeCount { get; init; }

    /// <summary>Currently active provider id (the marker column).</summary>
    public string CurrentProviderId { get; init; } = string.Empty;

    /// <summary>Currently active model id (the marker column).</summary>
    public string CurrentModelId { get; init; } = string.Empty;

    /// <summary>Provider rail entries.</summary>
    public ImmutableArray<ModelPickerProviderInfo> Providers { get; init; } = [];

    /// <summary>Normalized catalogue model rows.</summary>
    public ImmutableArray<ModelPickerModel> Models { get; init; } = [];

    /// <summary>Favorite provider ids, normalized and de-duplicated.</summary>
    public ImmutableArray<string> FavoriteProviders { get; init; } = [];

    /// <summary>Recent provider ids, most recent first (max eight).</summary>
    public ImmutableArray<string> RecentProviders { get; init; } = [];

    /// <summary>Rows visible after scope, free-only and query filters.</summary>
    public ImmutableArray<ModelPickerEntry> VisibleEntries { get; init; } = [];

    /// <summary>Provider rail rows for the current catalogue.</summary>
    public ImmutableArray<ModelPickerRailItem> Rail { get; init; } = [];

    internal ImmutableArray<ModelPickerEntry> AllEntries { get; init; } = [];

    internal ImmutableArray<ModelPickerEntry> AllFreeEntries { get; init; } = [];

    internal ImmutableDictionary<string, ImmutableArray<ModelPickerEntry>> ByProviderAll { get; init; } =
        ImmutableDictionary<string, ImmutableArray<ModelPickerEntry>>.Empty.WithComparers(StringComparer.OrdinalIgnoreCase);

    internal ImmutableDictionary<string, ImmutableArray<ModelPickerEntry>> ByProviderFree { get; init; } =
        ImmutableDictionary<string, ImmutableArray<ModelPickerEntry>>.Empty.WithComparers(StringComparer.OrdinalIgnoreCase);

    internal ImmutableArray<ModelPickerEntry> RecentEntries { get; init; } = [];

    internal ImmutableArray<ModelPickerEntry> RecentFreeEntries { get; init; } = [];

    internal ImmutableArray<ModelPickerEntry> FavoriteEntries { get; init; } = [];

    internal ImmutableArray<ModelPickerEntry> FavoriteFreeEntries { get; init; } = [];

    /// <summary>Number of visible model rows.</summary>
    public int VisibleCount => VisibleEntries.Length;

    /// <summary>Number of provider-rail rows.</summary>
    public int RailCount => Rail.Length;

    /// <summary>Visible model rows in display order.</summary>
    public IReadOnlyList<ModelPickerModel> VisibleModels
    {
        get
        {
            if (VisibleEntries.IsEmpty)
            {
                return Array.Empty<ModelPickerModel>();
            }

            var models = new ModelPickerModel[VisibleEntries.Length];
            for (int i = 0; i < VisibleEntries.Length; i++)
            {
                models[i] = VisibleEntries[i].Model;
            }

            return models;
        }
    }

    /// <summary>Currently highlighted model, or none when the view is empty.</summary>
    public Maybe<ModelPickerModel> SelectedModel
    {
        get
        {
            if (VisibleEntries.IsEmpty)
            {
                return Maybe<ModelPickerModel>.None;
            }

            int index = Math.Clamp(SelectedIndex, 0, VisibleEntries.Length - 1);
            return Maybe.From(VisibleEntries[index].Model);
        }
    }

    /// <summary>Header summary text for the current scope/filter state.</summary>
    public string SummaryText
    {
        get
        {
            if (Phase == ModelPickerPhase.Loading)
            {
                return "loading…";
            }

            if (Phase == ModelPickerPhase.Error)
            {
                return "error";
            }

            if (FreeOnly)
            {
                return $"{ScopeFreeCount} free of {ScopeTotalCount}";
            }

            if (Query.Trim().Length > 0)
            {
                return $"{VisibleCount} of {ScopeTotalCount} models";
            }

            if (Scope == ModelPickerScope.All)
            {
                return $"{ScopeTotalCount} models · {ScopeFreeCount} free";
            }

            return $"{ScopeLabel} · {ScopeTotalCount} models · {ScopeFreeCount} free";
        }
    }

    /// <summary>Footer position text (<c>selected / visible</c>).</summary>
    public string PositionText
    {
        get
        {
            if (VisibleEntries.IsEmpty)
            {
                return "0 / 0";
            }

            int selected = Math.Clamp(SelectedIndex, 0, VisibleEntries.Length - 1) + 1;
            return selected.ToString(CultureInfo.InvariantCulture)
                + " / "
                + VisibleEntries.Length.ToString(CultureInfo.InvariantCulture);
        }
    }

    /// <summary>Empty/loading/error title shown in the table body.</summary>
    public string EmptyTitle
    {
        get
        {
            if (Phase == ModelPickerPhase.Loading)
            {
                return "Loading models…";
            }

            if (Phase == ModelPickerPhase.Error)
            {
                return "Failed to load models";
            }

            if (VisibleEntries.Length > 0)
            {
                return string.Empty;
            }

            if (Query.Trim().Length > 0)
            {
                return $"No models match \"{Query.Trim()}\"";
            }

            if (Scope == ModelPickerScope.Provider)
            {
                ModelPickerProviderInfo? info = FindProvider(ActiveProviderId);
                if (info is { RequiresApiKey: true, HasApiKey: false })
                {
                    return $"No API key for {ActiveProviderId}";
                }

                if (FreeOnly && ScopeTotalCount > 0)
                {
                    return $"No free models in {ActiveProviderId}";
                }

                if (ScopeTotalCount == 0)
                {
                    return $"No models for {ActiveProviderId}";
                }
            }

            if (FreeOnly && ScopeTotalCount > 0)
            {
                return Scope == ModelPickerScope.All
                    ? "No free models available"
                    : "No free models in this view";
            }

            if (Scope == ModelPickerScope.Recent)
            {
                return "No recent models";
            }

            if (Scope == ModelPickerScope.Favorites)
            {
                return "No favorites yet";
            }

            return AllEntries.IsEmpty
                ? "No providers connected"
                : "No models available";
        }
    }

    /// <summary>Empty/loading/error hint shown under the title.</summary>
    public string EmptyHint
    {
        get
        {
            if (Phase == ModelPickerPhase.Loading)
            {
                return "Fetching the provider catalogue";
            }

            if (Phase == ModelPickerPhase.Error)
            {
                return ErrorMessage.Length > 0
                    ? ErrorMessage + " · Enter or R to retry"
                    : "Enter or R to retry";
            }

            if (VisibleEntries.Length > 0)
            {
                return string.Empty;
            }

            if (Query.Trim().Length > 0)
            {
                return "Esc clears search";
            }

            if (Scope == ModelPickerScope.Provider)
            {
                ModelPickerProviderInfo? info = FindProvider(ActiveProviderId);
                if (info is { RequiresApiKey: true, HasApiKey: false })
                {
                    return "Run /providers to set a key";
                }

                if (FreeOnly && ScopeTotalCount > 0)
                {
                    return "F or Esc clears Free only";
                }
            }

            if (FreeOnly && ScopeTotalCount > 0)
            {
                return "F or Esc clears Free only";
            }

            if (Scope == ModelPickerScope.Recent)
            {
                return "Pick a model to populate Recent";
            }

            if (Scope == ModelPickerScope.Favorites)
            {
                return "Favorite providers appear here";
            }

            return "Run /providers to connect a provider";
        }
    }

    /// <summary>Short label for the active provider scope.</summary>
    public string ScopeLabel
    {
        get
        {
            switch (Scope)
            {
                case ModelPickerScope.Recent:
                    return "Recent";
                case ModelPickerScope.Favorites:
                    return "Favorites";
                case ModelPickerScope.Provider:
                    return ActiveProviderId;
                default:
                    return "All";
            }
        }
    }

    internal ModelPickerProviderInfo? FindProvider(string providerId)
    {
        if (providerId.Length == 0)
        {
            return null;
        }

        for (int i = 0; i < Providers.Length; i++)
        {
            if (string.Equals(Providers[i].Id, providerId, StringComparison.OrdinalIgnoreCase))
            {
                return Providers[i];
            }
        }

        return null;
    }
}
