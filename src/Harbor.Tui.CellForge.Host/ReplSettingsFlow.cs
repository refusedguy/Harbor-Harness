using System.Security.Cryptography;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Filesystem;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Tools;
using Harbor.DesignSystem;
using Harbor.Tui.CellForge;
using Harbor.Tui.CellForge.Brand;
using Harbor.Tui.CellForge.Mascot;
using Harbor.Tui.CellForge.Raster.Welcome;
using Harbor.Tui.CellForge.Welcome;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.App.Panels;
using Harbor.Ui.App.Settings;
using Harbor.Ui.App.State;
using Harbor.Ui.App.Welcome;
namespace Harbor.Tui.CellForge.Host;

/// <summary>
///     Owns the CellForge REPL's settings flow: the settings window/controller
///     and its context, model-choice loading, model/provider/agent edit and
///     session-value application, mascot catalog load/invalidate/reload, live
///     settings application (welcome scene, mascot, theme, sidebar/hints) and
///     the mascot directory watcher. The runner keeps only the host surface
///     and delegates settings entry points to this owner.
/// </summary>
internal sealed class ReplSettingsFlow(CellForgeReplRunner host) : IDisposable
{
    private SettingsWindow? _window;
    private SettingsController? _controller;
    private SettingsWindowLayer? _layer;
    private bool _modelsRequested;
    private volatile IReadOnlyList<string> _modelChoices = Array.Empty<string>();
    private ReplMascotCatalog? _mascotCatalog;
    private readonly Dictionary<string, MascotPack> _bakedMascotPacks = new(StringComparer.OrdinalIgnoreCase);
    private MascotPack? _activeMascotPack;
    private MascotPack _activePanelPack = MascotPack.BuiltIn;
    private MascotQuips? _mascotQuips;
    private IDisposable? _mascotWatcher;
    private volatile bool _mascotReloadRequested;
    private bool _themePaletteApplied;

    /// <summary>Current persisted UI preferences; creates the settings controller lazily.</summary>
    internal UiSettings Current => Controller.Current;

    /// <summary>Settings controller backing the window and live settings application.</summary>
    internal SettingsController Controller => _controller ??= CreateController();

    /// <summary>Interactive settings window (Ctrl+, / /settings).</summary>
    internal SettingsWindow Window => _window ??= CreateWindow();

    /// <summary>Overlay layer that paints and hit-tests the settings window.</summary>
    internal SettingsWindowLayer Layer => _layer ??= new SettingsWindowLayer(Window);

    /// <summary>Mascot quip engine configured from the current settings.</summary>
    internal MascotQuips Quips =>
        _mascotQuips ??= new MascotQuips(MascotQuipMode.Off, "auto", MascotPack.BuiltIn, TimeProvider.System);

    /// <summary>Pack currently applied to the welcome stage and footer mascot.</summary>
    internal MascotPack ActivePanelPack => _activePanelPack;

    /// <summary>Welcome scene resolved for this launch (projected from the welcome slice).</summary>
    internal WelcomeSceneId ResolvedWelcomeScene => WelcomeSceneIds.ToSceneId(host.WelcomeController.State.ResolvedScene);

    /// <summary>True when an explicit settings theme owns the palette.</summary>
    internal bool ThemePaletteApplied => _themePaletteApplied;

    /// <summary>Refreshes the open settings window's context after panel changes.</summary>
    internal void RefreshSettingsPanelContext()
    {
        if (_window is not null)
        {
            _window.Editor.UpdateContext(BuildMascotSettingsContext(LoadMascotCatalog()));
        }
    }

    private SettingsController CreateController()
    {
        var controller = new SettingsController(host.Ports.Config.Preferences);
        controller.Changed += ApplySettingsChanged;
        return controller;
    }

    private SettingsWindow CreateWindow()
    {
        ReplMascotCatalog catalog = LoadMascotCatalog();
        SettingsContext context = BuildMascotSettingsContext(catalog);
        return new SettingsWindow(Controller, context);
    }

