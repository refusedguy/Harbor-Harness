using System.Text;
using Harbor.Tui.CellForge.Input;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.App.Commands;

namespace Harbor.Tui.CellForge.Tests;

/// <summary>
/// CF-E-017 (TOP-1 #27): the palette is fed by the slash registry plus the builtin
/// command templates. Pins every slash entry reachable via exact <c>Find</c> (slash
/// strips "/" + ignore-case + aliases), icon keys mapped (ASCII + Nerd Font, unknown →
/// plain-text without throw), and the pre-existing fuzzy/groups/navigation/OnCommit
/// behavior intact.
/// </summary>
/// <remarks>
/// Issue #462 rewrote the expectations below. The slash half used to be pinned to a
/// 15-entry literal containing <c>/tokens</c>, <c>/theme</c>, <c>/editor</c>,
/// <c>/diff</c>, <c>/branch</c> and <c>/clear</c> — none of which the CLI dispatcher
/// can run, so selecting them produced "Unknown command". Expectations are now derived
/// from <see cref="SlashCommandCatalog" />, the registry the dispatcher binds handlers
/// to, which makes this suite incapable of drifting from it again. The test method
/// names keep their original "Ten"-era wording so the suite history stays readable.
/// </remarks>
public class PaletteCatalogTests
{
    /// <summary>The registry is the expectation — not a hand-kept copy of it.</summary>
    private static readonly string[] ExpectedSlashTitles =
        [.. SlashCommandCatalog.All.Select(d => d.Invocation)];

    private static readonly (string Title, string Id)[] ExpectedBuiltin =
    [
        ("Open Session", "sessionsFlyout"),
        ("New Session", "new-session"),
        ("Branch Session", "branch-session"),
        ("Toggle Theme", "toggle-theme"),
        ("Open Code Editor", "open-code-editor"),
        ("Open Diff View", "diff"),
        ("Open Token Usage", "tokenUsage"),
        ("Open Settings", "settings"),
        ("Open Provider Browser", "providerBrowser"),
        ("Quit", "quit"),
    ];

    private static readonly (string Key, string Ascii)[] ExpectedIcons =
    [
        ("FolderIcon", "e"),
        ("PlusIcon", "+"),
        ("BranchIcon", ">"),
        ("ThemeIcon", "~"),
        ("CodeIcon", "$"),
        ("DiffIcon", "?"),
        ("ChartIcon", "#"),
        ("SettingsIcon", "@"),
        ("ProviderIcon", "o"),
        ("QuitIcon", "*"),
    ];

    [Test]
    public async Task SlashCatalog_HasTenMirroringDesktopSource()
    {
        var slash = CommandPaletteCatalog.SlashCatalog;

        await Assert.That(slash.Count).IsEqualTo(SlashCommandCatalog.All.Count);
        foreach (string title in ExpectedSlashTitles)
        {
            await Assert.That(slash.Any(i => i.Title == title)).IsTrue();
        }

        foreach (var item in slash)
        {
            SlashCommandDefinition? def = SlashCommandCatalog.Find(item.Title);
            await Assert.That(def).IsNotNull();
            await Assert.That(item.Group).IsEqualTo(def!.Group);
            await Assert.That(item.Id.StartsWith("/", StringComparison.Ordinal)).IsFalse();
            await Assert.That(item.Shortcut).IsEqualTo(string.Empty);
            await Assert.That(item.Detail).IsEqualTo(def.Description);
            await Assert.That(item.Detail.Contains("alias:", StringComparison.Ordinal)).IsFalse();
        }
    }

    [Test]
    public async Task BuiltinCatalog_HasTenMirroringDesktopTemplates()
    {
        var builtin = CommandPaletteCatalog.GetBuiltinCatalog();

        await Assert.That(builtin.Count).IsEqualTo(10);
        foreach (var (title, id) in ExpectedBuiltin)
        {
            await Assert.That(builtin.Any(i => i.Id == id)).IsTrue();
            await Assert.That(builtin.Any(i => i.Title.EndsWith(title, StringComparison.Ordinal))).IsTrue();
        }

        foreach (var item in builtin)
        {
            await Assert.That(item.Group).IsEqualTo("Commands");
        }
    }

    [Test]
    public async Task FindSlash_AllTen_BySlashName()
    {
        foreach (string title in ExpectedSlashTitles)
        {
            await Assert.That(CommandPaletteCatalog.FindSlash(title)).IsNotNull();
            await Assert.That(CommandPaletteCatalog.Find(title)).IsNotNull();
        }
    }

    [Test]
    public async Task FindSlash_StripsSlashAndIgnoresCase()
    {
        await Assert.That(CommandPaletteCatalog.FindSlash("/HELP")!.Id).IsEqualTo("help");
        await Assert.That(CommandPaletteCatalog.FindSlash("help")!.Id).IsEqualTo("help");
        await Assert.That(CommandPaletteCatalog.FindSlash("  /Exit  ")!.Id).IsEqualTo("exit");
        await Assert.That(CommandPaletteCatalog.FindSlash("SESSIONS")!.Id).IsEqualTo("sessions");
        await Assert.That(CommandPaletteCatalog.FindSlash("Skills")!.Id).IsEqualTo("skills");
    }

