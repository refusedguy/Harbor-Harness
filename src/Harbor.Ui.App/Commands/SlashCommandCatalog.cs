using System.Collections.Frozen;

namespace Harbor.Ui.App.Commands;

/// <summary>
///     One entry of the canonical command registry (issue #462, ADR-088 S1).
/// </summary>
/// <param name="Name">Canonical name without the leading <c>/</c> (e.g. <c>help</c>).</param>
/// <param name="Description">One-line description shown in help screens and palettes.</param>
/// <param name="Aliases">Alternative names, without the leading <c>/</c>.</param>
/// <param name="ArgSuggestions">
///     Second-step argument suggestions for a palette picker (e.g. <c>refresh</c> for
///     <c>/skills</c>). <see langword="null" /> when the command takes no arguments.
/// </param>
/// <param name="Group">Palette group heading (GoF Command grouping).</param>
/// <param name="QuitsLoop">
///     <see langword="true" /> when the command ends the interactive loop instead of
///     running a handler. <c>/exit</c> and <c>/quit</c> are handled by the runner
///     before any handler lookup, so they carry no execute delegate.
/// </param>
/// <param name="Source">
///     Where the command comes from (#2686 Q06). Builtins leave the default; a
///     provider- or skill-contributed command declares its own origin here so help
///     and palettes can show it.
/// </param>
/// <param name="Title">Human-readable palette title (defaults to <paramref name="Name" />).</param>
/// <param name="Scope">Where the command is meaningful in the shell.</param>
/// <param name="Surface">Which surface owns the command (slash or Ctrl+P palette).</param>
/// <param name="Shortcut">Optional working shortcut hint shown in the command palette.</param>
/// <param name="Availability">Which renderers can execute the command.</param>
public sealed record SlashCommandDefinition(
    string Name,
    string Description,
    IReadOnlyList<string> Aliases,
    IReadOnlyList<string>? ArgSuggestions = null,
    string Group = SlashCommandCatalog.GroupOther,
    bool QuitsLoop = false,
    CommandSource Source = CommandSource.Builtin,
    string? Title = null,
    CommandScope Scope = CommandScope.App,
    CommandSurface Surface = CommandSurface.Slash,
    string? Shortcut = null,
    CommandAvailability Availability = CommandAvailability.Any)
{
    /// <summary>The command as the user types it, including the leading <c>/</c>.</summary>
    public string Invocation => "/" + Name;

    /// <summary>The palette title, falling back to the canonical name.</summary>
    public string DisplayTitle => string.IsNullOrWhiteSpace(Title) ? Name : Title;

    /// <summary>The lowercase provenance label shown in help output.</summary>
    public string SourceLabel => Source.Label();

    /// <summary>True when the command only runs in the interactive CellForge REPL.</summary>
    public bool IsInteractiveOnly => Availability == CommandAvailability.InteractiveOnly;

    /// <summary>True when this record belongs on <paramref name="surface" />.</summary>
    public bool Allows(CommandSurface surface) =>
        Surface == surface
        || (Surface == CommandSurface.Both && SlashCommandCatalog.IsBothAllowed(Name));
}

/// <summary>
///     The single source of truth for the command vocabulary (issue #462, ADR-088 S1).
/// </summary>
/// <remarks>
///     <para>
///         Every surface — <c>/help</c>, autocomplete, the slash picker, the Ctrl+P
///         command palette, the UiDebug gallery and command-surface tests — projects its
///         command metadata from this table instead of keeping a private copy. The
///         table carries the name, aliases, title, description, scope, surface, group,
///         shortcut, argument suggestions and provenance for every builtin command.
///     </para>
///     <para>
///         The table lives in <c>Harbor.Ui.App</c>, reachable by every UI surface and
///         the CLI composition root. Runtime dispatchers bind handlers to these entries
///         and validate them at construction, so a new command must be declared here
///         exactly once.
///     </para>
/// </remarks>
public static class SlashCommandCatalog
{
    /// <summary>Fallback palette group.</summary>
    public const string GroupOther = "Other";

    // Reviewed allowlist for commands that intentionally live on both surfaces.
    // Kept empty: every command has exactly one owner surface.
    private static readonly string[] BothAllowlist = [];