    private IReadOnlyList<SettingsPanelOption> BuildSettingsPanelOptions()
    {
        IReadOnlyList<IPanelProvider> all = host.Panels.Registry.All;
        var panels = new List<SettingsPanelOption>(all.Count);
        for (int i = 0; i < all.Count; i++)
        {
            panels.Add(new SettingsPanelOption(all[i].Id, all[i].Title));
        }

        return panels;
    }

    private SettingsContext BuildMascotSettingsContext(ReplMascotCatalog catalog)
    {
        var packIds = new List<string>(catalog.PackIds);
        var locales = new HashSet<string>(catalog.QuipLocales, StringComparer.OrdinalIgnoreCase);

        var providerChoices = new List<string>();
        foreach (ProviderId provider in host.Catalog.GetRegisteredProviderIds())
        {
            if (!string.IsNullOrWhiteSpace(provider.Value)
                && !providerChoices.Contains(provider.Value, StringComparer.OrdinalIgnoreCase))
            {
                providerChoices.Add(provider.Value);
            }
        }
        providerChoices.Sort(StringComparer.OrdinalIgnoreCase);

        var agentChoices = new List<string>();
        foreach (AgentDefinition definition in host.Catalog.GetAllAgents())
        {
            string name = definition.Name.Value;
            if (!string.IsNullOrWhiteSpace(name) && !agentChoices.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                agentChoices.Add(name);
            }
        }
        agentChoices.Sort(StringComparer.OrdinalIgnoreCase);

        Session sessionModel = host.SessionModel;
        return new SettingsContext(
            sessionModel.Model,
            sessionModel.ProviderId,
            sessionModel.Agent)
        {
            MascotPacks = packIds,
            QuipLocales = new List<string>(locales),
            ProviderChoices = providerChoices,
            ModelChoices = _modelChoices,
            AgentChoices = agentChoices,
            Panels = BuildSettingsPanelOptions(),
            ApplySessionValue = ApplySettingsSessionValue,
            OpenModelPicker = () =>
            {
                TaskFireAndForget.Forget(
                    host.Overlays.ModelPicker.OpenAsync(CancellationToken.None),
                    ex => CellForgeReplRunnerLog.ModelPickerLoadFailed(host.Log, ex));
                return true;
            },
        };
    }

    private void RequestSettingsModelChoices()
    {
        if (_modelsRequested)
        {
            return;
        }

        _modelsRequested = true;
        TaskFireAndForget.Forget(
            LoadSettingsModelChoicesAsync(),
            ex => CellForgeReplRunnerLog.SettingsModelChoicesFailed(host.Log, ex));
    }

    private async Task LoadSettingsModelChoicesAsync()
    {
        Result<IReadOnlyList<ModelInfo>> loaded =
            await host.Catalog.GetAllModelsAsync(CancellationToken.None).ConfigureAwait(false);
        if (loaded.IsFailure)
        {
            _modelsRequested = false;
            return;
        }

        var models = new List<string>();
        foreach (ModelInfo model in loaded.Value)
        {
            if (string.IsNullOrWhiteSpace(model.ProviderId) || string.IsNullOrWhiteSpace(model.Id))
            {
                continue;
            }

            string canonical = model.ProviderId + "/" + model.Id;
            if (!models.Contains(canonical, StringComparer.OrdinalIgnoreCase))
            {
                models.Add(canonical);
            }
        }

        models.Sort(StringComparer.OrdinalIgnoreCase);
        _modelChoices = models;
        if (_window is not null)
        {
            _window.Editor.UpdateModelChoices(models);
            host._replStore.DamageAll();
            host._wake.Writer.TryWrite(null);
        }
    }

