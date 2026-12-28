using CSharpFunctionalExtensions;
using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Filesystem;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Permissions;
using Harbor.Abstractions.Providers;
using Harbor.Abstractions.Sessions;
using Harbor.Abstractions.Tools;
using Harbor.Application.Attachments;
using Harbor.Application.Configuration;
using Harbor.Application.Diagnostics;
using Harbor.Application.Models;
using Harbor.Application.Observability;
using Harbor.Application.Skills;
using Harbor.App.Cli.Commands;
using Harbor.App.Cli.Configuration;
using Harbor.App.Cli.Hosting;
using Harbor.App.Cli.Update;
using Harbor.DesignSystem;
using Harbor.Hosting;
using Harbor.Hosting.Configuration;
using Harbor.Hosting.Rendering;
using Harbor.Hosting.Themes;
using Harbor.Ipc;
using Harbor.Ipc.Operations;
using Harbor.Registries.Agents;
using Harbor.Registries.Providers;
using Harbor.Tui.CellForge.Host;
using Harbor.Ui.App.Auth;
using Harbor.Ui.App.Client;
using AppTurnChangeReport = Harbor.Ui.App.Client.TurnChangeReport;
using AppTurnChangeFile = Harbor.Ui.App.Client.TurnChangeFile;
using Harbor.Ui.App.Commands;
using Harbor.Ui.App.Composer;
using Harbor.Ui.App.Panels;
using Harbor.Ui.App.Projection;
using Harbor.Ui.App.Settings;
using Harbor.Ui.App.State;
using Microsoft.Extensions.Logging;

namespace Harbor.App.Cli.Repl;

internal sealed class CliTuiBackends : IReplTuiBackendsPort
{
    public IReadOnlyList<string> AvailableIds()
    {
        IReadOnlyDictionary<string, ITuiRendererFactory> registry = TuiBackendRegistry.Build();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ids = new List<string>();
        foreach (ITuiRendererFactory factory in registry.Values)
        {
            if (seen.Add(factory.BackendId))
            {
                ids.Add(factory.BackendId);
            }
        }

        ids.Sort(StringComparer.Ordinal);
        return ids;
    }

    public string ResolveCanonicalId(string rawId)
    {
        IReadOnlyDictionary<string, ITuiRendererFactory> registry = TuiBackendRegistry.Build();
        string trimmed = rawId.Trim();
        return registry.ContainsKey(trimmed) ? registry[trimmed].BackendId : trimmed;
    }
}

internal sealed class CliTurnChangeSource(TurnChangeOracle? oracle) : IReplTurnChangeSource
{
    public IReadOnlyList<AppTurnChangeReport> Reports
    {
        get
        {
            if (oracle is null)
            {
                return [];
            }

            var reports = new List<AppTurnChangeReport>();
            foreach (Harbor.Application.Observability.TurnChangeReport report in oracle.Reports)
            {
                var files = new List<AppTurnChangeFile>();
                foreach (WorkspaceChange file in report.Files)
                {
                    files.Add(new AppTurnChangeFile(file.Path, MapKind(file.Kind)));
                }

                var unobserved = new List<string>();
                foreach (string tool in report.UnobservedTools)
                {
                    unobserved.Add(tool);
                }

                reports.Add(new AppTurnChangeReport(report.Sequence, files, unobserved));
            }

            return reports;
        }
    }

    private static TurnChangeKind MapKind(WorkspaceChangeKind kind) => kind switch
    {
        WorkspaceChangeKind.Created => TurnChangeKind.Created,
        WorkspaceChangeKind.Modified => TurnChangeKind.Modified,
        WorkspaceChangeKind.Deleted => TurnChangeKind.Deleted,
        WorkspaceChangeKind.Unchanged => TurnChangeKind.Unchanged,
        _ => TurnChangeKind.Unverified,
    };
}


