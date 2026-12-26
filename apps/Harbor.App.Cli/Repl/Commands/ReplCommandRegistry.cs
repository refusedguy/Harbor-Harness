using System.Collections.Frozen;
using Harbor.Ui.Framework.Commands;

namespace Harbor.App.Cli.Repl.Commands;

/// <summary>Where a command is meaningful in the shell.</summary>
internal enum ReplCommandScope
{
    Prompt,
    Session,
    Workspace,
    App,
    Project,
}

/// <summary>Which command surface owns the command.</summary>
internal enum ReplCommandSurface
{
    Slash,
    Palette,
    Both,
}

/// <summary>Origin of a command record.</summary>
internal enum ReplCommandSource
{
    Builtin,
    User,
    Plugin,
    Mcp,
    Skill,
}

/// <summary>One command record shared by slash and palette surfaces.</summary>
internal sealed record ReplCommandDescriptor(
    string Id,
    string Title,
    string Description,
    ReplCommandScope Scope,
    ReplCommandSurface Surface,
    ReplCommandSource Source,
    string Group,
    IReadOnlyList<string> Aliases,
    string? Shortcut = null,
    IReadOnlyList<string>? ArgSuggestions = null)
{
    /// <summary>True when this record belongs on <paramref name="surface" />.</summary>
    public bool Allows(ReplCommandSurface surface) =>
        Surface == surface
        || (Surface == ReplCommandSurface.Both && ReplCommandRegistry.IsBothAllowed(Id));
}

/// <summary>
///     One registry for command surface/scope metadata. The command objects stay
///     in <see cref="ReplCommandCatalog" /> and the shared
///     <c>SlashCommandCatalog</c>; this table classifies both sets and rejects
///     accidental duplicate surface membership at construction.
/// </summary>
internal static class ReplCommandRegistry
{
    // Reviewed allowlist for commands that intentionally live on both surfaces.
    // Kept empty: every command has exactly one owner surface.
    private static readonly string[] BothAllowlist = [];

    internal static IReadOnlyList<string> BothSurfaceAllowlist => BothAllowlist;