    private Result<SettingsSessionValues> ApplySettingsSessionValue(string id, string value)
    {
        if (host.IsAgentRunning)
        {
            return Result.Failure<SettingsSessionValues>(
                "Agent is busy — wait for completion or press Esc / Ctrl+C to abort.");
        }

        string trimmed = value.Trim();
        Session sessionModel = host.SessionModel;
        AgentDefinition? currentAgent =
            host.Catalog.GetAgent(AgentName.Create(sessionModel.Agent)).GetValueOrDefault();

        if (string.Equals(id, "model", StringComparison.Ordinal))
        {
            return ResolveSettingsModel(trimmed).Bind(reference =>
            {
                string canonical = reference.ToString();
                Result updated = host.Config
                    .SetModelAsync(reference.ProviderId.Value, canonical, CancellationToken.None)
                    .ConfigureAwait(false).GetAwaiter().GetResult();
                if (updated.IsFailure)
                {
                    return updated.ConvertFailure<SettingsSessionValues>();
                }

                ApplyModelSessionEdit(
                    reference.ProviderId.Value,
                    reference.ModelId,
                    sessionModel.Agent,
                    canonical,
                    currentAgent);
                return Result.Success(new SettingsSessionValues(
                    host.SessionModel.Model, host.SessionModel.ProviderId, host.SessionModel.Agent));
            });
        }

        if (string.Equals(id, "provider", StringComparison.Ordinal))
        {
            return ProviderId.TryCreate(trimmed)
                .Bind(provider => ModelRef.Qualify(provider.Value, sessionModel.Model))
                .Bind(qualified =>
                {
                    Result updated = host.Config
                        .SetModelAsync(qualified.ProviderId.Value, qualified.ToString(), CancellationToken.None)
                        .ConfigureAwait(false).GetAwaiter().GetResult();
                    if (updated.IsFailure)
                    {
                        return updated.ConvertFailure<SettingsSessionValues>();
                    }

                    ApplyModelSessionEdit(
                        qualified.ProviderId.Value,
                        qualified.ModelId,
                        sessionModel.Agent,
                        qualified.ToString(),
                        currentAgent);
                    return Result.Success(new SettingsSessionValues(
                        host.SessionModel.Model, host.SessionModel.ProviderId, host.SessionModel.Agent));
                });
        }

        if (string.Equals(id, "agent", StringComparison.Ordinal))
        {
            return AgentName.TryCreate(trimmed)
                .Bind(agent => host.Catalog.GetAgent(agent))
                .Bind(definition =>
                {
                    Result updated = host.Config
                        .SetAgentAsync(definition.Name.Value, CancellationToken.None)
                        .ConfigureAwait(false).GetAwaiter().GetResult();
                    if (updated.IsFailure)
                    {
                        return updated.ConvertFailure<SettingsSessionValues>();
                    }

                    sessionModel = sessionModel with { Agent = definition.Name.Value };
                    host.SessionModel = sessionModel;
                    host.InitializeAgent(sessionModel, definition);
                    _ = host._replStore.Dispatch(new HarborAppMsg.ConfigureRuntime(
                        sessionModel.Model, sessionModel.ProviderId, sessionModel.Agent));
                    if (host.Screen.Sidebar is { } sidebar)
                    {
                        sidebar.State = sidebar.State with { Agent = definition.Name.Value };
                    }

                    host._selection.Clear();
                    host._replStore.DamageAll();
                    host._wake.Writer.TryWrite(null);
                    return Result.Success(new SettingsSessionValues(
                        sessionModel.Model, sessionModel.ProviderId, sessionModel.Agent));
                });
        }

        return Result.Failure<SettingsSessionValues>("Unknown setting");
    }

    private void ApplyModelSessionEdit(
        string providerId,
        string modelId,
        string agent,
        string canonical,
        AgentDefinition? agentDefinition)
    {
        host._status.Model = canonical;
        if (host.Screen.Sidebar is { } sidebar)
        {
            int window = host.ResolveContextWindowAsync(providerId, modelId, CancellationToken.None)
                .ConfigureAwait(false).GetAwaiter().GetResult();
            sidebar.State = sidebar.State with
            {
                Model = canonical,
                ContextWindow = window,
                Agent = agent,
            };
        }

        host._selection.Clear();
        if (agentDefinition is { } definition)
        {
            Session sessionModel = host.SessionModel with { ProviderId = providerId, Model = modelId };
            host.SessionModel = sessionModel;
            host.InitializeAgent(sessionModel, definition.WithModel(modelId, providerId));
            _ = host._replStore.Dispatch(new HarborAppMsg.ConfigureRuntime(
                sessionModel.Model, sessionModel.ProviderId, sessionModel.Agent));
        }

        host._replStore.DamageAll();
        host._wake.Writer.TryWrite(null);
    }

