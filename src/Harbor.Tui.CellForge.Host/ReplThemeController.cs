using Harbor.Abstractions.Env;
using Harbor.Abstractions.Filesystem;
using Harbor.DesignSystem;
using Harbor.Tui.CellForge.Capabilities;
using Harbor.Tui.CellForge.Input;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.Projection;
using DsProbe = Harbor.DesignSystem.TerminalBackgroundProbe;
using DsRgb = Harbor.Ui.Framework.Projection.RgbColor;

namespace Harbor.Tui.CellForge.Host;

/// <summary>
///     Owns the CellForge REPL's theme sources: the custom JSON theme file and
///     themes directory watchers, the applied-file flag that stands OSC 11
///     auto-detect down, and the live-reload line drained by the frame loop.
/// </summary>
internal sealed class ReplThemeController(CellForgeReplRunner host)
{
    private ThemeFileWatcher? _themeWatcher;
    private IReplThemeDirectoryWatcher? _themeDirectoryWatcher;
    private bool _themeFileApplied;
    private volatile string? _themeReloadLine;

    /// <summary>
    ///     Custom JSON theme with live-reload (sprint UI-V2 P3.2): the file
    ///     applies once at startup, later edits flow through the watcher's
    ///     poll timer (parse failures keep the last applied theme). Path:
    ///     <c>HARBOR_THEME_FILE</c>, else <c>~/.harbor/theme.json</c> when present.
    /// </summary>
    // TODO(principles)[DIP]: the READ half now goes through IThemeStore (#668),
    // so the apply/watch roles are the only ones still wired directly. Routing
    // those needs IThemeService in DI, and Watch still swallows errors and
    // ThemeJsonApplied carries string.Empty, so direct wiring keeps behavior.
    internal void ArmWatcher()
    {
        string path = HarborEnv.Get(HarborEnv.ThemeFile)
                      ?? Path.Combine(HarborPaths.GetHarborHome(), "theme.json");
        if (host.Ports.Theme.FileExists(path))
        {
            ArmFile(path);
            return;
        }

        // #622: no explicit theme file, so the themes DIRECTORY is the axis. This
        // is the half of the theme extension point that was unreachable from any
        // product: `ThemeStore` and `ThemeDirectoryWatcher` existed, were
        // documented in docs/UI_AND_DESIGN.md as a live marketplace, and nothing
        // outside their own test file ever constructed them. A user who followed
        // the documentation — drop a .json into ~/.harbor/themes/ — got no theme,
        // which is what makes an additive axis read as a frozen one.
        ArmDirectory();
    }

    /// <summary>
    ///     #622 — arm the themes directory (<c>~/.harbor/themes</c>, override with
    ///     <c>HARBOR_THEMES_DIR</c>) so a theme is added by dropping a file into
    ///     it. This is the whole point of #622's carve-out from the #555 freeze: the
    ///     theme axis is DATA, so adding one must edit no code. (The freeze itself
    ///     was lifted on 2026-10-20; what #622 carved out is a new theme SOURCE,
    ///     which is still a new axis and a decision of its own.)
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         <c>Poll()</c> is called once synchronously rather than waiting for
    ///         the watcher's first 500 ms tick. The OSC 11 auto-detect is in flight
    ///         at this point and stands down only via <c>_themeFileApplied</c>, so
    ///         the applied theme has to be installed before the response can land —
    ///         the same ordering the single-file arm above relies on. The initial
    ///         poll records the directory's stamps, so the timer's first tick finds
    ///         nothing changed and does not re-apply.
    ///     </para>
    ///     <para>
    ///         <b>Which theme wins.</b> <c>Poll</c> applies every parseable
    ///         <c>*.json</c> in name order, so with several files present the last
    ///         one alphabetically is the effective theme. That ordering is
    ///         <see cref="ThemeDirectoryWatcher" />'s own existing contract, not a
    ///         choice made here: the alternative was to re-derive a selection rule
    ///         in the REPL and hold two answers to one question. A user who wants
    ///         a specific theme names it — one file, or <c>HARBOR_THEME_FILE</c>,
    ///         which takes the branch above.
    ///     </para>
    /// </remarks>
    private void ArmDirectory()
    {
        IThemeStore store = host.Ports.Theme.CreateStore();
        string directory = host.Ports.Theme.ThemesDirectory;
        if (!host.Ports.Theme.DirectoryExists(directory))
        {
            return;
        }

        _themeDirectoryWatcher = host.Ports.Theme.WatchDirectory(
            directory,
            store,
            onApplied: theme =>
            {
                _themeReloadLine = $"theme: live-reload → {theme.Name}";
                host._wake.Writer.TryWrite(null);
            },
            onError: error =>
            {
                _themeReloadLine = "! theme: " + error;
                host._wake.Writer.TryWrite(null);
            });

        _themeDirectoryWatcher.Poll();

        // Stands the OSC 11 auto-detect down exactly as the single-file arm does:
        // a theme the user placed wins over a theme the terminal guessed.
        if (_themeDirectoryWatcher.LastApplied is { } applied)
        {
            _themeFileApplied = true;
            host.Bridge.AppendSystemLine(
                $"theme: {applied.Name} ({directory})");
        }
    }

    private void ArmFile(string path)
    {
        _themeFileApplied = true;

        IThemeStore store = host.Ports.Theme.CreateStore();
        ThemeParseResult initial = store.LoadFile(path);
        if (initial.IsSuccess)
        {
            TerminalColorPalette.Apply(initial.Theme);
            host.Bridge.AppendSystemLine($"theme: {initial.Theme.Name} ({path})");
        }

        _themeWatcher = new ThemeFileWatcher(
            path,
            store,
            onApplied: theme =>
            {
                _themeReloadLine = $"theme: live-reload → {theme.Name}";
                host._wake.Writer.TryWrite(null);
            },
            onError: error =>
            {
                _themeReloadLine = "! theme: " + error;
                host._wake.Writer.TryWrite(null);
            });
    }

    /// <summary>OSC 11 auto-theme (sprint UI-V2 P3.3): bright terminal
    /// background → HarborLight, dark → HarborDark. Runs before any custom
    /// theme file applies, so an explicit theme always wins.</summary>
    internal void ApplyAutoTheme(CapabilityEvent report)
    {
        if (_themeFileApplied || host.SettingsFlow.ThemePaletteApplied)
        {
            return; // custom JSON or an explicit settings theme owns the palette
        }

        var background = new DsRgb(
            (byte)Math.Clamp(report.Red, 0, 255),
            (byte)Math.Clamp(report.Green, 0, 255),
            (byte)Math.Clamp(report.Blue, 0, 255));
        var theme = DsProbe.RelativeLuminance(background)
                    >= DsProbe.LightLuminanceThreshold
            ? HarborTheme.HarborLight
            : HarborTheme.HarborDark;
        TerminalColorPalette.Apply(theme);
    }

    internal string? TakeReloadLine()
    {
        string? line = _themeReloadLine;
        _themeReloadLine = null;
        return line;
    }

    internal void Dispose()
    {
        _themeWatcher?.Dispose();
        _themeDirectoryWatcher?.Dispose();
    }
}