    internal static bool IsBothAllowed(string id)
    {
        for (int i = 0; i < BothAllowlist.Length; i++)
        {
            if (string.Equals(BothAllowlist[i], id, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static readonly IReadOnlyList<ReplCommandDescriptor> Entries =
    [
        // ── Slash: Prompt + Session only ───────────────────────────────────
        new("model", "Model", "switch LLM model", ReplCommandScope.Session, ReplCommandSurface.Slash,
            ReplCommandSource.Builtin, "Session", ["m"], "Ctrl+X m"),
        new("providers", "Providers", "browse providers, set keys, test connection", ReplCommandScope.Session,
            ReplCommandSurface.Slash, ReplCommandSource.Builtin, "Session", []),
        new("sessions", "Sessions", "list stored sessions · Alt+1..9 / Alt+←→ switch tabs",
            ReplCommandScope.Session, ReplCommandSurface.Slash, ReplCommandSource.Builtin, "Session", [],
            "Ctrl+X s"),
        new("agent", "Agent", "switch active agent", ReplCommandScope.Session, ReplCommandSurface.Slash,
            ReplCommandSource.Builtin, "Session", ["a", "mode", "agents"], "Ctrl+X a"),
        new("undo", "Undo", "undo the last turn (rewind the session surface)", ReplCommandScope.Session,
            ReplCommandSurface.Slash, ReplCommandSource.Builtin, "Session", ["rewind"]),
        new("clear", "Clear Chat", "clear the chat and start from an empty welcome", ReplCommandScope.Session,
            ReplCommandSurface.Slash, ReplCommandSource.Builtin, "Session", []),
        new("tree", "Branch Tree", "show session fork / lineage tree", ReplCommandScope.Session,
            ReplCommandSurface.Slash, ReplCommandSource.Builtin, "Session", []),
        new("fork", "Fork", "Fork a session at a message", ReplCommandScope.Session, ReplCommandSurface.Slash,
            ReplCommandSource.Builtin, "Session", []),
        new("cd", "Change Directory", "change the session working directory", ReplCommandScope.Session,
            ReplCommandSurface.Slash, ReplCommandSource.Builtin, "Session", []),
        new("jump", "Jump", "jump to a worktree or session", ReplCommandScope.Session, ReplCommandSurface.Slash,
            ReplCommandSource.Builtin, "Session", [], "Ctrl+J"),
        new("close-other-tabs", "Close Other Tabs", "close every tab except the active one",
            ReplCommandScope.Session, ReplCommandSurface.Slash, ReplCommandSource.Builtin, "Session",
            ["close-others"], "Ctrl+X o"),
        new("cost-alert", "Cost Alert", "warn when session spend exceeds a threshold", ReplCommandScope.Session,
            ReplCommandSurface.Slash, ReplCommandSource.Builtin, "Session", [],
            ArgSuggestions: ["off", "1.00", "5.00", "10.00"]),
        new("editor", "External Editor", "open $VISUAL or $EDITOR on the current session directory",
            ReplCommandScope.Session, ReplCommandSurface.Slash, ReplCommandSource.Builtin, "Session", ["edit"],
            "Ctrl+X e"),
        new("auth", "Auth", "manage provider API keys", ReplCommandScope.Session, ReplCommandSurface.Slash,
            ReplCommandSource.Builtin, "Session", ["key", "api-key"]),
        new("attach", "Attach image", "attach an image to the next message", ReplCommandScope.Prompt,
            ReplCommandSurface.Slash, ReplCommandSource.Builtin, "Prompt", ["image"]),
        new("queue", "Queued Prompts", "edit, cancel or inject prompts queued while the agent runs",
            ReplCommandScope.Prompt, ReplCommandSurface.Slash, ReplCommandSource.Builtin, "Prompt", ["prompts"],
            "Ctrl+X q"),
        new("context", "Context", "show the context-window breakdown", ReplCommandScope.Prompt,
            ReplCommandSurface.Slash, ReplCommandSource.Builtin, "Prompt", ["ctx"]),
        new("copy", "Copy last answer", "copy the last assistant answer to the clipboard", ReplCommandScope.Prompt,
            ReplCommandSurface.Slash, ReplCommandSource.Builtin, "Prompt", ["copy-last"]),
        new("expand-all", "Expand all", "expand all collapsible blocks in the feed", ReplCommandScope.Prompt,
            ReplCommandSurface.Slash, ReplCommandSource.Builtin, "Prompt", ["expand"]),
        new("collapse-all", "Collapse all", "collapse all collapsible blocks in the feed",
            ReplCommandScope.Prompt, ReplCommandSurface.Slash, ReplCommandSource.Builtin, "Prompt", ["collapse"]),
        new("skills", "Skills", "Check skill freshness", ReplCommandScope.Prompt, ReplCommandSurface.Slash,
            ReplCommandSource.Builtin, "Prompt", ["skill"], ArgSuggestions: ["refresh", "update"]),
        new("boop", "Boop", "boop the mascot", ReplCommandScope.Prompt, ReplCommandSurface.Slash,
            ReplCommandSource.Builtin, "Prompt", []),

        // ── Ctrl+P palette: Workspace + App only ───────────────────────────
        new("panels", "Panels", "list panels, toggle visible/hidden", ReplCommandScope.Workspace,
            ReplCommandSurface.Palette, ReplCommandSource.Builtin, "Workspace", ["panel"]),
        new("toggle-sidebar", "Toggle sidebar", "show or hide the sidebar", ReplCommandScope.Workspace,
            ReplCommandSurface.Palette, ReplCommandSource.Builtin, "Workspace", [], "Ctrl+B"),
        new("diagnostics", "Diagnostics view", "open the diagnostics panel", ReplCommandScope.Workspace,
            ReplCommandSurface.Palette, ReplCommandSource.Builtin, "Workspace", ["diagnostics-view"]),
        new("new", "New Session", "start a fresh chat session", ReplCommandScope.Session,
            ReplCommandSurface.Slash, ReplCommandSource.Builtin, "Session", ["new-session"], "Ctrl+X n"),
        new("plugins", "Plugins", "list installed plugins, toggle enable/disable", ReplCommandScope.Workspace,
            ReplCommandSurface.Palette, ReplCommandSource.Builtin, "Workspace", ["plugin"]),
        new("permissions", "Permissions", "Inspect or edit permission rules", ReplCommandScope.Workspace,
            ReplCommandSurface.Palette, ReplCommandSource.Builtin, "Workspace", []),
        new("settings", "Settings", "open terminal UI settings", ReplCommandScope.App,
            ReplCommandSurface.Palette, ReplCommandSource.Builtin, "App", ["preferences"], "Ctrl+,"),
        new("theme", "Theme", "cycle the terminal theme", ReplCommandScope.App,
            ReplCommandSurface.Palette, ReplCommandSource.Builtin, "App", []),
        new("keybindings", "Keybindings", "show keyboard shortcuts", ReplCommandScope.App,
            ReplCommandSurface.Palette, ReplCommandSource.Builtin, "App", []),
        new("about", "About", "version, install info, and updates", ReplCommandScope.App,
            ReplCommandSurface.Palette, ReplCommandSource.Builtin, "App", ["updates"]),
        new("help", "Help", "slash commands reference", ReplCommandScope.App,
            ReplCommandSurface.Palette, ReplCommandSource.Builtin, "App", ["h"], "Ctrl+X h"),
        new("config", "Config", "view or change runtime configuration", ReplCommandScope.App,
            ReplCommandSurface.Palette, ReplCommandSource.Builtin, "App", ["cfg"]),
        new("setup", "Setup", "interactive setup (provider, key, model, agent)", ReplCommandScope.App,
            ReplCommandSurface.Palette, ReplCommandSource.Builtin, "App", ["checklist"]),
        new("renderer", "Renderer", "swap render backend live", ReplCommandScope.App,
            ReplCommandSurface.Palette, ReplCommandSource.Builtin, "App", []),
        new("tui", "TUI", "set default TUI renderer", ReplCommandScope.App,
            ReplCommandSurface.Palette, ReplCommandSource.Builtin, "App", [],
            ArgSuggestions: ["ansi", "plain", "spectre", "consoleex", "notifications"]),
        new("storage", "Storage", "set session storage backend", ReplCommandScope.App,
            ReplCommandSurface.Palette, ReplCommandSource.Builtin, "App", [],
            ArgSuggestions: ["jsonl", "memory", "sqlite"]),
        new("vim", "Toggle vim mode", "normal/insert editing layer", ReplCommandScope.App,
            ReplCommandSurface.Palette, ReplCommandSource.Builtin, "App", []),
        new("exit", "Quit Harbor", "exit Harbor", ReplCommandScope.App,
            ReplCommandSurface.Palette, ReplCommandSource.Builtin, "App", ["quit"], "Ctrl+C ×2"),
    ];

    private static readonly FrozenDictionary<string, ReplCommandDescriptor> ByName = BuildLookup();

    internal const ReplCommandSurface SlashSurface = ReplCommandSurface.Slash;
    internal const ReplCommandSurface PaletteSurface = ReplCommandSurface.Palette;

    internal static IReadOnlyList<ReplCommandDescriptor> All => Entries;

    internal static IReadOnlyList<ReplCommandDescriptor> ForSurface(ReplCommandSurface surface)
    {
        var list = new List<ReplCommandDescriptor>(Entries.Count);
        for (int i = 0; i < Entries.Count; i++)
        {
            if (Entries[i].Allows(surface))
            {
                list.Add(Entries[i]);
            }
        }

        return list;
    }

    internal static ReplCommandDescriptor? Find(string? idOrAlias)
    {
        if (string.IsNullOrWhiteSpace(idOrAlias))
        {
            return null;
        }

        string key = idOrAlias.Trim().TrimStart('/');
        return key.Length == 0 ? null : ByName.GetValueOrDefault(key);
    }

    internal static void EnsureCovers(IEnumerable<string> commandIds)
    {
        var missing = new List<string>();
        foreach (string id in commandIds)
        {
            if (!ByName.ContainsKey(id))
            {
                missing.Add(id);
            }
        }

        if (missing.Count > 0)
        {
            throw new InvalidOperationException(
                $"Command registry has no surface metadata for: {string.Join(", ", missing)}.");
        }
    }

    internal static void EnsureCovers(ReplCommandCatalog catalog)
    {
        var ids = new List<string>();
        foreach (IReplCommand command in catalog.GetAll())
        {
            ids.Add(command.Id);
        }

        EnsureCovers(ids);
    }

    internal static ReplCommandDescriptor Require(string id)
    {
        ReplCommandDescriptor? descriptor = ByName.GetValueOrDefault(id);
        if (descriptor is null)
        {
            throw new InvalidOperationException($"Command registry has no metadata for '{id}'.");
        }

        return descriptor;
    }

    /// <summary>
    ///     Compares every metadata field the shared slash catalog and this registry
    ///     both expose. The shared catalog has no title/scope/surface/shortcut, so those
    ///     stay authoritative here; everything else must be byte-for-byte identical.
    /// </summary>
    internal static IReadOnlyList<string> Diff(SlashCommandDefinition definition)
    {
        var diffs = new List<string>();
        ReplCommandDescriptor? descriptor = ByName.GetValueOrDefault(definition.Name);
        if (descriptor is null)
        {
            diffs.Add($"/{definition.Name} has no surface descriptor.");
            return diffs;
        }

        if (!string.Equals(descriptor.Id, definition.Name, StringComparison.Ordinal))
        {
            diffs.Add($"/{definition.Name}: id differs ('{descriptor.Id}').");
        }

        if (!string.Equals(descriptor.Description, definition.Description, StringComparison.Ordinal))
        {
            diffs.Add($"/{definition.Name}: description differs ({Quote(descriptor.Description)} vs {Quote(definition.Description)}).");
        }

        if (!string.Equals(descriptor.Group, definition.Group, StringComparison.Ordinal))
        {
            diffs.Add($"/{definition.Name}: group differs ({Quote(descriptor.Group)} vs {Quote(definition.Group)}).");
        }

        if (!AliasSetsEqual(descriptor.Aliases, definition.Aliases))
        {
            diffs.Add($"/{definition.Name}: aliases differ ([{string.Join(", ", descriptor.Aliases)}] vs [{string.Join(", ", definition.Aliases)}]).");
        }

        if (!StringSetsEqual(descriptor.ArgSuggestions, definition.ArgSuggestions))
        {
            diffs.Add($"/{definition.Name}: arg suggestions differ.");
        }

        string expectedSource = definition.SourceLabel;
        string actualSource = descriptor.Source.ToString().ToLowerInvariant();
        if (!string.Equals(expectedSource, actualSource, StringComparison.OrdinalIgnoreCase))
        {
            diffs.Add($"/{definition.Name}: source differs ({actualSource} vs {expectedSource}).");
        }

        return diffs;
    }

    internal static void ValidateSlashCatalog()
    {
        var diffs = new List<string>();
        foreach (SlashCommandDefinition definition in SlashCommandCatalog.All)
        {
            diffs.AddRange(Diff(definition));
        }

        if (diffs.Count > 0)
        {
            throw new InvalidOperationException(
                "SlashCommandCatalog and ReplCommandRegistry disagree: " + string.Join(" | ", diffs));
        }
    }

    private static string Quote(string value) => "'" + value + "'";

    private static bool AliasSetsEqual(IReadOnlyList<string> left, IReadOnlyList<string> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        for (int i = 0; i < left.Count; i++)
        {
            bool found = false;
            for (int j = 0; j < right.Count; j++)
            {
                if (string.Equals(left[i], right[j], StringComparison.OrdinalIgnoreCase))
                {
                    found = true;
                    break;
                }
            }

            if (!found)
            {
                return false;
            }
        }

        return true;
    }

    private static bool StringSetsEqual(IReadOnlyList<string>? left, IReadOnlyList<string>? right)
    {
        if (left is null || right is null)
        {
            return left is null && right is null;
        }

        if (left.Count != right.Count)
        {
            return false;
        }

        for (int i = 0; i < left.Count; i++)
        {
            bool found = false;
            for (int j = 0; j < right.Count; j++)
            {
                if (string.Equals(left[i], right[j], StringComparison.OrdinalIgnoreCase))
                {
                    found = true;
                    break;
                }
            }

            if (!found)
            {
                return false;
            }
        }

        return true;
    }

    private static FrozenDictionary<string, ReplCommandDescriptor> BuildLookup()
    {
        var map = new Dictionary<string, ReplCommandDescriptor>(Entries.Count * 2, StringComparer.OrdinalIgnoreCase);
        foreach (ReplCommandDescriptor entry in Entries)
        {
            if (string.IsNullOrWhiteSpace(entry.Id)
                || string.IsNullOrWhiteSpace(entry.Title)
                || string.IsNullOrWhiteSpace(entry.Description)
                || string.IsNullOrWhiteSpace(entry.Group))
            {
                throw new InvalidOperationException("Command registry entries need id, title, description and group.");
            }

            if (entry.Surface == ReplCommandSurface.Both && !IsBothAllowed(entry.Id))
            {
                throw new InvalidOperationException(
                    $"Command '{entry.Id}' declares Both surfaces without an explicit allowlist entry.");
            }

            if (entry.Surface == ReplCommandSurface.Slash
                && entry.Scope is not (ReplCommandScope.Prompt or ReplCommandScope.Session))
            {
                throw new InvalidOperationException(
                    $"Slash command '{entry.Id}' must be Prompt or Session scoped, got {entry.Scope}.");
            }

            if (entry.Surface == ReplCommandSurface.Palette
                && entry.Scope is not (ReplCommandScope.Workspace or ReplCommandScope.App))
            {
                throw new InvalidOperationException(
                    $"Palette command '{entry.Id}' must be Workspace or App scoped, got {entry.Scope}.");
            }

            Add(map, entry.Id, entry);
            foreach (string alias in entry.Aliases)
            {
                Add(map, alias, entry);
            }
        }

        return map.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
    }

    private static void Add(
        Dictionary<string, ReplCommandDescriptor> map, string key, ReplCommandDescriptor entry)
    {
        if (map.TryGetValue(key, out var existing) && existing is not null)
        {
            throw new InvalidOperationException(
                $"Command name '{key}' is claimed by both '{existing.Id}' and '{entry.Id}'.");
        }

        map[key] = entry;
    }
}