    private Result<ModelRef> ResolveSettingsModel(string trimmed)
    {
        Session sessionModel = host.SessionModel;
        if (ModelRef.TryParse(trimmed) is { IsSuccess: true, Value: var parsed }
            && IsRegisteredProvider(parsed.ProviderId.Value))
        {
            return Result.Success(parsed);
        }

        return ModelRef.Qualify(sessionModel.ProviderId, trimmed);
    }

    private bool IsRegisteredProvider(string providerId)
    {
        foreach (ProviderId registered in host.Catalog.GetRegisteredProviderIds())
        {
            if (string.Equals(registered.Value, providerId, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    internal ReplMascotCatalog LoadMascotCatalog()
    {
        return _mascotCatalog ??= host.Ports.Mascot.LoadCatalog();
    }

    /// <summary>Drops cached catalog and baked packs so the next resolve reads disk again.</summary>
    internal void InvalidateMascotCatalog()
    {
        _mascotCatalog = null;
        _bakedMascotPacks.Clear();
    }

    /// <summary>Re-reads <c>~/.harbor/mascots</c> and re-applies the active mascot in place.</summary>
    internal void ReloadMascotCatalog()
    {
        InvalidateMascotCatalog();
        ReplMascotCatalog catalog = LoadMascotCatalog();
        if (_window is not null)
        {
            _window.Editor.UpdateContext(BuildMascotSettingsContext(catalog));
        }

        // A live agent may rewrite config.json (for example to select
        // custom:<slug>) along with the pack file; reload the persisted
        // settings before applying so the new mascot appears without restart.
        _ = Controller.Reload();
        ApplyMascotSettings(Controller.Current);
        host._replStore.DamageAll();
        host._wake.Writer.TryWrite(null);
    }

    /// <summary>Drains a watcher-requested reload on the frame thread.</summary>
    internal void ReloadMascotCatalogIfRequested()
    {
        if (!_mascotReloadRequested)
        {
            return;
        }

        _mascotReloadRequested = false;
        ReloadMascotCatalog();
    }

    internal MascotPack ResolveMascotPack(string packId)
    {
        if (string.IsNullOrWhiteSpace(packId)
            || string.Equals(packId, MascotPack.BuiltInId, StringComparison.OrdinalIgnoreCase))
        {
            return MascotPack.BuiltIn;
        }

        if (_bakedMascotPacks.TryGetValue(packId, out var cached))
        {
            return cached;
        }

        Result<MascotPack> baked = host.Ports.Mascot.ResolvePack(packId);
        if (baked.IsFailure)
        {
            return MascotPack.BuiltIn;
        }

        _bakedMascotPacks[packId] = baked.Value;
        return baked.Value;
    }

    /// <summary>Resolves the requested candidate, supporting <c>custom:&lt;id&gt;</c> and legacy <c>mascotPack</c>.</summary>
    internal MascotPack ResolveActiveMascotPack(UiSettings current)
    {
        string candidate = UiSettings.NormalizeMascotCandidate(current.MascotCandidate);
        if (candidate.StartsWith("custom:", StringComparison.OrdinalIgnoreCase))
        {
            return ResolveMascotPack(candidate["custom:".Length..]);
        }

        return MascotPack.ForCandidateName(candidate);
    }

    internal void ApplyMascotSettings(UiSettings current)
    {
        string configured = UiSettings.NormalizeMascotCandidate(current.MascotCandidate);
        bool custom = configured.StartsWith("custom:", StringComparison.OrdinalIgnoreCase);
        MascotPack pack = custom ? ResolveActiveMascotPack(current) : MascotPack.ForCandidateName(configured);
        _activeMascotPack = pack;
        MascotQuips engine = Quips;
        engine.Update(current.Quips, current.QuipLocale, pack);
        MascotMode effectiveMode = current.Mascot == MascotMode.Auto
            ? MascotModeEnv.ResolveAuto()
            : current.Mascot;
        bool threeDMode = effectiveMode is MascotMode.Panel or MascotMode.Kitty;
        bool kittyMode = effectiveMode == MascotMode.Kitty;
        MascotPack panelPack = pack.IsBuiltIn
            ? threeDMode ? pack : MascotPack.BuiltIn
            : pack;
        _activePanelPack = panelPack;
        if (host.Screen.Mascot is { } mascot)
        {
            mascot.Pack = panelPack;
            mascot.Candidate = panelPack.ThreeDCandidate;
            mascot.Quips = engine;
            mascot.ShowQuipBubble = engine.IsEnabled;
            mascot.Images = host.ScreenSession.Images;
            mascot.KittyMode = kittyMode;
            mascot.ArtStyle = MascotArtStyles.Parse(current.MascotStyle);
        }

        host.Screen.Status.FooterPack = threeDMode && pack.IsBuiltIn ? panelPack : pack;
        host.Screen.Status.FooterMascotEnabled = host.Screen.Mascot is null
            || !threeDMode
            || !host.Screen.Mascot.IsThreeD
            || host.Screen.Mascot.Rect.Height <= 0;
        host.Screen.Timeline.Welcome.Pack = panelPack;
        host.Screen.Timeline.Welcome.Quips = engine;
        host.Screen.Timeline.Welcome.Images = host.ScreenSession.Images;
        host.Screen.Timeline.Welcome.KittyMode = kittyMode;
        host.Screen.Timeline.Welcome.ArtStyle = MascotArtStyles.Parse(current.MascotStyle);
        SyncWelcomeWidgets();
        host.Bridge.Quips = engine;
        if (host.WelcomeController.State.ModelLine.Length > 0)
        {
            host.EnableWelcomeSplash(host.WelcomeController.State.ModelLine);
        }
    }

    private void ArmMascotWatcher()
    {
        if (_mascotWatcher is not null)
            return;
        _mascotWatcher = host.Ports.Mascot.WatchDirectory(() =>
        {
            _mascotReloadRequested = true;
            host._wake.Writer.TryWrite(null);
        });
    }

    /// <summary>
    ///     Folds welcome settings into the app slice, resolves the launch scene
    ///     and persists it as <c>lastWelcomeScene</c> so the next launch avoids
    ///     an immediate repeat.
    /// </summary>
    internal void ResolveAndPersistWelcomeScene(UiSettings current, bool startup = false)
    {
        ArgumentNullException.ThrowIfNull(current);
        WelcomeController welcome = host.WelcomeController;
        welcome.ApplySettings(current, startup);
        using RandomNumberGenerator rng = RandomNumberGenerator.Create();
        string? wire = welcome.ResolveScene(current, rng);
        if (wire is not null)
        {
            _ = Controller.Update(current with { LastWelcomeScene = wire });
        }

        SyncWelcomeWidgets();
        host.Screen.Timeline.Stage.InvalidateSceneCache();
    }

    /// <summary>Projects welcome slice settings onto the legacy splash and stage widgets.</summary>
    internal void SyncWelcomeWidgets()
    {
        WelcomeUiState welcome = host.WelcomeController.State;
        WelcomeSplashPanel splash = host.Screen.Timeline.Welcome;
        splash.Enabled = welcome.SplashEnabled;
        splash.Banner = welcome.Banner;
        splash.ModelLine = welcome.ModelLine;
        splash.Backdrop = welcome.Backdrop;
        WelcomeStagePanel stage = host.Screen.Timeline.Stage;
        stage.SceneId = WelcomeSceneIds.ToSceneId(welcome.ResolvedScene);
        stage.Layers.CopyFrom(WelcomeLayerStack.ForEffects(
            welcome.Effects,
            Harbor.Tui.CellForge.MotionPreference.ReducedMotion));
    }

    /// <summary>Applies persisted settings once before the first frame paints.</summary>
    internal void ApplyStartupSettings()
    {
        UiSettings current = Current;
        host._composer.SetVimEnabled(current.VimEnabled);
        ApplyHintsSetting(current.Hints);
        UpdateSidebarTokenMode(current.TokenMode);
        host.Shell.ApplySettings(current, startup: true);
        ResolveAndPersistWelcomeScene(current, startup: true);
        ApplyMascotSettings(current);
        ArmMascotWatcher();
        if (!string.Equals(current.Theme, "system", StringComparison.OrdinalIgnoreCase))
        {
            TerminalColorPalette.Apply(HarborTheme.ByName(current.Theme));
            _themePaletteApplied = true;
        }
    }

    private void ApplyHintsSetting(bool showHints)
    {
        host._palette.ShowHints = showHints;
        host.Overlays.SetShowHints(showHints);
    }

    private void ApplySettingsChanged(object? sender, UiSettingsChangedEventArgs e)
    {
        UiSettings next = e.Current;
        ApplyHintsSetting(next.Hints);
        if (!next.VimEnabled && host._composer.VimEnabled)
        {
            host._composer.SetVimEnabled(false);
            host._composer.ResetVim();
        }
        else
        {
            host._composer.SetVimEnabled(next.VimEnabled);
        }

        UpdateSidebarTokenMode(next.TokenMode);
        bool sceneAffecting = !string.Equals(e.Previous.WelcomeScene, next.WelcomeScene, StringComparison.OrdinalIgnoreCase)
            || e.Previous.Mascot != next.Mascot
            || !string.Equals(e.Previous.MascotCandidate, next.MascotCandidate, StringComparison.OrdinalIgnoreCase);
        if (sceneAffecting)
        {
            ResolveAndPersistWelcomeScene(next);
        }
        else
        {
            host.WelcomeController.ApplySettings(next, startup: false);
            SyncWelcomeWidgets();
            host.Screen.Timeline.Stage.InvalidateSceneCache();
        }

        ApplyMascotSettings(next);
        host.Shell.ApplySettings(next, startup: false);
        host.Panels.SyncPanelsSettings(e.Previous, next);

        host._replStore.DamageAll();
        host._frameDirtySeq++;
        host._wake.Writer.TryWrite(null);
    }

    private void UpdateSidebarTokenMode(TokenDetailMode mode)
    {
        if (host.Screen.Sidebar is { } sidebar && sidebar.State.TokenDetail != mode)
        {
            sidebar.State = sidebar.State with { TokenDetail = mode };
        }
    }

    internal void OpenSettings()
    {
        host._palette.Controller.Hide();
        if (host.Overlays.SessionPicker.Visible)
        {
            host.Overlays.SessionPicker.Hide();
        }

        host.Overlays.CloseProviderAuthIfVisible();
        Window.Open();
        RequestSettingsModelChoices();
        host._replStore.DamageAll();
        host._wake.Writer.TryWrite(null);
    }

    internal void ToggleSettings()
    {
        if (Window.Visible)
        {
            Window.Close();
        }
        else
        {
            OpenSettings();
            return;
        }

        host._replStore.DamageAll();
        host._wake.Writer.TryWrite(null);
    }

    internal void CycleTheme()
    {
        bool applied = Controller.CycleTheme(out string next);
        host.Bridge.AppendSystemLine(applied
            ? $"theme: {next}"
            : $"! theme: {Controller.LastError}");
        host._replStore.DamageAll();
        host._wake.Writer.TryWrite(null);
    }

    /// <summary>Disposes the mascot directory watcher owned by the settings flow.</summary>
    public void Dispose() => _mascotWatcher?.Dispose();
}