    private static readonly IReadOnlyList<SlashCommandDefinition> Definitions =
    [
        // ── Slash surface: Prompt + Session ───────────────────────────────
        new("model", "switch LLM model", ["m"], Group: "Session",
            Title: "Model", Scope: CommandScope.Session, Surface: CommandSurface.Slash, Shortcut: "Ctrl+X m"),
        new("providers", "browse providers, set keys, test connection", [], Group: "Session",
            Title: "Providers", Scope: CommandScope.Session, Surface: CommandSurface.Slash),
        new("sessions", "list stored sessions · Alt+1..9 / Alt+←→ switch tabs", [], Group: "Session",
            Title: "Sessions", Scope: CommandScope.Session, Surface: CommandSurface.Slash, Shortcut: "Ctrl+X s"),
        new("agent", "switch active agent", ["a", "mode", "agents"], Group: "Session",
            Title: "Agent", Scope: CommandScope.Session, Surface: CommandSurface.Slash, Shortcut: "Ctrl+X a"),
        new("undo", "undo the last turn (rewind the session surface)", ["rewind"], Group: "Session",
            Title: "Undo", Scope: CommandScope.Session, Surface: CommandSurface.Slash,
            Availability: CommandAvailability.InteractiveOnly),
        new("clear", "clear the chat and start from an empty welcome", [], Group: "Session",
            Title: "Clear Chat", Scope: CommandScope.Session, Surface: CommandSurface.Slash),
        new("tree", "show session fork / lineage tree", [], Group: "Session",
            Title: "Branch Tree", Scope: CommandScope.Session, Surface: CommandSurface.Slash),
        new("fork", "Fork a session at a message", [], Group: "Session",
            Title: "Fork", Scope: CommandScope.Session, Surface: CommandSurface.Slash),
        new("cd", "change the session working directory", [], Group: "Session",
            Title: "Change Directory", Scope: CommandScope.Session, Surface: CommandSurface.Slash,
            Availability: CommandAvailability.InteractiveOnly),
        new("jump", "jump to a worktree or session", [], Group: "Session",
            Title: "Jump", Scope: CommandScope.Session, Surface: CommandSurface.Slash, Shortcut: "Ctrl+J",
            Availability: CommandAvailability.InteractiveOnly),
        new("close-other-tabs", "close every tab except the active one", ["close-others"], Group: "Session",
            Title: "Close Other Tabs", Scope: CommandScope.Session, Surface: CommandSurface.Slash, Shortcut: "Ctrl+X o",
            Availability: CommandAvailability.InteractiveOnly),
        new("cost-alert", "warn when session spend exceeds a threshold", [],
            ["off", "1.00", "5.00", "10.00"], Group: "Session",
            Title: "Cost Alert", Scope: CommandScope.Session, Surface: CommandSurface.Slash),
        new("editor", "open $VISUAL or $EDITOR on the current session directory", ["edit"], Group: "Session",
            Title: "External Editor", Scope: CommandScope.Session, Surface: CommandSurface.Slash, Shortcut: "Ctrl+X e",
            Availability: CommandAvailability.InteractiveOnly),
        new("auth", "manage provider API keys", ["key", "api-key"], Group: "Session",
            Title: "Auth", Scope: CommandScope.Session, Surface: CommandSurface.Slash),
        new("attach", "attach an image to the next message", ["image"], Group: "Prompt",
            Title: "Attach image", Scope: CommandScope.Prompt, Surface: CommandSurface.Slash,
            Availability: CommandAvailability.InteractiveOnly),
        new("queue", "edit, cancel or inject prompts queued while the agent runs", ["prompts"], Group: "Prompt",
            Title: "Queued Prompts", Scope: CommandScope.Prompt, Surface: CommandSurface.Slash, Shortcut: "Ctrl+X q",
            Availability: CommandAvailability.InteractiveOnly),
        new("context", "show the context-window breakdown", ["ctx"], Group: "Prompt",
            Title: "Context", Scope: CommandScope.Prompt, Surface: CommandSurface.Slash,
            Availability: CommandAvailability.InteractiveOnly),
        new("copy", "copy the last assistant answer to the clipboard", ["copy-last"], Group: "Prompt",
            Title: "Copy last answer", Scope: CommandScope.Prompt, Surface: CommandSurface.Slash),
        new("expand-all", "expand all collapsible blocks in the feed", ["expand"], Group: "Prompt",
            Title: "Expand all", Scope: CommandScope.Prompt, Surface: CommandSurface.Slash),
        new("collapse-all", "collapse all collapsible blocks in the feed", ["collapse"], Group: "Prompt",
            Title: "Collapse all", Scope: CommandScope.Prompt, Surface: CommandSurface.Slash),
        new("skills", "Check skill freshness", ["skill"], ["refresh", "update"], Group: "Prompt",
            Title: "Skills", Scope: CommandScope.Prompt, Surface: CommandSurface.Slash),
        new("boop", "boop the mascot", [], Group: "Prompt",
            Title: "Boop", Scope: CommandScope.Prompt, Surface: CommandSurface.Slash,
            Availability: CommandAvailability.InteractiveOnly),
        new("new", "start a fresh chat session", ["new-session"], Group: "Session",
            Title: "New Session", Scope: CommandScope.Session, Surface: CommandSurface.Slash, Shortcut: "Ctrl+X n"),

        // ── Palette surface: Workspace + App ──────────────────────────────
        new("panels", "list panels, toggle visible/hidden", ["panel"], Group: "Workspace",
            Title: "Panels", Scope: CommandScope.Workspace, Surface: CommandSurface.Palette,
            Availability: CommandAvailability.InteractiveOnly),
        new("toggle-sidebar", "show or hide the sidebar", [], Group: "Workspace",
            Title: "Toggle sidebar", Scope: CommandScope.Workspace, Surface: CommandSurface.Palette, Shortcut: "Ctrl+B",
            Availability: CommandAvailability.InteractiveOnly),
        new("diagnostics", "open the diagnostics panel", ["diagnostics-view"], Group: "Workspace",
            Title: "Diagnostics view", Scope: CommandScope.Workspace, Surface: CommandSurface.Palette,
            Availability: CommandAvailability.InteractiveOnly),
        new("plugins", "list installed plugins, toggle enable/disable", ["plugin"], Group: "Workspace",
            Title: "Plugins", Scope: CommandScope.Workspace, Surface: CommandSurface.Palette),
        new("permissions", "Inspect or edit permission rules", [], Group: "Workspace",
            Title: "Permissions", Scope: CommandScope.Workspace, Surface: CommandSurface.Palette),
        new("settings", "open terminal UI settings", ["preferences"], Group: "App",
            Title: "Settings", Scope: CommandScope.App, Surface: CommandSurface.Palette, Shortcut: "Ctrl+,",
            Availability: CommandAvailability.InteractiveOnly),
        new("theme", "cycle the terminal theme", [], Group: "App",
            Title: "Theme", Scope: CommandScope.App, Surface: CommandSurface.Palette,
            Availability: CommandAvailability.InteractiveOnly),
        new("keybindings", "show keyboard shortcuts", [], Group: "App",
            Title: "Keybindings", Scope: CommandScope.App, Surface: CommandSurface.Palette,
            Availability: CommandAvailability.InteractiveOnly),
        new("about", "version, install info, and updates", ["updates"], Group: "App",
            Title: "About", Scope: CommandScope.App, Surface: CommandSurface.Palette,
            Availability: CommandAvailability.InteractiveOnly),
        new("help", "slash commands reference", ["h"], Group: "App",
            Title: "Help", Scope: CommandScope.App, Surface: CommandSurface.Palette, Shortcut: "Ctrl+X h"),
        new("config", "view or change runtime configuration", ["cfg"], Group: "App",
            Title: "Config", Scope: CommandScope.App, Surface: CommandSurface.Palette),
        new("setup", "interactive setup (provider, key, model, agent)", ["checklist"], Group: "App",
            Title: "Setup", Scope: CommandScope.App, Surface: CommandSurface.Palette),
        new("renderer", "swap render backend live", [], Group: "App",
            Title: "Renderer", Scope: CommandScope.App, Surface: CommandSurface.Palette),
        new("tui", "set default TUI renderer", [], ["ansi", "plain", "spectre", "consoleex", "notifications"], Group: "App",
            Title: "TUI", Scope: CommandScope.App, Surface: CommandSurface.Palette),
        new("storage", "set session storage backend", [], ["jsonl", "memory", "sqlite"], Group: "App",
            Title: "Storage", Scope: CommandScope.App, Surface: CommandSurface.Palette),
        new("vim", "normal/insert editing layer", [], Group: "App",
            Title: "Toggle vim mode", Scope: CommandScope.App, Surface: CommandSurface.Palette,
            Availability: CommandAvailability.InteractiveOnly),
        new("exit", "exit Harbor", ["quit"], Group: "App", QuitsLoop: true,
            Title: "Quit Harbor", Scope: CommandScope.App, Surface: CommandSurface.Palette, Shortcut: "Ctrl+C ×2"),
    ];

