using System.Collections.Immutable;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Harbor.Abstractions.Providers;
using Harbor.App.Avalonia.Configuration;
using Harbor.App.Avalonia.Services;
using Harbor.Ui.Framework.Services;
using Harbor.Application.Configuration;
using Harbor.Desktop.Abstractions.Configuration;
using Harbor.Providers.OpenAiCompatible;
using Microsoft.Extensions.Logging;
namespace Harbor.App.Avalonia.ViewModels;
/// <summary>
///     Settings dialog view-model. Reads the persisted CommonConfig
///     (~/.harbor/config.json) and AvaloniaConfig (~/.harbor/avalonia.json)
///     on construction, lets the user edit a curated set of fields, and
///     atomically writes both back on Save. Theme handling is delegated
///     to <see cref="ThemeSettingsViewModel" />; per-provider config rows
///     are <see cref="ProviderConfigViewModel" /> instances that own their
///     own Save / Test commands.
/// </summary>
/// <remarks>
///     <para>
///         <b>Persistence:</b> Save calls
///         <see cref="ICommonConfigStore.SaveAsync(CommonConfig, CancellationToken)" />
///         and <see cref="IAppConfigStore{T}.SaveAsync(T, CancellationToken)" />,
///         both of which write atomically (temp file + rename) under a
///         SemaphoreSlim.
///     </para>
///     <para>
///         <b>No env-var mutation (#677).</b> An earlier revision called
///         <c>Environment.SetEnvironmentVariable</c> for <c>HARBOR_MODEL</c> /
///         <c>HARBOR_STORAGE</c> / <c>HARBOR_LOGLEVEL</c> / <c>OLLAMA_HOST</c>.
///         That is process state, not session state, and it was dead: every one
///         of those names is read ONCE during <c>AddHarbor</c> —
///         <c>StorageModule</c> resolves the backend,
///         <c>ConfigurationModule</c> resolves the model,
///         <c>ProviderFactories</c> snapshots <c>OLLAMA_HOST</c> into an
///         <c>HttpClient</c> — so nothing re-reads them after startup and the
///         write could not have changed the running app. It only leaked the
///         user's choice into every other component in the process, and into
///         every test that ran after it. Persistence is the config file, which
///         is what the next launch reads.
///     </para>
///     <para>
///         <b>No chosen defaults (#677).</b> Every field below is shown exactly
///         as the config record holds it, empty included. <c>CommonConfig</c>
///         owns the defaults (<c>DefaultProvider = "anthropic"</c>,
///         <c>LogLevel = "info"</c>, <c>AvaloniaConfig.FontFamily = "Inter"</c>),
///         and <c>StorageBackend = ""</c> means "not chosen" so the composition
///         preset resolves it (ADR-008 — CLI <c>jsonl</c>, desktop
///         <c>memory</c>). This view-model used to substitute <c>"ollama"</c>
///         and <c>"jsonl"</c> for those, which both disagreed with the core
///         and made the preset unreachable — the user could not unset the field,
///         because reopening the wizard wrote <c>"jsonl"</c> straight back.
///     </para>
///     <para>
///         <b>Cancel:</b> re-reads the persisted config and resets every
///         ObservableProperty back to the on-disk value, so the dialog
///         returns to the last-saved state without saving.
///     </para>
/// </remarks>
public sealed partial class SettingsViewModel : ObservableObject, ISettingsSearchContext
{
    private readonly IAppConfigStore<AvaloniaConfig> _appStore;
    private readonly IAuthResolver _authResolver;
    private readonly ICommonConfigStore _commonStore;
    private readonly IDispatcherAdapter _dispatcher;
    private readonly ILogger<SettingsViewModel> _logger;
    private readonly ILoggerFactory _loggerFactory;
    private readonly IProviderRegistry _providers;
    private readonly IToastService _toasts;
    private readonly Task _initialLoad;
    private AvaloniaConfig _app = new();
    private CommonConfig _common = new();

    /// <summary>
    ///     Full model id exactly as the config record holds it. Empty is a
    ///     legitimate stored value and is shown as such — see the class remarks.
    /// </summary>
    [ObservableProperty]
    private string _defaultModel = string.Empty;

    /// <summary>
    ///     Provider id exactly as the config record holds it. The record's own
    ///     default is <c>"anthropic"</c>
    ///     (<see cref="CommonConfig.DefaultProvider" />); this field never
    ///     supplies one.
    /// </summary>
    [ObservableProperty]
    private string _defaultProvider = string.Empty;

    /// <summary>Font family exactly as <c>AvaloniaConfig.FontFamily</c> holds it.</summary>
    [ObservableProperty]
    private string _fontFamily = string.Empty;

