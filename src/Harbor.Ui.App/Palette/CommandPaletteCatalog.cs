using Harbor.Ui.App.Commands;
using Harbor.Ui.App.Overlays;

namespace Harbor.Ui.App.Palette;

/// <summary>
/// Icon-key to glyph mapping for builtin palette items. Mirrors the spirit of the
/// CellForge tool-call glyphs (const glyphs plus plain ASCII fallbacks). Unknown or
/// missing keys map to <see cref="string.Empty" /> so a foreign template never throws.
/// </summary>
public static class PaletteIconMap
{
    /// <summary>ASCII fallback per icon key (e + &gt; ~ $ ? # @ o *).</summary>
    public static string ToAscii(string? iconKey) => iconKey switch
    {
        "FolderIcon" => "e",
        "PlusIcon" => "+",
        "BranchIcon" => ">",
        "ThemeIcon" => "~",
        "CodeIcon" => "$",
        "DiffIcon" => "?",
        "ChartIcon" => "#",
        "SettingsIcon" => "@",
        "ProviderIcon" => "o",
        "QuitIcon" => "*",
        _ => string.Empty,
    };

    /// <summary>Nerd Font (FontAwesome PUA) glyph per icon key.</summary>
    public static string ToNerdFont(string? iconKey) => iconKey switch
    {
        "FolderIcon" => "",
        "PlusIcon" => "",
        "BranchIcon" => "",
        "ThemeIcon" => "",
        "CodeIcon" => "",
        "DiffIcon" => "",
        "ChartIcon" => "",
        "SettingsIcon" => "",
        "ProviderIcon" => "",
        "QuitIcon" => "",
        _ => string.Empty,
    };

    /// <summary>Resolve an icon key to a single-glyph prefix; unknown keys yield empty.</summary>
    public static string Resolve(string? iconKey, bool useNerdFont = false)
    {
        if (string.IsNullOrWhiteSpace(iconKey))
        {
            return string.Empty;
        }

        string key = iconKey.Trim();
        if (useNerdFont)
        {
            string nerd = ToNerdFont(key);
            if (nerd.Length > 0)
            {
                return nerd;
            }
        }

        return ToAscii(key);
    }
}

/// <summary>
/// Catalog feeding the command palette. The slash half is projected from the
/// single <see cref="SlashCommandCatalog" /> metadata table; the builtin half is
/// projected from <see cref="SystemCommandProvider.Defaults" />. No second
/// command metadata table lives here.
/// </summary>
public static class CommandPaletteCatalog
{
    /// <summary>Prefix for panel row ids in the Ctrl+P palette.</summary>
    public const string PanelItemPrefix = "panel:";

    private sealed record SlashDef(string Name, string Description, IReadOnlyList<string> Aliases, string Group);

    private static readonly SlashDef[] SlashDefs = BuildSlashDefs();

    private static readonly CommandItem[] SlashItems = BuildSlashItems();

    private static readonly Dictionary<string, CommandItem> SlashByName = BuildSlashLookup();

    private static IReadOnlyList<SystemCommandDef> BuiltinDefs => SystemCommandProvider.Defaults;

    private static SlashDef[] BuildSlashDefs()
    {
        var defs = new SlashDef[SlashCommandCatalog.All.Count];
        int i = 0;
        foreach (SlashCommandDefinition def in SlashCommandCatalog.All)
        {
            defs[i++] = new SlashDef(def.Invocation, def.Description, def.Aliases, def.Group);
        }

        return defs;
    }

    /// <summary>Slash catalog, grouped by the registry's own section names.</summary>
    public static IReadOnlyList<CommandItem> SlashCatalog { get; } = SlashItems;

    /// <summary>Builds the slash catalog, grouped by the registry's own section names.</summary>
    public static IReadOnlyList<CommandItem> GetSlashCatalog() => SlashCatalog;

    /// <summary>Builtin catalog (10 items, group "Commands") with optional Nerd Font glyphs.</summary>
    public static IReadOnlyList<CommandItem> GetBuiltinCatalog(bool useNerdFont = false)
    {
        var list = new List<CommandItem>(BuiltinDefs.Count);
        foreach (SystemCommandDef def in BuiltinDefs)
        {
            list.Add(MakeBuiltinItem(def, useNerdFont));
        }

        return list;
    }

    /// <summary>Combined default catalog: slash plus builtin, in that order.</summary>
    public static IReadOnlyList<CommandItem> GetDefaultCatalog(bool useNerdFont = false)
    {
        IReadOnlyList<CommandItem> slash = SlashCatalog;
        IReadOnlyList<CommandItem> builtin = GetBuiltinCatalog(useNerdFont);
        var all = new List<CommandItem>(slash.Count + builtin.Count);
        all.AddRange(slash);
        all.AddRange(builtin);
        return all;
    }

    /// <summary>Fast action launcher catalog: builtin actions with shortcut hints.</summary>
    public static IReadOnlyList<CommandItem> GetLauncherCatalog(bool useNerdFont = false)
    {
        var list = new List<CommandItem>(BuiltinDefs.Count);
        foreach (SystemCommandDef def in BuiltinDefs)
        {
            CommandItem item = MakeBuiltinItem(def, useNerdFont);
            string shortcut = LauncherShortcut(def.Id);
            list.Add(shortcut.Length == 0 ? item : item with { Shortcut = shortcut });
        }

        return list;
    }