    [Test]
    public async Task FindSlash_Aliases()
    {
        await Assert.That(CommandPaletteCatalog.FindSlash("h")!.Id).IsEqualTo("help");
        await Assert.That(CommandPaletteCatalog.FindSlash("H")!.Id).IsEqualTo("help");
        await Assert.That(CommandPaletteCatalog.FindSlash("/h")!.Id).IsEqualTo("help");
        await Assert.That(CommandPaletteCatalog.FindSlash("quit")!.Id).IsEqualTo("exit");
        await Assert.That(CommandPaletteCatalog.FindSlash("EXIT")!.Id).IsEqualTo("exit");
        await Assert.That(CommandPaletteCatalog.FindSlash("h")!.Title).IsEqualTo("/help");
        await Assert.That(CommandPaletteCatalog.FindSlash("quit")!.Title).IsEqualTo("/exit");
    }

    [Test]
    public async Task FindBuiltin_AllTen_ByTitleAndId()
    {
        foreach (var (title, id) in ExpectedBuiltin)
        {
            await Assert.That(CommandPaletteCatalog.FindBuiltin(title)).IsNotNull();
            await Assert.That(CommandPaletteCatalog.FindBuiltin(id)).IsNotNull();
            await Assert.That(CommandPaletteCatalog.FindBuiltin(title.ToUpperInvariant())).IsNotNull();
            await Assert.That(CommandPaletteCatalog.Find(title)).IsNotNull();
            await Assert.That(CommandPaletteCatalog.Find(id)).IsNotNull();
        }
    }

    [Test]
    public async Task Find_UnknownAndEmpty_ReturnsNull()
    {
        await Assert.That(CommandPaletteCatalog.Find("no-such-command")).IsNull();
        await Assert.That(CommandPaletteCatalog.FindSlash("nope")).IsNull();
        await Assert.That(CommandPaletteCatalog.FindBuiltin("nope")).IsNull();
        await Assert.That(CommandPaletteCatalog.Find(null)).IsNull();
        await Assert.That(CommandPaletteCatalog.Find(string.Empty)).IsNull();
        await Assert.That(CommandPaletteCatalog.Find("   ")).IsNull();
        await Assert.That(CommandPaletteCatalog.FindSlash(null)).IsNull();
        await Assert.That(CommandPaletteCatalog.FindBuiltin("")).IsNull();
    }

    [Test]
    public async Task Icons_Ascii_MapsAllTenKeys()
    {
        foreach (var (key, ascii) in ExpectedIcons)
        {
            await Assert.That(PaletteIconMap.ToAscii(key)).IsEqualTo(ascii);
            await Assert.That(PaletteIconMap.Resolve(key)).IsEqualTo(ascii);
        }
    }