    /// <summary>Log level exactly as <c>CommonConfig.LogLevel</c> holds it.</summary>
    [ObservableProperty]
    private string _logLevel = string.Empty;

    /// <summary>
    ///     Ollama endpoint as it was read from the process environment at
    ///     startup. Display-only: <c>ProviderFactories</c> snapshots it into an
    ///     <c>HttpClient</c> while <c>AddHarbor</c> composes, so nothing this
    ///     screen does can change a running app. A running app's endpoint is a
    ///     launch-time input, not a setting (#677).
    /// </summary>
    [ObservableProperty]
    private string _ollamaHost = string.Empty;

    /// <summary>
    ///     Storage backend exactly as the config record holds it. <c>""</c> means
    ///     "not chosen" and is shown as an empty selection — the composition
    ///     preset decides (ADR-008).
    /// </summary>
    [ObservableProperty]
    private string _storageBackend = string.Empty;

    /// <summary>
    ///     Settings search text (K29). Empty means "show every section". This
    ///     is view state only: it is never persisted and Cancel clears it.
    /// </summary>
    [ObservableProperty]
    private string _searchQuery = string.Empty;

    /// <summary>Load failure text shown inline; empty when the stores loaded cleanly.</summary>
    [ObservableProperty]
    private string _loadError = string.Empty;

    /// <summary>True while the initial background config load is still running.</summary>
    [ObservableProperty]
    private bool _isLoading = true;

    /// <summary>Whether the initial load reported a failure and fell back to defaults.</summary>
    public bool HasLoadError => !string.IsNullOrEmpty(LoadError);

    /// <summary>Completes once the initial background load has been applied on the UI thread.</summary>
    public Task InitialLoad => _initialLoad;

    partial void OnLoadErrorChanged(string value) => OnPropertyChanged(nameof(HasLoadError));

    /// <summary>
    ///     Whether the current <see cref="SearchQuery" /> finds at least one
    ///     section. Drives the no-results state in the view.
    /// </summary>
    public bool HasSearchResults => SettingsSearch.HasMatches(SearchQuery);

    /// <summary>Whether a search filter is currently active.</summary>
    public bool IsFiltering => !string.IsNullOrWhiteSpace(SearchQuery);

    /// <summary>Keep the computed filter flags in step with the search text.</summary>
    partial void OnSearchQueryChanged(string value)
    {
        OnPropertyChanged(nameof(HasSearchResults));
        OnPropertyChanged(nameof(IsFiltering));
    }

    /// <summary>Clear the search box and restore the full settings list.</summary>
    [RelayCommand]
    private void ClearSearch() => SearchQuery = string.Empty;

    /// <summary>Construct the settings view-model and load the persisted config.</summary>
    /// <param name="themeReader">Read-only view of the active theme (for <c>ThemeSettings</c>).</param>
    /// <param name="themeApplier">Theme applier forwarded to <c>ThemeSettings</c>.</param>
    /// <param name="logger">Sink for view-model diagnostics.</param>
    /// <param name="loggerFactory">Factory for the per-session loggers this view-model creates.</param>
    /// <param name="toasts">Transient notifications surface for the user.</param>
    /// <param name="commonStore">Cross-desktop configuration, the one both apps read.</param>
    /// <param name="appStore">Avalonia-only configuration layered over the common store.</param>
    /// <param name="providers">Provider registry, for the model picker.</param>
    /// <param name="authResolver">
    ///     The single source of truth on whether a provider is authorized (#671).
    ///     The view-model does not inspect key stores itself.
    /// </param>
    /// <param name="dispatcher">UI-thread dispatcher used to apply the background load.</param>
    public SettingsViewModel(
        IThemeReader themeReader,
        IThemeApplier themeApplier,
        ILogger<SettingsViewModel> logger,
        ILoggerFactory loggerFactory,
        IToastService toasts,
        ICommonConfigStore commonStore,
        IAppConfigStore<AvaloniaConfig> appStore,
        IProviderRegistry providers,
        IAuthResolver authResolver,
        IDispatcherAdapter dispatcher)
    {
        _logger = logger;
        _loggerFactory = loggerFactory;
        _toasts = toasts;
        _commonStore = commonStore;
        _appStore = appStore;
        _providers = providers;
        _authResolver = authResolver;
        _dispatcher = dispatcher;

        ThemeSettings = new ThemeSettingsViewModel(themeReader, themeApplier);
        // #677: start from the records' own defaults while the async load runs.
        // The loaded values replace these once the background task completes.
        ThemeSettings.Restore(_common.Theme);
        DefaultProvider = _common.DefaultProvider ?? string.Empty;
        DefaultModel = _common.DefaultModel ?? string.Empty;
        FontFamily = _app.FontFamily ?? string.Empty;
        StorageBackend = _common.StorageBackend ?? string.Empty;
        LogLevel = _common.LogLevel ?? string.Empty;
        // Read-only display of a launch-time input — see the _ollamaHost doc.
        OllamaHost = Environment.GetEnvironmentVariable("OLLAMA_HOST") ?? string.Empty;

        _initialLoad = LoadInitialAsync();
    }