internal sealed class CliReplHostPortsFactory(
    HarborClientHost clientHost,
    IConfigStore configStore,
    AuthStore authStore,
    IProviderRegistry providers,
    IAgentRegistry agents,
    ILogger logger,
    IProviderHealthCheck? healthCheck,
    IRendererPipeline? rendererPipeline,
    Harbor.Hosting.PluginReloadService? pluginReload,
    DiagnosticsAggregator? diagnostics,
    TurnChangeOracle? turnChanges,
    IPanelRegistry? panelRegistry,
    IPanelDataGateway? panelData,
    IPanelSessionGateway? panelSessions,
    IHarborSessionClient? sessionClient,
    Harbor.Ui.Framework.Diagnostics.IDiagnosticsPanel? diagnosticsPanel,
    UpdateService? updateService,
    bool isAttach,
    IPermissionService? permissions = null,
    Func<IReadOnlyList<SkillFreshnessEntry>>? skillRefresh = null,
    Func<IReadOnlyList<string>, Task<SkillUpdateReport>>? skillUpdate = null,
    Func<bool>? agentRunningProbe = null,
    Action<Session, AgentDefinition>? legacyAgentBind = null)
{
    public ReplHostPorts Create()
    {
        var promptHistoryStore = new BuiltinPromptHistoryStore();
        return new ReplHostPorts(
            Logger: logger,
            ClientHost: clientHost,
            Config: new ConfigPort(configStore),
            Catalog: new CatalogPort(clientHost.Client, providers, agents),
            Images: new ImagePort(providers, logger),
            SessionTitles: new SessionTitlePort(clientHost, providers),
            SetupChecklist: new SetupChecklistPort(new SetupChecklistDetector(configStore, authStore, healthCheck)),
            Update: new UpdatePort(updateService ?? UpdateService.Inert),
            Plugins: new PluginsPort(pluginReload),
            Renderer: rendererPipeline is null ? null : new RendererPort(rendererPipeline),
            TuiBackends: new CliTuiBackends(),
            Theme: new ThemePort(),
            Mascot: new MascotPort(),
            Files: new FileIoPort(),
            Processes: new ProcessPort(),
            StartupProbe: new StartupProbePort(),
            TurnChanges: new CliTurnChangeSource(turnChanges),
            DiagnosticsSource: diagnostics is null ? null : new DiagnosticsSource(diagnostics),
            PromptHistory: promptHistoryStore,
            UrlLauncher: new SystemUrlLauncher(),
            PanelRegistry: panelRegistry,
            PanelData: panelData,
            PanelSessions: panelSessions,
            SessionClient: sessionClient,
            DiagnosticsPanel: diagnosticsPanel,
            IsAttach: isAttach,
            StarNagCardFactory: StarNagFileStore.CreateCard,
            Skills: skillRefresh is null && skillUpdate is null
                ? null
                : new SkillsPort(skillRefresh, skillUpdate),
            Permissions: permissions is null
                ? null
                : new PermissionsPort(permissions, agents, configStore),
            AgentRunningProbe: agentRunningProbe,
            LegacyAgentBind: legacyAgentBind);
    }

    private sealed class ConfigPort(IConfigStore store) : IReplConfigPort
    {
        public string DefaultPath => JsonConfigStore.GetDefaultPath();

        public ReplConfigView Default
        {
            get
            {
                HarborConfig c = HarborConfig.Default;
                return new ReplConfigView(c.Provider, c.Model, c.Agent, c.Tui, c.Storage, c.MaxSteps, c.CostLimit, c.Onboarded);
            }
        }

        public IClientPreferencesStore Preferences { get; } = new ConfigSettingsStore(store);

        public async Task<Result<ReplConfigView>> LoadAsync(CancellationToken ct = default)
        {
            Result<HarborConfig> loaded = await store.LoadAsync(ct).ConfigureAwait(false);
            return loaded.Map(c => new ReplConfigView(
                c.Provider, c.Model, c.Agent, c.Tui, c.Storage, c.MaxSteps, c.CostLimit, c.Onboarded));
        }

        public Task<Result> SetAsync(string keyId, string value, CancellationToken ct = default)
        {
            Result<Action<HarborConfig>> decision = ConfigValueSetter.Decide(keyId, value);
            if (!decision.IsSuccess)
            {
                return Task.FromResult(decision.ConvertFailure());
            }

            Action<HarborConfig> apply = decision.Value;
            return store.UpdateAsync(c =>
            {
                apply(c);
                return c;
            }, ct);
        }

        public Task<Result> SetModelAsync(string providerId, string canonicalModel, CancellationToken ct = default) =>
            store.UpdateAsync(c =>
            {
                c.Provider = providerId;
                c.Model = canonicalModel;
                return c;
            }, ct);

        public Task<Result> SetAgentAsync(string agent, CancellationToken ct = default) =>
            store.UpdateAsync(c =>
            {
                c.Agent = agent;
                return c;
            }, ct);

        public Task<Result> SetTuiAsync(string backendId, CancellationToken ct = default) =>
            store.UpdateAsync(c =>
            {
                c.Tui = backendId;
                c.TuiExplicit = true;
                return c;
            }, ct);

        public Task<Result> SetStorageAsync(string storage, CancellationToken ct = default) =>
            store.UpdateAsync(c =>
            {
                c.Storage = storage;
                return c;
            }, ct);

    }

    private sealed class CatalogPort(
        IHarborCatalogClient client,
        IProviderRegistry providers,
        IAgentRegistry agents) : IReplCatalogPort
    {
        public IReadOnlyList<ReplProviderPreset> Presets { get; } = BuildPresets();

        public IHarborCatalogClient Client { get; } = client;

        private static IReadOnlyList<ReplProviderPreset> BuildPresets()
        {
            IReadOnlyList<ProviderPresets.Preset> all = ProviderPresets.All;
            var presets = new List<ReplProviderPreset>(all.Count);
            for (int i = 0; i < all.Count; i++)
            {
                ProviderPresets.Preset preset = all[i];
                presets.Add(new ReplProviderPreset(
                    preset.Id, preset.DisplayName, preset.Description, preset.DefaultModel,
                    preset.RequiresApiKey, preset.KeyPageUrl, preset.SetupHint ?? string.Empty));
            }

            return presets;
        }

        public IReadOnlyList<ProviderId> GetRegisteredProviderIds() => providers.GetRegisteredProviderIds();

        public IReadOnlyList<AgentDefinition> GetAllAgents() => agents.GetAllAgents();

        public Result<AgentDefinition> GetAgent(AgentName name) => agents.GetAgent(name);

        public Task<Result<IReadOnlyList<ModelInfo>>> GetAllModelsAsync(CancellationToken ct = default) =>
            providers.GetAllModelsAsync(ct);

        public Task<Result<IReadOnlyList<ModelInfo>>> GetModelsCachedAsync(ProviderId providerId, CancellationToken ct = default) =>
            providers.GetModelsCachedAsync(providerId, ct);
        public ReplModelDisplayRow ProjectModel(ModelInfo model, bool isLocalProvider)
        {
            ModelCatalogDisplayRow row = ModelCatalogDisplay.Project(model, isLocalProvider);
            return new ReplModelDisplayRow(
                row.ModelId, row.ProviderId, row.DisplayName, row.ContextWindow,
                row.PriceText, row.IsFree, row.IsLocalProvider);
        }
    }

    private sealed class ImagePort(IProviderRegistry providers, ILogger logger) : IReplImagePort
    {
        private readonly ImageAttachmentReader _reader = new(providers, logger);

        public Task<Result<ImageAttachment>> ReadAsync(
            string path, string providerId, string model, CancellationToken ct = default) =>
            _reader.ReadAsync(path, providerId, model, ct);
    }

    private sealed class SessionTitlePort(HarborClientHost clientHost, IProviderRegistry providers) : IReplSessionTitlePort
    {
        public async Task<Result<string>> RegenerateAsync(string sessionId, CancellationToken ct = default)
        {
            Result<Session> session = await clientHost.Sessions.GetAsync(sessionId, ct).ConfigureAwait(false);
            if (!session.IsSuccess)
            {
                return session.ConvertFailure<string>();
            }

            Result<IReadOnlyList<AgentMessage>> messages = await clientHost.Sessions
                .GetMessagesAsync(sessionId, ct).ConfigureAwait(false);
            if (!messages.IsSuccess)
            {
                return messages.ConvertFailure<string>();
            }

            string? firstPrompt = null;
            foreach (AgentMessage message in messages.Value)
            {
                if (message is UserMessage user && !string.IsNullOrWhiteSpace(user.Content))
                {
                    firstPrompt = user.Content;
                    break;
                }
            }

            if (firstPrompt is null)
            {
                return Result.Failure<string>("No user prompt to name the session from.");
            }

            Result<string> generated = await GenerateForAsync(session.Value, [firstPrompt], ct).ConfigureAwait(false);
            if (!generated.IsSuccess)
            {
                return generated;
            }

            string? title = Sanitize(generated.Value);
            if (title is null)
            {
                return Result.Failure<string>("The naming model returned no usable title.");
            }

            Result saved = await clientHost.Sessions
                .UpdateAsync(session.Value with { Title = title }, ct).ConfigureAwait(false);
            return saved.IsSuccess ? Result.Success(title) : saved.ConvertFailure<string>();
        }

        public Task<Result<string>> GenerateAsync(
            Session session, IReadOnlyList<string> userMessages, CancellationToken ct = default) =>
            GenerateForAsync(session, userMessages, ct);

        private async Task<Result<string>> GenerateForAsync(
            Session session, IReadOnlyList<string> userMessages, CancellationToken ct)
        {
            Result<ILlmClient> client = providers.GetClient(ProviderId.Create(session.ProviderId));
            if (!client.IsSuccess)
            {
                return client.ConvertFailure<string>();
            }

            string prompt = SessionTitleService.BuildNamingPrompt(userMessages);
            var request = new LlmRequest(
                Model: session.Model,
                Messages: [LlmUserMessage.Text(prompt)],
                SystemPrompt: "You name chat sessions. Reply with a 2-5 word title only.",
                Tools: []);
            var sb = new System.Text.StringBuilder();
            await foreach (var evt in client.Value.StreamAsync(request, ct).ConfigureAwait(false))
            {
                if (evt is TextDeltaEvent td)
                {
                    sb.Append(td.Delta);
                }
            }

            return Result.Success(sb.ToString());
        }

        private static string? Sanitize(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return null;
            }

            string title = raw.Split('\n')[0].Trim().Trim('"', '\'', '«', '»', '.', '!', ':');
            if (title.Length == 0 || (title.Length == 24 && title.StartsWith("Session 2", StringComparison.Ordinal)))
            {
                return null;
            }

            return title.Length > 48 ? title[..47] + "…" : title;
        }
    }

    private sealed class SetupChecklistPort(SetupChecklistDetector detector) : IReplSetupChecklistPort
    {
        public async Task<ReplSetupSignals> DetectAsync(CancellationToken ct = default)
        {
            SetupChecklistSignals s = await detector.DetectAsync(ct).ConfigureAwait(false);
            return new ReplSetupSignals(s.ConfigFileExists, s.ProviderKeyStored, s.WorkspaceResolved);
        }

        public Task<bool> HasCompletedSetupAsync(CancellationToken ct = default) =>
            detector.HasCompletedSetupAsync(ct);

        public Task<bool> CheckProviderHealthAsync(string? providerId, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(providerId))
            {
                return detector.CheckProviderHealthAsync(ct);
            }

            Result<ProviderId> pid = ProviderId.TryCreate(providerId);
            return pid.IsSuccess
                ? detector.CheckProviderHealthAsync(ct, pid.Value)
                : detector.CheckProviderHealthAsync(ct);
        }
    }

    private sealed class UpdatePort(UpdateService update) : IReplUpdatePort
    {
        public ReplUpdateSnapshot Snapshot
        {
            get
            {
                UpdateSnapshot s = update.Snapshot;
                return new ReplUpdateSnapshot(
                    MapPhase(s.Phase),
                    s.CurrentVersion,
                    s.LatestVersion,
                    s.HasAvailableUpdate,
                    s.Error,
                    s.Note,
                    s.ApplyBlockedReason,
                    s.LastCheckAt,
                    s.Revision,
                    s.IndicatorVersion,
                    update.Options.Inert);
            }
        }

        public ReplUpdateInfo Info => new(
            AppInfo.Name,
            AppInfo.Version,
            AppInfo.Author,
            AppInfo.License,
            AppInfo.RepositoryUrl,
            AppInfo.ReleasesUrl,
            AppInfo.InstallSource,
            update.Options.InstallDir,
            update.Options.Rid);

        public bool IsInert => update.Options.Inert;

        public event EventHandler? Changed
        {
            add => update.Changed += value;
            remove => update.Changed -= value;
        }

        public void StartAutomaticCheck() => update.StartAutomaticCheck();

        public Task CheckNowAsync(CancellationToken ct = default) => update.CheckNowAsync(ct);

        public Task<bool> ApplyAvailableAsync(CancellationToken ct = default) => update.ApplyAvailableAsync(ct);

        private static ReplUpdatePhase MapPhase(UpdatePhase phase) => phase switch
        {
            UpdatePhase.Idle => ReplUpdatePhase.Idle,
            UpdatePhase.Checking => ReplUpdatePhase.Checking,
            UpdatePhase.UpToDate => ReplUpdatePhase.UpToDate,
            UpdatePhase.Available => ReplUpdatePhase.Available,
            UpdatePhase.Applying => ReplUpdatePhase.Applying,
            UpdatePhase.Installed => ReplUpdatePhase.Installed,
            UpdatePhase.Failed => ReplUpdatePhase.Failed,
            UpdatePhase.Disabled => ReplUpdatePhase.Disabled,
            _ => ReplUpdatePhase.Idle,
        };
    }

    private sealed class PluginsPort(Harbor.Hosting.PluginReloadService? reload) : IReplPluginsPort
    {
        public bool IsAvailable => reload is not null;

        public async Task<ReplPluginReloadSummary> ReloadAsync(CancellationToken ct = default)
        {
            if (reload is null)
            {
                return new ReplPluginReloadSummary([]);
            }

            Harbor.Hosting.PluginReloadSummary summary = await reload.ReloadAsync(ct).ConfigureAwait(false);
            return new ReplPluginReloadSummary(summary.Notes);
        }

        public IReadOnlyList<ReplPluginInfo> ListInstalled()
        {
            if (reload is null)
            {
                return [];
            }

            IReadOnlyList<Harbor.Hosting.InstalledPlugin> installed = reload.ListInstalled();
            var result = new List<ReplPluginInfo>(installed.Count);
            for (int i = 0; i < installed.Count; i++)
            {
                Harbor.Hosting.InstalledPlugin p = installed[i];
                result.Add(new ReplPluginInfo(p.Name, p.Version, p.Scope, p.FullPath, p.Enabled));
            }

            return result;
        }

        public Result Move(string source, string target)
        {
            try
            {
                File.Move(source, target);
                return Result.Success();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return Result.Failure(ex.Message);
            }
        }
    }

    private sealed class RendererPort(IRendererPipeline pipeline) : IReplRendererPort
    {
        public Maybe<string> TryGetBackendId() => pipeline.TryGetBackendId();

        public IReadOnlyCollection<string> AvailableBackends => pipeline.AvailableBackends;

        public Task<bool> SwapRendererAsync(string backendId, CancellationToken ct = default) =>
            pipeline.SwapRendererAsync(backendId, ct);
    }

    private sealed class ThemePort : IReplThemePort
    {
        public IThemeStore CreateStore() => new ThemeStore();

        public string ThemesDirectory => new ThemeStore().ThemesDirectory;

        public bool FileExists(string path) => File.Exists(path);

        public bool DirectoryExists(string path) => Directory.Exists(path);

        public IReplThemeDirectoryWatcher WatchDirectory(
            string? directory,
            IThemeStore store,
            Action<HarborTheme> onApplied,
            Action<string> onError) =>
            new ThemeDirectoryWatcherAdapter(new ThemeDirectoryWatcher(directory, store, onApplied, onError));

        private sealed class ThemeDirectoryWatcherAdapter(ThemeDirectoryWatcher inner) : IReplThemeDirectoryWatcher
        {
            public HarborTheme? LastApplied => inner.LastApplied;

            public void Poll() => inner.Poll();

            public void Dispose() => inner.Dispose();
        }
    }

    private sealed class MascotPort : IReplMascotPort
    {
        public ReplMascotCatalog LoadCatalog()
        {
            Result<MascotPackCatalog> loaded = MascotPackLoader.LoadDirectory();
            if (!loaded.IsSuccess)
            {
                return new ReplMascotCatalog([], []);
            }

            var packIds = new List<string>(loaded.Value.Packs.Count);
            var locales = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (MascotPackConfig pack in loaded.Value.Packs)
            {
                packIds.Add(pack.Id);
                foreach (string locale in pack.Quips.Keys)
                {
                    locales.Add(locale);
                }
            }

            return new ReplMascotCatalog(packIds, [.. locales]);
        }

        public Result<Harbor.Tui.CellForge.Mascot.MascotPack> ResolvePack(string packId)
        {
            Result<MascotPackCatalog> loaded = MascotPackLoader.LoadDirectory();
            if (!loaded.IsSuccess)
            {
                return loaded.ConvertFailure<Harbor.Tui.CellForge.Mascot.MascotPack>();
            }

            foreach (MascotPackConfig pack in loaded.Value.Packs)
            {
                if (string.Equals(pack.Id, packId, StringComparison.OrdinalIgnoreCase))
                {
                    return MascotPackAdapter.Bake(pack);
                }
            }

            return Result.Failure<Harbor.Tui.CellForge.Mascot.MascotPack>($"mascot pack '{packId}' not found");
        }

        public string DefaultDirectory => MascotPackLoader.DefaultDirectory;

        public string ConfigFilePath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".harbor", "config.json");

        public IDisposable WatchDirectory(Action onChanged) =>
            new MascotDirectoryWatcher(DefaultDirectory, onChanged, ConfigFilePath);
    }

    private sealed class FileIoPort : IReplFileIoPort
    {
        public bool FileExists(string path) => File.Exists(path);

        public bool DirectoryExists(string path) => Directory.Exists(path);

        public Task<byte[]> ReadAllBytesAsync(string path, CancellationToken ct = default) =>
            File.ReadAllBytesAsync(path, ct);

        public Task WriteAllBytesAsync(string path, byte[] bytes, CancellationToken ct = default) =>
            File.WriteAllBytesAsync(path, bytes, ct);

        public IReadOnlyList<string>? ReadLines(string path, int maxLines)
        {
            try
            {
                var lines = new List<string>(Math.Min(maxLines, 16));
                foreach (string line in File.ReadLines(path))
                {
                    lines.Add(line);
                    if (lines.Count >= maxLines)
                    {
                        break;
                    }
                }

                return lines;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                return null;
            }
        }

        public Task<Result<string>> RunRgFilesAsync(string directory, CancellationToken ct = default) =>
            GhProcessRunner.RunAsync(
                "rg",
                ["--files", "--hidden", "--glob", "!.git/**", directory],
                TimeSpan.FromSeconds(20),
                ct,
                allowEmptyStdout: true);

        public Task<Result<string>> RunShellCommandAsync(
            string program, IReadOnlyList<string> arguments, CancellationToken ct = default) =>
            GhProcessRunner.RunAsync(
                program,
                [.. arguments],
                TimeSpan.FromSeconds(60),
                ct,
                allowEmptyStdout: true);

        public Result Move(string source, string target)
        {
            try
            {
                File.Move(source, target);
                return Result.Success();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return Result.Failure(ex.Message);
            }
        }

        public string CurrentDirectory => Environment.CurrentDirectory;

        public string NextUniqueAnnotatedPath(string sourcePath, string sourceName) =>
            ReplAnnotateController.UniqueAnnotatedPath(sourcePath, sourceName, Directory.Exists, File.Exists);

        public async Task<Result<string>> RestoreRewindFilesAsync(
            string directory, string sessionId, CancellationToken ct = default)
        {
            string journal = Path.Combine(directory, ".rewind", sessionId, "journal.jsonl");
            if (!File.Exists(journal))
            {
                return Result.Success(string.Empty);
            }

            var output = new StringWriter();
            var error = new StringWriter();
            int exit = await SessionFileRewindRunner
                .RunAsync(output, error, directory, sessionId, null, ct)
                .ConfigureAwait(false);
            string restored = output.ToString().Trim();
            string problem = error.ToString().Trim();
            if (exit == 0 && restored.Length > 0
                && !restored.StartsWith("No recorded files", StringComparison.Ordinal))
            {
                return Result.Success(restored);
            }

            return problem.Length > 0 ? Result.Failure<string>(problem) : Result.Success(string.Empty);
        }
    }

    private sealed class ProcessPort : IReplProcessPort
    {
        public int? LaunchEditor(string commandLine)
        {
            (string file, string arguments) = ExternalEditorScope.SplitCommand(commandLine);
            var startInfo = new System.Diagnostics.ProcessStartInfo(file)
            {
                Arguments = arguments,
                UseShellExecute = false,
                RedirectStandardInput = false,
                RedirectStandardOutput = false,
                RedirectStandardError = false,
            };
            try
            {
                using System.Diagnostics.Process? child = System.Diagnostics.Process.Start(startInfo);
                if (child is null)
                {
                    return null;
                }

                child.WaitForExit();
                return child.ExitCode;
            }
            catch (Exception)
            {
                return null;
            }
        }
    }

    private sealed class StartupProbePort : IReplStartupProbePort
    {
        public void MarkFirstFrame() => StartupProbe.MarkFirstFrame();

        public void Checkpoint(string name) => StartupProbe.Checkpoint(name);

        public void ReportOnce(ILogger logger) => StartupProbe.ReportOnce(logger);

        public void NotifyFrameRendered() => StartupProbe.NotifyFrameRendered();
    }

    private sealed class DiagnosticsSource : IReplDiagnosticsSource
    {
        private readonly DiagnosticsAggregator _aggregator;

        public DiagnosticsSource(DiagnosticsAggregator aggregator)
        {
            _aggregator = aggregator;
            _aggregator.Changed += OnChanged;
        }

        public IReadOnlyList<DiagnosticIssue> Snapshot => _aggregator.Snapshot;

        public event EventHandler<Harbor.Tui.CellForge.Host.ReplDiagnosticsSnapshotEventArgs>? Changed;

        private void OnChanged(object? sender, DiagnosticsSnapshotEventArgs args) =>
            Changed?.Invoke(this, new Harbor.Tui.CellForge.Host.ReplDiagnosticsSnapshotEventArgs(args.Snapshot));
    }

    private sealed class SkillsPort(
        Func<IReadOnlyList<SkillFreshnessEntry>>? refresh,
        Func<IReadOnlyList<string>, Task<SkillUpdateReport>>? update) : IReplSkillsPort
    {
        public IReadOnlyList<ReplSkillFreshnessEntry>? Refresh()
        {
            if (refresh is null)
            {
                return null;
            }

            IReadOnlyList<SkillFreshnessEntry> entries = refresh();
            var result = new List<ReplSkillFreshnessEntry>(entries.Count);
            for (int i = 0; i < entries.Count; i++)
            {
                result.Add(new ReplSkillFreshnessEntry(entries[i].Name, entries[i].IsStale));
            }

            return result;
        }

        public async Task<ReplSkillUpdateResult?> UpdateAsync(
            IReadOnlyList<string> names, CancellationToken ct = default)
        {
            if (update is null)
            {
                return null;
            }

            SkillUpdateReport report = await update(names).ConfigureAwait(false);
            ReplSkillUpdateOutcome outcome = report.Outcome switch
            {
                SkillUpdateOutcome.Updated => ReplSkillUpdateOutcome.Updated,
                SkillUpdateOutcome.Failed => ReplSkillUpdateOutcome.Failed,
                _ => ReplSkillUpdateOutcome.NoOp,
            };
            return new ReplSkillUpdateResult(outcome, report.Message);
        }
    }

    private sealed class PermissionsPort(
        IPermissionService permissions,
        IAgentRegistry agents,
        IConfigStore configStore) : IReplPermissionsPort
    {
        public Task<Result> ExecuteAsync(
            string? activeAgentName,
            Session session,
            IReadOnlyList<string> args,
            Action<string> writer,
            CancellationToken ct = default)
        {
            string agentName = activeAgentName ?? session.Agent;
            return new PermissionsCommand(permissions, agents, configStore, writer, agentName)
                .ExecuteForAgentAsync(agentName, args, ct);
        }
    }

    private sealed class BuiltinPromptHistoryStore : IPromptHistoryStore
    {
        private readonly Harbor.Tools.Builtin.SessionPromptHistory _store = new();

        public void Record(string sessionId, string? text) =>
            _store.Record(SessionId.Create(sessionId), text);

        public int Count(string sessionId) => _store.Count(SessionId.Create(sessionId));

        public string? At(string sessionId, int indexFromNewest) =>
            _store.At(SessionId.Create(sessionId), indexFromNewest);
    }
}
