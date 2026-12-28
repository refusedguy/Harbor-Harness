using Harbor.Abstractions.Extensions;
using Harbor.Ui.App.Client;
using Harbor.Ui.App.Commands;
using Harbor.Ui.App.Commands.Handlers;

using Harbor.Tui.CellForge.Host;

namespace Harbor.Tui.CellForge.Host.Commands;

/// <summary>
///     Runtime handler table for the interactive REPL. Metadata comes from the single
///     <see cref="SlashCommandCatalog" />; this class only binds a handler to a command
///     id and resolves canonical names and aliases for palette commits and slash submit.
/// </summary>
internal sealed class ReplCommandCatalog
{
    private readonly Dictionary<string, IReplCommand> _byId = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    ///     The single threshold store set by <c>/cost-alert</c> and read by the
    ///     frame loop when a stats snapshot arrives (#3109). Injectable so the
    ///     dispatcher and the REPL palette command share one instance.
    /// </summary>
    public CostAlertMonitor CostAlerts { get; }

    public ReplCommandCatalog(CostAlertMonitor? costAlerts = null) =>
        CostAlerts = costAlerts ?? new CostAlertMonitor();

    public void Register(string id, ITuiCommand handler)
    {
        Ensure.NotNull(handler);
        SlashCommandDefinition definition = SlashCommandCatalog.Require(id);
        if (!string.Equals(definition.Name, id, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Command '{id}' is an alias of /{definition.Name}; register handlers by canonical name.");
        }

        var entry = new RegistryCommand(handler, definition);
        _byId[entry.Id] = entry;
        foreach (string alias in entry.Aliases)
            _byId[alias] = entry;
    }

    public void Register(string id, IHarborCommand command)
    {
        Ensure.NotNull(command);
        Register(id, new AppCommandAdapter(command));
    }

    public bool TryResolve(string id, out IReplCommand? command)
    {
        if (string.IsNullOrEmpty(id))
        {
            command = null;
            return false;
        }

        return _byId.TryGetValue(id, out command);
    }

    public IReadOnlyCollection<IReplCommand> GetAll()
    {
        var result = new List<IReplCommand>(_byId.Count);
        var seen = new HashSet<IReplCommand>();
        foreach (IReplCommand command in _byId.Values)
        {
            if (seen.Add(command))
            {
                result.Add(command);
            }
        }

        return result;
    }

    /// <summary>All palette/slash commands: one registration point (OCP).</summary>
    /// <param name="attachmentReader">
    ///     Validator behind <c>/attach</c> (issue #386). Null in tests and
    ///     catalog-only checks — the command then builds a default reader.
    /// </param>
    /// <param name="costAlerts">
    ///     Threshold store shared with the dispatcher (#3109). Null in tests
    ///     creates a private one, so catalog checks stay independent.
    /// </param>
    public static ReplCommandCatalog CreateDefault(
        IReplImagePort? attachmentReader = null,
        CostAlertMonitor? costAlerts = null)
    {
        var catalog = new ReplCommandCatalog(costAlerts);
        catalog.Register("attach", new AttachCommand(attachmentReader));
        catalog.Register("help", new HelpCommand());
        catalog.Register("setup", new SetupCommand());
        catalog.Register("vim", new VimCommand());
        catalog.Register("model", new ModelCommand());
        catalog.Register("agent", new AgentCommand());
        catalog.Register("sessions", new Harbor.Ui.App.Commands.Handlers.SessionsCommand());
        catalog.Register("tree", new SessionTreeCommand());
        catalog.Register("fork", new ForkCommand());
        catalog.Register("jump", new JumpCommand());
        catalog.Register("providers", new ProvidersCommand());
        catalog.Register("plugins", new PluginsPanelCommand());
        catalog.Register("panels", new PanelsCommand());
        catalog.Register("auth", new AuthCommand());
        catalog.Register("config", new ConfigCommand());
        catalog.Register("settings", new SettingsCommand());
        catalog.Register("theme", new ThemeCommand());
        catalog.Register("keybindings", new KeybindingsCommand());
        catalog.Register("about", new AboutCommand());
        catalog.Register("toggle-sidebar", new ToggleSidebarCommand());
        catalog.Register("diagnostics", new DiagnosticsCommand());
        catalog.Register("exit", new ExitCommand());
        catalog.Register("renderer", new RendererCommand());
        catalog.Register("tui", new TuiCommand());
        catalog.Register("storage", new StorageCommand());
        catalog.Register("new", new NewSessionCommand());
        catalog.Register("clear", new ClearCommand());
        catalog.Register("cd", new CdCommand());
        catalog.Register("close-other-tabs", new CloseOtherTabsCommand());
        catalog.Register("cost-alert", new CostAlertCommand(catalog.CostAlerts));
        catalog.Register("copy", new CopyCommand());
        catalog.Register("expand-all", new ExpandAllCommand());
        catalog.Register("collapse-all", new CollapseAllCommand());
        catalog.Register("queue", new QueueCommand());
        catalog.Register("context", new ContextCommand());
        catalog.Register("editor", new EditorCommand());
        catalog.Register("undo", new UndoCommand());
        catalog.Register("boop", new BoopCommand());
        catalog.Register("skills", new SkillsCommand());
        catalog.Register("permissions", new PermissionsCommand());
        return catalog;
    }

    private sealed record RegistryCommand(ITuiCommand Inner, SlashCommandDefinition Descriptor) : IReplCommand
    {
        public string Id => Descriptor.Name;
        public IReadOnlyList<string> Aliases => Descriptor.Aliases;
        public string Title => Descriptor.DisplayTitle;
        public string Description => Descriptor.Description;
        public string Group => Descriptor.Group;
        public string? Shortcut => Descriptor.Shortcut;

        public Task ExecuteAsync(TuiCommandContext ctx, CancellationToken ct) =>
            Inner.ExecuteAsync(ctx, ct);
    }

    private sealed class AppCommandAdapter(IHarborCommand inner) : ITuiCommand
    {
        public Task ExecuteAsync(TuiCommandContext ctx, CancellationToken ct)
        {
            var host = ctx.Host;
            var appContext = new CommandContext(
                line =>
                {
                    host.Bridge.AppendSystemLine(line);
                    host.WakeUp();
                },
                Reader: null,
                host.Store,
                new TuiCommandPorts(host),
                ctx.RawId,
                ctx.RawInput);
            return inner.ExecuteAsync(appContext, ct);
        }
    }
}