    /// <summary>Shortcut hint for a builtin action id, or empty when it has none.</summary>
    public static string LauncherShortcut(string id) => id switch
    {
        "sessionsFlyout" => "Ctrl+T",
        "settings" => "Ctrl+,",
        "quit" => "Ctrl+C ×2",
        "diff" => "Alt+3",
        "tokenUsage" => "Alt+5",
        _ => string.Empty,
    };

    /// <summary>Exact slash lookup, alias-aware and case-insensitive.</summary>
    public static CommandItem? FindSlash(string? command)
    {
        SlashCommandDefinition? def = SlashCommandCatalog.Find(command);
        return def is null ? null : SlashByName[def.Name];
    }

    /// <summary>Exact builtin lookup by id slug or pure title, case-insensitive.</summary>
    public static CommandItem? FindBuiltin(string? query, bool useNerdFont = false)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return null;
        }

        string trimmed = query.Trim();
        for (int i = 0; i < BuiltinDefs.Count; i++)
        {
            SystemCommandDef def = BuiltinDefs[i];
            if (def.Id.Equals(trimmed, StringComparison.OrdinalIgnoreCase)
                || def.Title.Equals(trimmed, StringComparison.OrdinalIgnoreCase))
            {
                return MakeBuiltinItem(def, useNerdFont);
            }
        }

        return null;
    }

    /// <summary>Combined exact lookup: slash first, then builtin.</summary>
    public static CommandItem? Find(string? query, bool useNerdFont = false) =>
        FindSlash(query) ?? FindBuiltin(query, useNerdFont);

    /// <summary>
    ///     Build the Ctrl+P command palette rows: host-supplied panel rows first,
    ///     then the palette surface of <see cref="SlashCommandCatalog.ForSurface" />.
    /// </summary>
    public static IReadOnlyList<CommandItem> BuildPaletteSurfaceItems(IReadOnlyList<CommandItem>? panelItems = null)
    {
        int panelCount = panelItems?.Count ?? 0;
        var items = new List<CommandItem>(SlashCommandCatalog.All.Count + panelCount);
        for (int i = 0; i < panelCount; i++)
        {
            items.Add(panelItems![i]);
        }

        foreach (SlashCommandDefinition descriptor in SlashCommandCatalog.ForSurface(CommandSurface.Palette))
        {
            items.Add(new CommandItem(
                descriptor.Name,
                descriptor.DisplayTitle,
                descriptor.Description,
                descriptor.Shortcut ?? string.Empty,
                descriptor.Group));
        }

        return items;
    }

    /// <summary>Build the <c>/</c> slash surface rows (compact, scope + description).</summary>
    public static IReadOnlyList<CommandItem> BuildSlashSurfaceItems()
    {
        var items = new List<CommandItem>(SlashCommandCatalog.All.Count);
        foreach (SlashCommandDefinition descriptor in SlashCommandCatalog.ForSurface(CommandSurface.Slash))
        {
            items.Add(new CommandItem(
                descriptor.Name,
                "/" + descriptor.Name,
                $"{descriptor.Scope} · {descriptor.Description}",
                string.Empty,
                string.Empty));
        }

        return items;
    }

    /// <summary>Exact-query aliases contributed by the commands on <paramref name="surface" />.</summary>
    public static IReadOnlyDictionary<string, string> BuildSurfaceAliases(CommandSurface surface)
    {
        var aliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (SlashCommandDefinition descriptor in SlashCommandCatalog.ForSurface(surface))
        {
            foreach (string alias in descriptor.Aliases)
            {
                if (!string.IsNullOrWhiteSpace(alias))
                {
                    aliases[alias] = descriptor.Name;
                }
            }
        }

        return aliases;
    }

    private static CommandItem[] BuildSlashItems()
    {
        var items = new CommandItem[SlashDefs.Length];
        for (int i = 0; i < SlashDefs.Length; i++)
        {
            SlashDef def = SlashDefs[i];
            string id = def.Name.TrimStart('/');
            items[i] = new CommandItem(id, def.Name, def.Description, string.Empty, def.Group);
        }

        return items;
    }

    private static Dictionary<string, CommandItem> BuildSlashLookup()
    {
        var lookup = new Dictionary<string, CommandItem>(SlashItems.Length, StringComparer.OrdinalIgnoreCase);
        foreach (CommandItem item in SlashItems)
        {
            lookup[item.Id] = item;
        }

        return lookup;
    }

    private static CommandItem MakeBuiltinItem(SystemCommandDef def, bool useNerdFont)
    {
        string glyph = PaletteIconMap.Resolve(def.IconKey, useNerdFont);
        string title = glyph.Length == 0 ? def.Title : $"{glyph} {def.Title}";
        return new CommandItem(def.Id, title, def.Subtitle, string.Empty, def.Group);
    }
}
