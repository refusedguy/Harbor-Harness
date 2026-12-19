using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Plugins;
using Harbor.Abstractions.Providers;
using Harbor.Abstractions.Sessions;
using Harbor.Abstractions.Tools;
using Harbor.Plugins.Abstractions;
using Harbor.Plugins.Instantiation;
using Harbor.Terminal.Abstractions;
using Microsoft.Extensions.Logging;
using System.Text.Json;
namespace Harbor.Plugins.Registration;
/// <summary>
///     Default <see cref="IPluginRegistrar" />. Builds a <see cref="PluginContext" />,
///     calls <see cref="IPlugin.Initialize" />, then dispatches each <c>Register*</c>
///     method based on which sub-interfaces the plugin implements. Tool / provider / agent /
///     panel registration failures are routed through the host's <see cref="IPluginLoadHost" />
///     <c>Register*</c> methods (which return <see cref="Result" />). <b>#1758:</b> a
///     REFUSED registration FAILS the plugin's registration. It used to be logged and swallowed.
///     <b>#1721:</b> a plugin that declares a <see cref="IPlugin.RequiredHarborVersion" />
///     newer than the running Harbor is refused BEFORE it is initialized, so it contributes
///     nothing to the host.
///     <b>#1739:</b> a plugin that ships a manifest is checked against it — the name, the
///     version and the extension axes it declares must be the ones the plugin reports and
///     implements, or the plugin is refused with the reason.
///     <b>#1737:</b> a successful registration hands back the live
///     <see cref="IPluginRun" /> it created, and a FAILED one leaves nothing behind —
///     whatever landed before the refusal is taken back.
/// </summary>
/// <remarks>
///     <para>
///         The registrar takes a <c>pluginRoot</c> (e.g. <c>~/.harbor/plugins</c>) at
///         construction so it can derive
///         <see cref="PluginContext.DataDirectory" /> = <c>{pluginRoot}/data/{plugin.Name}</c>.
///     </para>
/// </remarks>
public sealed class PluginRegistrar : IPluginRegistrar
{
    private readonly ILogger<PluginRegistrar> _logger;
    private readonly string _pluginRoot;
    private readonly ILoggerFactory _loggerFactory;
    private readonly IPluginAuditLog? _audit;
    private readonly Version _harborVersion;
    private readonly IPluginConfigSource? _config;
    private readonly PluginCompatibilityGate _compatibilityGate;

    /// <summary>
    ///     Construct a new registrar.
    /// </summary>
    /// <param name="pluginRoot">
    ///     Host plugin root directory. Used to derive per-plugin data directories.
    /// </param>
    /// <param name="logger">Logger for diagnostics.</param>
    /// <param name="loggerFactory">Logger factory for tool/provider construction.</param>
    /// <param name="audit">Optional capability-audit sink for the tool sandbox.</param>
    /// <param name="harborVersion">
    ///     The Harbor version plugins are checked against (#1721). Defaults to
    ///     <see cref="PluginLifecycle.CurrentHarborVersion" />, the same version the
    ///     plugin is handed in <see cref="PluginContext.HarborVersion" />.
    /// </param>
    /// <param name="config">
    ///     Where the plugin's own configuration section is read from (#1734).
    ///     Null, the default, means the host publishes no sections, and every
    ///     plugin starts with the settings its own schema declares.
    /// </param>
    public PluginRegistrar(
        string pluginRoot,
        ILogger<PluginRegistrar> logger,
        ILoggerFactory loggerFactory,
        IPluginAuditLog? audit = null,
        Version? harborVersion = null,
        IPluginConfigSource? config = null)
    {
        _pluginRoot = pluginRoot ?? throw new ArgumentNullException(nameof(pluginRoot));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _loggerFactory = loggerFactory;
        _audit = audit;
        _harborVersion = harborVersion ?? PluginLifecycle.CurrentHarborVersion;
        _config = config;
        _compatibilityGate = new PluginCompatibilityGate(_logger, _harborVersion);
    }

