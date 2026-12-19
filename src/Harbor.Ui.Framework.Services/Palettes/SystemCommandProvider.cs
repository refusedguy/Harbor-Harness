using Harbor.Ui.Framework.Navigation;

namespace Harbor.Ui.Framework.Overlays;

// Steal/textual T4 (#1186): the system-command table is the single source
// CellForge's CommandPaletteCatalog projects from, so the builtin vocabulary
// cannot drift between the palette and a provider.

/// <summary>One system-command row (title/subtitle/icon for renderers, id for hosts).</summary>
/// <param name="Id">Commit id (overlay id or action slug).</param>
/// <param name="Title">Display title (without any icon prefix).</param>
/// <param name="Subtitle">One-line description.</param>
/// <param name="IconKey">Opaque renderer hint (e.g. <c>FolderIcon</c>); renderers map it to glyphs.</param>
/// <param name="Group">Palette section heading.</param>
public sealed record SystemCommandDef(string Id, string Title, string Subtitle, string IconKey, string Group);

/// <summary>The builtin command table projected into the CellForge palette.</summary>
public static class SystemCommandProvider
{
    /// <summary>Palette section for every system row.</summary>
    public const string GroupCommands = "Commands";

    /// <summary>
    /// The 10 system rows. Ids reuse <see cref="OverlayIds" /> constants where
    /// the row opens an overlay, matching the pinned CellForge catalog strings.
    /// </summary>
    public static readonly IReadOnlyList<SystemCommandDef> Defaults =
    [
        new(OverlayIds.SessionsFlyout, "Open Session", "Open an existing chat session", "FolderIcon", GroupCommands),
        new("new-session", "New Session", "Start a fresh chat session", "PlusIcon", GroupCommands),
        new("branch-session", "Branch Session", "Branch the current session at the selected message", "BranchIcon", GroupCommands),
        new("toggle-theme", "Toggle Theme", "Switch between dark and light", "ThemeIcon", GroupCommands),
        new("open-code-editor", "Open Code Editor", "Open the built-in code editor", "CodeIcon", GroupCommands),
        new(OverlayIds.Diff, "Open Diff View", "Open the diff viewer", "DiffIcon", GroupCommands),
        new(OverlayIds.TokenUsage, "Open Token Usage", "Show per-session token usage and cost", "ChartIcon", GroupCommands),
        new(OverlayIds.Settings, "Open Settings", "Configure providers, theme, fonts", "SettingsIcon", GroupCommands),
        new(OverlayIds.ProviderBrowser, "Open Provider Browser", "Browse and configure LLM providers", "ProviderIcon", GroupCommands),
        new("quit", "Quit", "Exit Harbor", "QuitIcon", GroupCommands),
    ];
}