    private static readonly FrozenDictionary<string, SlashCommandDefinition> ByName = BuildLookup();

    /// <summary>Every registered command, in registration order.</summary>
    public static IReadOnlyList<SlashCommandDefinition> All => Definitions;

    /// <summary>Commands owned by the slash/<c>/</c> surface.</summary>
    public static IReadOnlyList<SlashCommandDefinition> SlashCommands { get; } = ForSurface(CommandSurface.Slash);

    /// <summary>Commands owned by the Ctrl+P palette surface.</summary>
    public static IReadOnlyList<SlashCommandDefinition> PaletteCommands { get; } = ForSurface(CommandSurface.Palette);

    /// <summary>
    ///     Every command as the user types it (<c>/help</c>, <c>/exit</c>, …). This is the
    ///     autocomplete/help/palette vocabulary — never a hand-maintained list.
    /// </summary>
    public static IReadOnlyList<string> Invocations { get; } = BuildInvocations();

    /// <summary>Reviewed allowlist for commands that intentionally live on both surfaces.</summary>
    public static IReadOnlyList<string> BothSurfaceAllowlist => BothAllowlist;

    /// <summary>True when <paramref name="name" /> may declare <see cref="CommandSurface.Both" />.</summary>
    public static bool IsBothAllowed(string name)
    {
        for (int i = 0; i < BothAllowlist.Length; i++)
        {
            if (string.Equals(BothAllowlist[i], name, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Every command owned by <paramref name="surface" />, in registration order.</summary>
    public static IReadOnlyList<SlashCommandDefinition> ForSurface(CommandSurface surface)
    {
        var list = new List<SlashCommandDefinition>(Definitions.Count);
        for (int i = 0; i < Definitions.Count; i++)
        {
            if (Definitions[i].Allows(surface))
            {
                list.Add(Definitions[i]);
            }
        }

        return list;
    }

    /// <summary>Look up a command by name, alias, or user-typed text.</summary>
    /// <param name="command">
    ///     Text with or without a leading <c>/</c> (<c>/help</c>, <c>help</c>, <c>cls</c>).
    /// </param>
    /// <returns>The matching definition, or <see langword="null" />.</returns>
    public static SlashCommandDefinition? Find(string? command)
    {
        if (string.IsNullOrWhiteSpace(command))
        {
            return null;
        }

        return ByName.GetValueOrDefault(command.Trim().TrimStart('/'));
    }

    /// <summary>Look up a command or throw when it is not declared in the catalog.</summary>
    public static SlashCommandDefinition Require(string idOrAlias)
    {
        SlashCommandDefinition? definition = Find(idOrAlias);
        if (definition is null)
        {
            throw new InvalidOperationException($"Command registry has no metadata for '{idOrAlias}'.");
        }

        return definition;
    }

    private static FrozenDictionary<string, SlashCommandDefinition> BuildLookup()
    {
        var map = new Dictionary<string, SlashCommandDefinition>(Definitions.Count * 2, StringComparer.OrdinalIgnoreCase);
        foreach (SlashCommandDefinition def in Definitions)
        {
            if (string.IsNullOrWhiteSpace(def.Name)
                || string.IsNullOrWhiteSpace(def.DisplayTitle)
                || string.IsNullOrWhiteSpace(def.Description)
                || string.IsNullOrWhiteSpace(def.Group))
            {
                throw new InvalidOperationException("Command registry entries need id, title, description and group.");
            }

            if (def.Surface == CommandSurface.Both && !IsBothAllowed(def.Name))
            {
                throw new InvalidOperationException(
                    $"Command '{def.Name}' declares Both surfaces without an explicit allowlist entry.");
            }

            if (def.Surface == CommandSurface.Slash
                && def.Scope is not (CommandScope.Prompt or CommandScope.Session))
            {
                throw new InvalidOperationException(
                    $"Slash command '{def.Name}' must be Prompt or Session scoped, got {def.Scope}.");
            }

            if (def.Surface == CommandSurface.Palette
                && def.Scope is not (CommandScope.Workspace or CommandScope.App))
            {
                throw new InvalidOperationException(
                    $"Palette command '{def.Name}' must be Workspace or App scoped, got {def.Scope}.");
            }

            Add(map, def.Name, def);
            foreach (string alias in def.Aliases)
            {
                Add(map, alias, def);
            }
        }

        return map.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    ///     Adds one name/alias, rejecting a collision. Two commands sharing an alias
    ///     would silently shadow each other in the dispatcher's lookup, so it is a
    ///     programming error rather than something to resolve at runtime.
    /// </summary>
    private static void Add(Dictionary<string, SlashCommandDefinition> map, string key, SlashCommandDefinition def)
    {
        if (map.TryGetValue(key, out SlashCommandDefinition? existing))
        {
            throw new InvalidOperationException(
                $"Command '{key}' is declared by both /{existing.Name} and /{def.Name}.");
        }

        map[key] = def;
    }

    private static IReadOnlyList<string> BuildInvocations()
    {
        var list = new string[Definitions.Count];
        for (int i = 0; i < Definitions.Count; i++)
        {
            list[i] = Definitions[i].Invocation;
        }

        return list;
    }
}