    /// <inheritdoc />
    public Result<IPluginRun> Register(
        LoadedPlugin plugin,
        IPluginLoadHost host,
        PluginRunMode mode = PluginRunMode.Run)
    {
        if (plugin is null)
            throw new ArgumentNullException(nameof(plugin));
        if (host is null)
            throw new ArgumentNullException(nameof(host));

        // #2614: the version floor and the manifest claims are one decision,
        // owned by PluginCompatibilityGate. This is still the seam both load
        // routes pass through, and the verdict is reached before Initialize.
        var markers = PluginAxisMarkers.Of(plugin.Instance);
        Result compatibility = _compatibilityGate.Check(plugin, markers);
        if (compatibility.IsFailure)
            return compatibility.ConvertFailure<IPluginRun>();

        // #1734: the plugin's own configuration section, checked against the
        // schema the plugin declared. The check happens HERE, before the
        // plugin is initialized: a plugin whose settings the configuration
        // does not satisfy must not run at all, because a plugin that starts
        // with settings it could not read is a plugin that fails later, in a
        // place that has nothing to do with the mistake.
        var config = ResolveConfig(plugin);
        if (config.IsFailure)
        {
            _logger.LogWarning(
                "Plugin {DisplayName} has a configuration the host cannot accept: {Reason}",
                plugin.DisplayName,
                config.Error);
            return config.ConvertFailure<IPluginRun>();
        }

        var context = PluginLifecycle.BuildContext(
            host,
            plugin.Instance,
            _pluginRoot,
            plugin.SourcePath,
            config.Value);

        var initResult = PluginLifecycle.Initialize(plugin.Instance, context);
        if (initResult.IsFailure)
            return initResult.ConvertFailure<IPluginRun>();

        var recorder = new RecordingPluginLoadHost(host);
        // Result.Try (CSharpFunctionalExtensions 3.7.0) wraps a throwing call in a
        // Result: same catch scope, same text. The nested panel-plugin catch below
        // is deliberately kept. It logs and CONTINUES rather than failing the whole.
        var outcome = Result.Try(
            () =>
            {
                // #1758: every door is called through the recorder, so a refusal
                // is remembered and can fail the registration at the end. The
                // recorder forwards the host's own Result unchanged.
                //
                // The markers come from `markers` — the ONE list that says which
                // axes this plugin implements. The dispatch below and the
                // compatibility gate read the same list, so a new axis cannot be
                // dispatched without being declared, or declared without being
                // dispatched.
                if (markers.Tool is { } toolPlugin)
                {
                    toolPlugin.RegisterTools(new ToolRegistryBuilderAdapter(
                        recorder,
                        plugin.Instance.Name,
                        plugin.DeclaredCapabilities,
                        _audit,
                        _logger,
                        _loggerFactory));
                }
                if (markers.Provider is { } providerPlugin)
                {
                    providerPlugin.RegisterProviders(new ProviderRegistryBuilderAdapter(recorder, _logger, _loggerFactory));
                }
                if (markers.Agent is { } agentPlugin)
                {
                    agentPlugin.RegisterAgents(new AgentRegistryBuilderAdapter(recorder, _logger));
                }
                if (markers.Tui is { } tuiPlugin)
                {
                    var r = recorder.RegisterTuiPlugin(tuiPlugin);
                    if (r.IsFailure)
                        _logger.LogWarning("Failed to register TUI plugin {Name}: {Error}", tuiPlugin.Name, r.Error);
                }
                if (markers.Panel is { } panelPlugin)
                {
                    // Give the plugin a thin IPanelRegistry adapter that routes Register()
                    // calls back into the host. The host stores them; the active
                    // PanelRegistry (owned by the SpectreTUI renderer) picks them up when
                    // the renderer starts.
                    try
                    {
                        panelPlugin.RegisterPanels(new PanelRegistryPluginAdapter(recorder, _logger));
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "ITuiPanelPlugin.RegisterPanels threw for {Name}", panelPlugin.Name);
                    }
                }

                // #620: these two doors have been on IPluginLoadHost since #581/#584
                // with the registries, the composition plumbing and the module wiring
                // already built around them — but nothing dispatched them and a plugin
                // is never handed the host, so they were unreachable. ExtensionAxisRegistrationRule
                // found both axes half-open; these branches are the other half of the fix.
                if (markers.SessionStore is { } storePlugin)
                {
                    try
                    {
                        storePlugin.RegisterSessionStores(new SessionStoreRegistrarAdapter(recorder, _logger));
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "ISessionStorePlugin.RegisterSessionStores threw for {Name}", plugin.Name);
                    }
                }
                if (markers.TuiBackend is { } backendPlugin)
                {
                    try
                    {
                        backendPlugin.RegisterTuiBackends(new TuiBackendRegistrarAdapter(recorder, _logger));
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "ITuiBackendPlugin.RegisterTuiBackends threw for {Name}", plugin.Name);
                    }
                }
            },
            ex => $"Register threw: {ex.Message}");

        if (outcome.IsFailure)
        {
            // #1737: the plugin threw halfway through its own registration, so
            // some of its registrations may already have landed. A failed run
            // never lingers: they are taken back here, for the same reason the
            // refusal path below takes its own back.
            RollBackAfterFailure(recorder, plugin);
            return outcome.ConvertFailure<IPluginRun>();
        }

        // #1758: a door that refused a registration did not register anything, so
        // the plugin did not arrive wired. Reporting Success here is what made
        // "accepted" and "silently dropped" the same answer to the caller.
        //
        // #1737: a successful registration hands back the RUN it created, and a
        // failed one leaves nothing behind — whatever landed before the refusal
        // is taken back, so a half-wired plugin does not become a dead tool in
        // the registry. The rollback needs a host that can undo; a host that
        // cannot says so, and the failure says it too.
        Result verdict = recorder.ToResult();
        if (verdict.IsFailure)
        {
            RollBackAfterFailure(recorder, plugin);
            return verdict.ConvertFailure<IPluginRun>();
        }

        return Result.Success<IPluginRun>(new PluginRun(plugin, recorder, _logger, mode));
    }

    /// <summary>
    ///     Take back what a failed registration had already landed, and say so
    ///     when the host could not (#1737).
    /// </summary>
    /// <param name="recorder">The ledger of what the host accepted.</param>
    /// <param name="plugin">The plugin whose registration failed.</param>
    private void RollBackAfterFailure(RecordingPluginLoadHost recorder, LoadedPlugin plugin)
    {
        Result rollback = recorder.Rollback();
        if (rollback.IsFailure)
        {
            _logger.LogWarning(
                "Plugin {DisplayName} was refused, and the host could not take back what it had already registered: {Error}",
                plugin.DisplayName,
                rollback.Error);
        }
    }

    // ── The plugin's own configuration (#1734) ─────────────────────────────────

    /// <summary>
    ///     The plugin's configuration section, resolved against the schema the
    ///     plugin declared.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         Three cases, and the third one is the reason this method
    ///         exists:
    ///     </para>
    ///     <list type="number">
    ///         <item>
    ///             <description>
    ///                 The plugin declares a schema and the user configured
    ///                 nothing: the section resolves to the declared defaults,
    ///                 and the plugin starts.
    ///             </description>
    ///         </item>
    ///         <item>
    ///             <description>
    ///                 The plugin declares a schema and the user configured
    ///                 something: the section is checked against the schema,
    ///                 and a setting that is wrong refuses the plugin with a
    ///                 message that names it.
    ///             </description>
    ///         </item>
    ///         <item>
    ///             <description>
    ///                 The plugin declares NO schema and the user configured
    ///                 something: there is nothing to check the section
    ///                 against, so the host cannot know what the user meant.
    ///                 The plugin is refused, and the message says which
    ///                 settings were dropped rather than ignoring them.
    ///             </description>
    ///         </item>
    ///     </list>
    /// </remarks>
    /// <param name="plugin">The plugin being registered.</param>
    /// <returns>The resolved values, or a failure naming the setting at fault.</returns>
    private Result<IReadOnlyDictionary<string, PluginConfigValue>> ResolveConfig(LoadedPlugin plugin)
    {
        string path = $"plugins.{plugin.Instance.Name}";
        PluginConfigSchema? schema = plugin.Manifest?.Config;
        JsonElement? section = _config?.Section(plugin.Instance.Name);

        if (schema is null)
        {
            string? configured = SettingNames(section.GetValueOrDefault());
            if (configured is not null)
            {
                return Result.Failure<IReadOnlyDictionary<string, PluginConfigValue>>(
                    $"{path}: the plugin declares no configuration schema, but the configuration has a section for "
                    + $"it (settings: {configured}). The plugin was not started.");
            }

            return Result.Success<IReadOnlyDictionary<string, PluginConfigValue>>(
                new Dictionary<string, PluginConfigValue>());
        }

        return PluginConfigValidator.Validate(schema, section.GetValueOrDefault(), path);
    }

    /// <summary>
    ///     The setting names a section carries, for the message that names a
    ///     section the host cannot interpret.
    /// </summary>
    /// <remarks>
    ///     An empty section carries nothing, and a section that carries nothing
    ///     is not a section the host has to refuse: the user wrote nothing
    ///     down, so there is nothing to interpret.
    /// </remarks>
    /// <param name="section">The section the user wrote.</param>
    /// <returns>
    ///     The setting names, or <see langword="null" /> when the section
    ///     carries nothing.
    /// </returns>
    private static string? SettingNames(JsonElement section)
    {
        if (section.ValueKind == JsonValueKind.Undefined)
        {
            return null;
        }

        if (section.ValueKind != JsonValueKind.Object)
        {
            return "(the section is not an object)";
        }

        var names = new List<string>();
        foreach (JsonProperty property in section.EnumerateObject())
        {
            names.Add(property.Name);
        }

        return names.Count == 0 ? null : string.Join(", ", names);
    }

    // ── Backend registrar adapters ───────────────────────────────────────────────
    // #620: one-method sinks so a plugin reaches its OWN door and no other. Handing a
    // plugin the whole IPluginLoadHost would work and would quietly reopen the tool,
    // provider, agent and panel axes to a plugin that only wanted a session store.

    /// <summary>Forwards one axis' door into the host, logging rather than throwing on a rejected registration.</summary>
    private static void ReportDoorFailure(ILogger logger, string kind, string id, Result result)
    {
        if (result.IsFailure)
            logger.LogWarning("Plugin {Kind} registration failed for '{Id}': {Error}", kind, id, result.Error);
    }

    private sealed class SessionStoreRegistrarAdapter : ISessionStoreRegistrar
    {
        private readonly IPluginLoadHost _host;
        private readonly ILogger _logger;

        internal SessionStoreRegistrarAdapter(IPluginLoadHost host, ILogger logger)
        {
            _host = host;
            _logger = logger;
        }

        public Result RegisterSessionStore(string backendId, Func<ISessionStore> factory)
        {
            Result result = _host.RegisterSessionStore(backendId, factory);
            ReportDoorFailure(_logger, "session store", backendId, result);
            return result;
        }
    }

    private sealed class TuiBackendRegistrarAdapter : ITuiBackendRegistrar
    {
        private readonly IPluginLoadHost _host;
        private readonly ILogger _logger;

        internal TuiBackendRegistrarAdapter(IPluginLoadHost host, ILogger logger)
        {
            _host = host;
            _logger = logger;
        }

        public Result RegisterTuiBackend(string backendId, IReadOnlyList<string>? aliases, Func<ITuiRenderer> factory)
        {
            Result result = _host.RegisterTuiBackend(backendId, aliases, factory);
            ReportDoorFailure(_logger, "TUI backend", backendId, result);
            return result;
        }
    }

    // ── Registry builder adapters ────────────────────────────────────────────────
    // Wrap IPluginLoadHost's Register* methods into the IToolRegistryBuilder /
    // IProviderRegistryBuilder / IAgentRegistryBuilder shapes that IToolPlugin etc. expect.

    private sealed class ToolRegistryBuilderAdapter : IToolRegistryBuilder
    {
        private readonly IPluginLoadHost _host;
        private readonly string _pluginName;
        private readonly IReadOnlySet<PluginCapability> _pluginCapabilities;
        private readonly IPluginAuditLog? _audit;
        private readonly ILogger _logger;
        private readonly ILoggerFactory _loggerFactory;

        internal ToolRegistryBuilderAdapter(
            IPluginLoadHost host,
            string pluginName,
            IReadOnlySet<PluginCapability> pluginCapabilities,
            IPluginAuditLog? audit,
            ILogger logger,
            ILoggerFactory loggerFactory)
        {
            _host = host;
            _pluginName = pluginName;
            _pluginCapabilities = pluginCapabilities;
            _audit = audit;
            _logger = logger;
            _loggerFactory = loggerFactory;
        }

        public void AddTool(ITool tool)
        {
            // Every plugin-contributed tool passes through the execution sandbox:
            // 30s timeout + 10MB allocation guard, with PluginBlockedEvent on enforcement.
            var sandboxed = new SandboxedPluginTool(
                tool,
                _pluginName,
                _host.EventBus,
                _host.LoggerFactory.CreateLogger<SandboxedPluginTool>(),
                capabilities: _pluginCapabilities,
                audit: _audit);
            var r = _host.RegisterTool(sandboxed);
            if (r.IsFailure)
                _logger.LogWarning("Plugin tool registration failed for {Name}: {Error}", tool.Name, r.Error);
        }

        public void AddTool<T>() where T : ITool, new() => AddTool(new T());
        public void AddTool(Func<ITool> factory) => AddTool(factory());
        public void AddTool(IToolFactory factory) => AddTool(factory.CreateTool(_loggerFactory));
        public void AddTool(Func<ILoggerFactory, ITool> factory) => AddTool(factory(_loggerFactory));
    }

    private sealed class ProviderRegistryBuilderAdapter : IProviderRegistryBuilder
    {
        private readonly IPluginLoadHost _host;
        private readonly ILogger _logger;
        private readonly ILoggerFactory _loggerFactory;

        internal ProviderRegistryBuilderAdapter(IPluginLoadHost host, ILogger logger, ILoggerFactory loggerFactory)
        {
            _host = host;
            _logger = logger;
            _loggerFactory = loggerFactory;
        }

        /// <summary>
        ///     Register a provider by invoking the factory once to read
        ///     <see cref="ILlmClient.ProviderId" />, then delegating to the
        ///     host's <c>RegisterProvider(ProviderId, Func&lt;ILlmClient&gt;)</c>.
        /// </summary>
        /// <remarks>
        ///     <b>Architecture audit v2 §3.4:</b> this overload eagerly invokes
        ///     <paramref name="factory" /> just to read <c>ProviderId</c>.
        ///     Plugin authors should prefer the explicit-id overload
        ///     <see cref="AddProvider(ProviderId, Func{ILlmClient})" /> which
        ///     never invokes the factory at registration time. The eager
        ///     overload is retained for source compatibility with existing
        ///     plugins that don't know their provider id until they construct
        ///     the client.
        /// </remarks>
        public void AddProvider(IProviderFactory factory)
        {
            var r = _host.RegisterProvider(factory.ProviderId, () => factory.CreateClient(_loggerFactory));
            if (r.IsFailure)
                _logger.LogWarning("Plugin provider registration failed for {Id}: {Error}", factory.ProviderId, r.Error);
        }

        public void AddProvider(Func<ILlmClient> factory)
        {
            // Eager invocation once to read ProviderId, per the
            // IProviderRegistryBuilder contract. Register a factory returning
            // that already-built instance so the client is not constructed a
            // second time on first resolution. Plugin authors who know their
            // provider id upfront should use the
            // AddProvider(ProviderId, Func<ILlmClient>) overload instead.
            ILlmClient client = factory();
            var r = _host.RegisterProvider(client.ProviderId, () => client);
            if (r.IsFailure)
                _logger.LogWarning("Plugin provider registration failed for {Id}: {Error}", client.ProviderId, r.Error);
        }

        public void AddProvider(ProviderId providerId, Func<ILlmClient> factory)
        {
            var r = _host.RegisterProvider(providerId, factory);
            if (r.IsFailure)
                _logger.LogWarning("Plugin provider registration failed for {Id}: {Error}", providerId, r.Error);
        }

        public void AddProvider(string providerId, Func<ILlmClient> factory)
        {
            var pidResult = ProviderId.TryCreate(providerId);
            if (pidResult.IsFailure)
            {
                _logger.LogWarning("Plugin provider registration failed: invalid id '{Id}'", providerId);
                return;
            }
            AddProvider(pidResult.Value, factory);
        }
    }

    private sealed class AgentRegistryBuilderAdapter : IAgentRegistryBuilder
    {
        private readonly IPluginLoadHost _host;
        private readonly ILogger _logger;

        internal AgentRegistryBuilderAdapter(IPluginLoadHost host, ILogger logger)
        {
            _host = host;
            _logger = logger;
        }

        public void AddAgent(AgentDefinition agent)
        {
            var r = _host.RegisterAgent(agent);
            if (r.IsFailure)
                _logger.LogWarning("Plugin agent registration failed for {Name}: {Error}", agent.Name, r.Error);
        }
    }
}
