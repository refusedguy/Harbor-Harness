using Harbor.Abstractions.Extensions;
using Harbor.Application.Attachments;

namespace Harbor.App.Cli.Repl.Commands;

/// <summary>
///     O(1) command registry (OrdinalIgnoreCase). Single source of truth for
///     palette commits and slash submit — replaces the two mirrored 12-branch
///     switches in CellForgeReplRunner (ExecutePaletteCommandAsync/SubmitAsync).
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

    public void Register(IReplCommand command)
    {
        Ensure.NotNull(command);
        // The registry owns all user-facing metadata; the command class only
        // supplies behavior. Wrapping keeps id/aliases/title/description/group/
        // shortcut identical to the descriptor the palettes read.
        var entry = new RegistryCommand(command, ReplCommandRegistry.Require(command.Id));
        _byId[entry.Id] = entry;
        foreach (string alias in entry.Aliases)
            _byId[alias] = entry;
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
        // A command whose canonical id was overwritten by a later registration
        // only survives through an alias (InfoCommand's providers row behind
        // ProvidersCommand): keep it resolvable but out of the palette list.
        var result = new List<IReplCommand>(_byId.Count);
        var seen = new HashSet<IReplCommand>();
        foreach (IReplCommand command in _byId.Values)
        {
            if (!seen.Add(command))
            {
                continue;
            }

            if (_byId.TryGetValue(command.Id, out IReplCommand? primary) && !ReferenceEquals(primary, command))
            {
                continue;
            }

            result.Add(command);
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
        ImageAttachmentReader? attachmentReader = null,
        CostAlertMonitor? costAlerts = null)
    {
        var catalog = new ReplCommandCatalog(costAlerts);
        catalog.Register(new AttachCommand(attachmentReader));
        catalog.Register(new HelpCommand());
        catalog.Register(new SetupCommand());
        catalog.Register(new VimCommand());
        catalog.Register(new ModelCommand());
        catalog.Register(new AgentCommand());
        catalog.Register(new SessionsCommand());
        catalog.Register(new SessionTreeCommand());
        // #857: the jump palette. The fourth command on the palette axis, and
        // the one Ctrl+J dispatches; the old panel-plane route was removed.
        catalog.Register(new JumpCommand());
        // Legacy text fallback registers BEFORE the panel commands so the
        // panels win "providers"/"plugins" while "permissions" stays textual.
        catalog.Register(new InfoCommand());
        catalog.Register(new ProvidersCommand());
        catalog.Register(new PluginsPanelCommand());
        catalog.Register(new PanelsCommand());
        catalog.Register(new AuthCommand());
        catalog.Register(new ConfigCommand());
        catalog.Register(new SettingsCommand());
        catalog.Register(new ThemeCommand());
        catalog.Register(new KeybindingsCommand());
        catalog.Register(new AboutCommand());
        catalog.Register(new ToggleSidebarCommand());
        catalog.Register(new DiagnosticsCommand());
        catalog.Register(new ExitCommand());
        catalog.Register(new RendererCommand());
        catalog.Register(new TuiCommand());
        catalog.Register(new StorageCommand());
        catalog.Register(new NewSessionCommand());
        catalog.Register(new ClearCommand());
        catalog.Register(new CdCommand());
        catalog.Register(new CloseOtherTabsCommand());
        catalog.Register(new CostAlertCommand(catalog.CostAlerts));
        catalog.Register(new CopyCommand());
        catalog.Register(new ExpandAllCommand());
        catalog.Register(new CollapseAllCommand());
        catalog.Register(new QueueCommand());
        catalog.Register(new ContextCommand());
        catalog.Register(new EditorCommand());
        catalog.Register(new UndoCommand());
        catalog.Register(new BoopCommand());
        ReplCommandRegistry.EnsureCovers(catalog);
        return catalog;
    }

    private sealed record RegistryCommand(IReplCommand Inner, ReplCommandDescriptor Descriptor) : IReplCommand
    {
        public string Id => Descriptor.Id;
        public IReadOnlyList<string> Aliases => Descriptor.Aliases;
        public string Title => Descriptor.Title;
        public string Description => Descriptor.Description;
        public string Group => Descriptor.Group;
        public string? Shortcut => Descriptor.Shortcut;

        public Task ExecuteAsync(ReplCommandContext ctx, CancellationToken ct) =>
            Inner.ExecuteAsync(ctx, ct);
    }
}