    private async Task LoadInitialAsync()
    {
        CommonConfig common = new();
        AvaloniaConfig app = new();
        List<ProviderRow> rows = new();
        string? error = null;
        try
        {
            (common, app, error, rows) = await Task.Run(async () =>
            {
                var errors = new List<string>();
                var commonResult = await _commonStore.LoadAsync().ConfigureAwait(false);
                if (commonResult.IsFailure) errors.Add(commonResult.Error);
                CommonConfig loadedCommon = commonResult.IsSuccess
                    ? commonResult.Value
                    : new CommonConfig();

                var appResult = await _appStore.LoadAsync().ConfigureAwait(false);
                if (appResult.IsFailure) errors.Add(appResult.Error);
                AvaloniaConfig loadedApp = appResult.IsSuccess
                    ? appResult.Value
                    : new AvaloniaConfig();

                List<ProviderRow> providerRows = await LoadProviderRowsAsync(loadedCommon).ConfigureAwait(false);
                return (
                    loadedCommon,
                    loadedApp,
                    errors.Count == 0 ? null : string.Join("; ", errors),
                    providerRows);
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            error = ex.Message;
        }

        var applied = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _dispatcher.Post(() =>
        {
            try
            {
                ApplyLoaded(common, app, rows, error);
            }
            finally
            {
                applied.TrySetResult();
            }
        });
        await applied.Task.ConfigureAwait(false);
    }

    private async Task<List<ProviderRow>> LoadProviderRowsAsync(CommonConfig common)
    {
        var rows = new List<ProviderRow>();
        foreach (var pid in _providers.GetRegisteredProviderIds())
        {
            string id = pid.Value;
            var preset = ProviderPresets.Find(id);
            string displayName = preset?.DisplayName ?? id;
            bool requiresKey = preset?.RequiresApiKey ?? true;
            common.ApiKeys.TryGetValue(id, out string? savedKey);
            string apiKey = savedKey ?? string.Empty;

            bool authenticated = false;
            try
            {
                var authResult = await _authResolver.ResolveApiKeyAsync(id).ConfigureAwait(false);
                authenticated = authResult.IsSuccess;
            }
            catch (Exception ex)
            {
                SettingsViewModelLog.AuthResolutionThrew(_logger, ex, id);
            }

            rows.Add(new ProviderRow(id, displayName, apiKey, requiresKey, authenticated));
        }
        return rows;
    }

    private void ApplyLoaded(
        CommonConfig common,
        AvaloniaConfig app,
        IReadOnlyList<ProviderRow> rows,
        string? error)
    {
        _common = common;
        _app = app;
        // Restore, not assignment: a saved value may be a PALETTE name (#583), and
        // the theme view-model has to know which of the two shapes it is holding.
        ThemeSettings.Restore(_common.Theme);
        // #677: every field is shown EXACTLY as the record holds it. An absent
        // key already yields the record's own default, and an empty StorageBackend
        // means "not chosen" so the composition preset resolves it.
        DefaultProvider = _common.DefaultProvider ?? string.Empty;
        DefaultModel = _common.DefaultModel ?? string.Empty;
        FontFamily = _app.FontFamily ?? string.Empty;
        StorageBackend = _common.StorageBackend ?? string.Empty;
        LogLevel = _common.LogLevel ?? string.Empty;

        ProviderConfigs.Clear();
        foreach (ProviderRow row in rows)
        {
            ProviderConfigs.Add(new ProviderConfigViewModel(
                row.Id, row.DisplayName, row.ApiKey, row.RequiresKey, row.Authenticated,
                _commonStore, _providers, _toasts,
                _loggerFactory.CreateLogger<ProviderConfigViewModel>(), _authResolver));
        }

        LoadError = error ?? string.Empty;
        IsLoading = false;
        if (!string.IsNullOrEmpty(error))
        {
            SettingsViewModelLog.SettingsLoadFailed(_logger, error);
            _toasts.Show($"Could not load settings; showing defaults: {error}", ToastKind.Error);
        }
    }

    private readonly record struct ProviderRow(
        string Id,
        string DisplayName,
        string ApiKey,
        bool RequiresKey,
        bool Authenticated);

    /// <summary>
    ///     Theme selection + preview sub-view-model. Bound by XAML as
    ///     <c>{Binding ThemeSettings.Theme}</c> /
    ///     <c>{Binding ThemeSettings.ApplyThemeCommand}</c>.
    /// </summary>
    public ThemeSettingsViewModel ThemeSettings { get; }

    /// <summary>Diagnostics (A11): theme as seen by the LAST store load.</summary>
    public string DebugPersistedTheme => _common.Theme;

    /// <summary>Diagnostics (A11): directory the common store reads/writes.</summary>
    public string DebugConfigDirectory => _common.ConfigDirectory;

    /// <summary>
    ///     Per-provider configuration rows (API key input + auth status +
    ///     Save / Test commands). Built from the registry + persisted
    ///     <c>ApiKeys</c> dictionary.
    /// </summary>
    public ObservableCollection<ProviderConfigViewModel> ProviderConfigs { get; } = new();

    /// <summary>
    ///     Reusable picker view-model used inside Settings to browse models.
    ///     Resolved lazily on first access so the constructor stays cheap.
    /// </summary>
    public ProviderModelPickerViewModel? Picker { get; set; }

    /// <summary>
    ///     #2681 G17: provider ids offered by the Settings picker. Read from the
    ///     preset catalogue the onboarding wizard and <c>/providers</c> use, so a
    ///     new <c>providers/*.json</c> reaches this ComboBox without a C# edit.
    /// </summary>
    public IReadOnlyList<string> AvailableProviderIds { get; } =
        ProviderPresets.All.Select(static preset => preset.Id).ToArray();

    /// <summary>
    ///     #2681 G17: the ComboBox selection, kept separate from
    ///     <see cref="DefaultProvider" />. An unset or hand-edited id is not in
    ///     the catalogue; letting an unmatched ComboBox write null back would
    ///     erase a persisted value that the config still considers valid.
    /// </summary>
    public string? SelectedProviderId
    {
        get => DefaultProvider is { Length: > 0 } id
               && AvailableProviderIds.Contains(id, StringComparer.Ordinal)
            ? id
            : null;
        set
        {
            if (value is not null && !string.Equals(value, DefaultProvider, StringComparison.Ordinal))
            {
                DefaultProvider = value;
            }
        }
    }

    /// <summary>Keep the picker in sync when the config is reset or loaded.</summary>
    partial void OnDefaultProviderChanged(string value) =>
        OnPropertyChanged(nameof(SelectedProviderId));

    /// <summary>
    ///     Save settings: persist CommonConfig + AvaloniaConfig to disk, apply
    ///     the theme immediately, and emit a success toast.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         The user's choice survives a restart because it is in the JSON
    ///         files, which is what the next launch reads. This method writes
    ///         nothing else — in particular it does NOT touch
    ///         <c>Environment</c> (#677). An earlier revision mirrored the
    ///         values into <c>HARBOR_MODEL</c> / <c>HARBOR_STORAGE</c> /
    ///         <c>HARBOR_LOGLEVEL</c> / <c>OLLAMA_HOST</c>, which is process
    ///         state: every one of those names is read once while
    ///         <c>AddHarbor</c> composes, so the write reached nothing and
    ///         outlived the session in a way the user cannot see or undo.
    ///     </para>
    ///     <para>
    ///         An unset <see cref="StorageBackend" /> is written back as unset.
    ///         That is the point: the next launch falls through to the
    ///         composition preset, and this screen is not the thing that picks a
    ///         backend.
    ///     </para>
    /// </remarks>
    [RelayCommand]
    private async Task SaveAsync()
    {
        if (!_initialLoad.IsCompleted)
        {
            await _initialLoad.ConfigureAwait(true);
        }

        _common = _common with
        {
            // PersistedTheme, not Theme: ThemeSettings.Theme holds the VARIANT the
            // ComboBox lists, and a palette chosen from the thumbnail list is what
            // the user actually wants back on the next launch (#583).
            Theme = ThemeSettings.PersistedTheme,
            DefaultProvider = DefaultProvider,
            DefaultModel = DefaultModel,
            StorageBackend = StorageBackend,
            LogLevel = LogLevel,
            // Persist every provider's API key from the per-provider rows.
            // Empty strings are dropped so we don't overwrite an existing key
            // with nothing if the user cleared a row.
            ApiKeys = ProviderConfigs
                .Where(r => !string.IsNullOrWhiteSpace(r.ApiKey))
                .ToImmutableDictionary(r => r.Id, r => r.ApiKey, StringComparer.Ordinal)
        };
        _app = _app with { FontFamily = FontFamily, Theme = ThemeSettings.PersistedTheme };

        var commonResult = await _commonStore.SaveAsync(_common).ConfigureAwait(true);
        var appResult = await _appStore.SaveAsync(_app).ConfigureAwait(true);

        if (commonResult.IsSuccess && appResult.IsSuccess)
        {
            // Apply the theme immediately so the user sees the change without
            // a restart. ThemeService.Apply(string) takes a variant or a palette
            // name, which is the same string that was just persisted (#583).
            ThemeSettings.Apply(ThemeSettings.PersistedTheme);
            // ollamaHost is logged for traceability only: it is a launch-time
            // input, not something this save can change.
            SettingsViewModelLog.SettingsSaved(_logger,
                ThemeSettings.PersistedTheme, DefaultProvider, DefaultModel, StorageBackend, LogLevel, FontFamily, OllamaHost);
            _toasts.Show($"Settings saved — theme: {ThemeSettings.PersistedTheme}, model: {DefaultProvider}/{DefaultModel}.", ToastKind.Success);
        }
        else
        {
            string? error = commonResult.IsFailure ? commonResult.Error : appResult.Error;
            SettingsViewModelLog.SettingsSaveFailed(_logger, error);
            _toasts.Show($"Could not save settings: {error}", ToastKind.Error);
        }
    }

    /// <summary>Cancel: revert every ObservableProperty to the last-saved value.</summary>
    [RelayCommand]
    private void Cancel()
    {
        // Search is view state, not config: a cancelled dialog returns to the
        // full, unfiltered list as well as to the last-saved values.
        SearchQuery = string.Empty;
        ThemeSettings.Restore(_common.Theme);
        DefaultProvider = _common.DefaultProvider ?? string.Empty;
        DefaultModel = _common.DefaultModel ?? string.Empty;
        FontFamily = _app.FontFamily ?? string.Empty;
        StorageBackend = _common.StorageBackend ?? string.Empty;
        LogLevel = _common.LogLevel ?? string.Empty;
    }

    /// <summary>
    ///     Re-run the first-launch onboarding wizard. Sets
    ///     <see cref="CommonConfig.OnboardingCompleted" /> back to <c>false</c>
    ///     and persists it, then asks the user to restart.
    /// </summary>
    [RelayCommand]
    private async Task RerunOnboardingAsync()
    {
        var result = await _commonStore.UpdateAsync(cfg => cfg with
        {
            OnboardingCompleted = false
        }).ConfigureAwait(true);

        if (result.IsSuccess)
        {
            _toasts.Show("Onboarding reset — restart Harbor to run the wizard again.", ToastKind.Success);
            SettingsViewModelLog.OnboardingReset(_logger);
        }
        else
        {
            _toasts.Show($"Could not reset onboarding: {result.Error}", ToastKind.Error);
            SettingsViewModelLog.OnboardingResetFailed(_logger, result.Error);
        }
    }
}

/// <summary>
///     SG14: BCL <c>[LoggerMessage]</c> delegates for <see cref="SettingsViewModel" />.
///     Templates, levels and operands are 1-to-1 with the former <c>LogX</c> calls.
/// </summary>
internal static partial class SettingsViewModelLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Debug, Message = "Settings auth resolution threw for {Provider}")]
    public static partial void AuthResolutionThrew(ILogger logger, Exception ex, string provider);

    [LoggerMessage(EventId = 2, Level = LogLevel.Information, Message = "Settings saved: theme={Theme}, provider={Provider}, model={Model}, storage={Storage}, log={LogLevel}, font={Font}, ollamaHost={OllamaHost}")]
    public static partial void SettingsSaved(ILogger logger, string theme, string provider, string model, string storage, string logLevel, string font, string ollamaHost);

    [LoggerMessage(EventId = 3, Level = LogLevel.Error, Message = "Settings save failed: {Error}")]
    public static partial void SettingsSaveFailed(ILogger logger, string? error);

    [LoggerMessage(EventId = 4, Level = LogLevel.Information, Message = "Onboarding reset by user — restart required.")]
    public static partial void OnboardingReset(ILogger logger);

    [LoggerMessage(EventId = 5, Level = LogLevel.Error, Message = "Onboarding reset failed: {Error}")]
    public static partial void OnboardingResetFailed(ILogger logger, string error);

    [LoggerMessage(EventId = 6, Level = LogLevel.Warning, Message = "Failed to load settings, using defaults: {Error}")]
    public static partial void SettingsLoadFailed(ILogger logger, string error);
}