    [Test]
    public async Task Icons_Nerd_MapsAllTenKeys_Distinct()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (key, _) in ExpectedIcons)
        {
            string nerd = PaletteIconMap.ToNerdFont(key);
            await Assert.That(nerd.Length > 0).IsTrue();
            await Assert.That(PaletteIconMap.Resolve(key, useNerdFont: true)).IsEqualTo(nerd);
            seen.Add(nerd);
        }

        await Assert.That(seen.Count).IsEqualTo(10);
    }

    [Test]
    public async Task Icons_Unknown_PlainTextWithoutThrow()
    {
        await Assert.That(PaletteIconMap.Resolve(null)).IsEqualTo(string.Empty);
        await Assert.That(PaletteIconMap.Resolve(string.Empty)).IsEqualTo(string.Empty);
        await Assert.That(PaletteIconMap.Resolve("   ")).IsEqualTo(string.Empty);
        await Assert.That(PaletteIconMap.Resolve("NopeIcon")).IsEqualTo(string.Empty);
        await Assert.That(PaletteIconMap.Resolve("foldericon")).IsEqualTo(string.Empty);
        await Assert.That(PaletteIconMap.ToAscii("NopeIcon")).IsEqualTo(string.Empty);
        await Assert.That(PaletteIconMap.ToNerdFont("NopeIcon")).IsEqualTo(string.Empty);
        await Assert.That(PaletteIconMap.Resolve("NopeIcon", useNerdFont: true)).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task Fuzzy_Slash_StillWorks()
    {
        var palette = new CommandPaletteView();
        palette.Controller.Show(CommandPaletteCatalog.GetDefaultCatalog());
        PaletteKeys.Type(palette, "sess");

        await Assert.That(palette.State.Results.Any(r => r.Title == "/sessions")).IsTrue();

        var render = new CommandPaletteView();
        render.Controller.Show(CommandPaletteCatalog.GetDefaultCatalog());
        PaletteKeys.Type(render, "rend");

        await Assert.That(render.State.Results.Any(r => r.Title == "/renderer")).IsTrue();

        var alias = new CommandPaletteView();
        alias.Controller.Show(CommandPaletteCatalog.GetDefaultCatalog());
        PaletteKeys.Type(alias, "skil");

        await Assert.That(alias.State.Results.Any(r => r.Title == "/skills")).IsTrue();

        var quit = new CommandPaletteView();
        quit.Controller.Show(CommandPaletteCatalog.GetDefaultCatalog());
        PaletteKeys.Type(quit, "EXIT");

        await Assert.That(quit.State.Results.Any(r => r.Title == "/exit")).IsTrue();
    }

    [Test]
    public async Task Fuzzy_Builtin_StillWorks()
    {
        var palette = new CommandPaletteView();
        palette.Controller.Show(CommandPaletteCatalog.GetDefaultCatalog());
        PaletteKeys.Type(palette, "theme");

        await Assert.That(palette.State.Results.Any(r => r.Title.EndsWith("Toggle Theme", StringComparison.Ordinal))).IsTrue();

        var providers = new CommandPaletteView();
        providers.Controller.Show(CommandPaletteCatalog.GetDefaultCatalog());
        PaletteKeys.Type(providers, "provider");

        await Assert.That(providers.State.Results.Any(r => r.Title.EndsWith("Open Provider Browser", StringComparison.Ordinal))).IsTrue();
        await Assert.That(providers.State.Results.Any(r => r.Title == "/providers")).IsTrue();
    }

    /// <summary>
    /// #462 regression: the palette must never offer a command the dispatcher cannot run.
    /// <c>/tokens</c>, <c>/theme</c>, <c>/editor</c>, <c>/diff</c> and <c>/branch</c> were all
    /// offered here while resolving to "Unknown command".
    /// </summary>
    [Test]
    public async Task SlashCatalog_OffersNoCommandOutsideTheRegistry()
    {
        foreach (CommandItem item in CommandPaletteCatalog.SlashCatalog)
        {
            await Assert.That(SlashCommandCatalog.Find(item.Title)).IsNotNull()
                .Because($"the palette offers {item.Title}, which the CLI dispatcher cannot run.");
        }
    }

    /// <summary>
    /// The exact-lookup index must be keyed by the canonical name, so every registry
    /// entry resolves to its own palette item (#462: it was keyed by "/help" while
    /// lookups went through the catalog, so every FindSlash call missed).
    /// </summary>
    [Test]
    public async Task FindSlash_ResolvesEveryRegistryEntryByCanonicalName()
    {
        foreach (SlashCommandDefinition def in SlashCommandCatalog.All)
        {
            CommandItem? item = CommandPaletteCatalog.FindSlash(def.Name);

            await Assert.That(item).IsNotNull().Because($"the palette is missing /{def.Name}.");
            await Assert.That(item!.Id).IsEqualTo(def.Name);
            await Assert.That(item.Title).IsEqualTo(def.Invocation);
        }
    }

    [Test]
    public async Task Palette_ShowDefaultCatalog_ListsTwenty_WithNavigationAndCommit()
    {
        var palette = new CommandPaletteView();
        palette.Controller.ShowDefaultCatalog();

        await Assert.That(palette.State.Visible).IsTrue();
        await Assert.That(palette.State.Results.Length)
            .IsEqualTo(CommandPaletteCatalog.SlashCatalog.Count + 10);
        await Assert.That(palette.State.SelectedIndex).IsEqualTo(0);

        _ = palette.HandleKey(KeyEvent.Simple(KeyCode.Down));
        await Assert.That(palette.State.SelectedIndex).IsEqualTo(1);

        _ = palette.HandleKey(KeyEvent.Simple(KeyCode.Up));
        await Assert.That(palette.State.SelectedIndex).IsEqualTo(0);

        CommandItem? committed = null;
        palette.Controller.PushFrame(
            new PaletteFrame("Commands", "", palette.State.Results, PreserveOrder: true, ActionId: CommandPaletteActions.ExecuteItem),
            onCommitAsync: (item, _) =>
            {
                committed = item;
                palette.Controller.Hide();
                return Task.CompletedTask;
            });
        _ = palette.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        _ = await palette.Controller.ExecutePendingAsync(CancellationToken.None);

        await Assert.That(committed).IsNotNull();
        await Assert.That(palette.State.Visible).IsFalse();
    }

    [Test]
    public async Task Palette_Paint_WithCatalog_ShowsItemsAndHints()
    {
        var palette = new CommandPaletteView();
        palette.Controller.ShowDefaultCatalog();

        var buffer = TestRender.Buffer(60, 36);
        palette.Paint(buffer, new Rect(2, 1, 56, 32));
        string art = TestRender.Art(buffer);

        await Assert.That(art).Contains("/help");
        await Assert.That(art).Contains("Open Session");
        await Assert.That(art).Contains("esc close");
    }
}
