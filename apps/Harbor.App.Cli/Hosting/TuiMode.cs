using System.Collections.Frozen;
using System.Text.Json;
using Harbor.Abstractions.Env;
using Harbor.Abstractions.Filesystem;
using Harbor.App.Cli.Commands;
using Harbor.Application.Configuration;
using Harbor.Hosting;
using Harbor.Ui.Framework.Diagnostics;
namespace Harbor.App.Cli.Hosting;
/// <summary>
///     Resolves the active TUI renderer id from <c>HARBOR_TUI</c> /
///     <c>CliConfig.DefaultTuiRenderer</c> / <c>HarborConfig.Ui.Tui</c>, and
///     classifies it as interactive (takes over the alt-screen buffer — console
///     logging must be suppressed) vs non-interactive (writes to the regular
///     console — logging stays on).
/// </summary>
/// <remarks>
///     <para>
///         <b>Interactive renderers</b> are derived from the compiled
///         <see cref="TuiBackendRegistry" />: every backend except the
///         line-oriented <c>plain</c> and <c>ansi</c> writers owns the screen, so
///         its console provider is removed and a
///         <see cref="DiagnosticsPanelLoggerProvider" /> is added instead — log
///         entries surface inside the TUI via F12. An id that is not compiled
///         into the registry is not interactive (the registry's fallback rule
///         decides what actually renders).
///     </para>
///     <para>
///         <b>Non-interactive renderers</b>: <c>plain</c>, <c>ansi</c>. These
///         write to the regular console, so logging stays where the user can see
///         it inline.
///     </para>
///     <para>
///         <b>One-shot commands</b> (<c>harbor ask &lt;prompt&gt;</c>,
///         <c>harbor providers</c>, …) are always non-interactive regardless of
///         <c>HARBOR_TUI</c> — they print results and exit.
///     </para>
/// </remarks>
internal static class TuiMode
{
    private static readonly FrozenDictionary<string, ITuiRendererFactory> CompiledBackends =
        TuiBackendRegistry.Build();

    private static readonly string[] NonInteractiveBackendIds = ["plain", "ansi"];

    private static readonly string[] PreferredPickerOrder = [CellForgeId, "plain", "ansi"];

    /// <summary>The canonical CellForge renderer id (<c>HARBOR_TUI=cellforge</c>, <c>tui: "cellforge"</c>).</summary>
    public const string CellForgeId = "cellforge";

    /// <summary>
    ///     Legacy renderer id kept as an alias: <c>HARBOR_TUI=consoleex</c> /
    ///     <c>tui: "consoleex"</c> keep selecting CellForge after the
    ///     renderer-unification rename (project is now Harbor.Tui.CellForge).
    /// </summary>
    public const string LegacyConsoleExId = "consoleex";

    /// <summary>True for both the canonical <c>cellforge</c> id and the legacy <c>consoleex</c> alias.</summary>
    public static bool IsCellForgeId(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && (value.Equals(CellForgeId, StringComparison.OrdinalIgnoreCase)
            || value.Equals(LegacyConsoleExId, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    ///     True when this process is a headless IPC server (<c>harbor serve</c> /
    ///     the systemd unit). Such a host never renders a TUI, so the CLI skips
    ///     the CellForge and renderer graphs entirely.
    /// </summary>
    public static bool IsServerMode() =>
        string.Equals(
            HarborEnv.Get(HarborEnv.Mode)?.Trim(), "ipc-server", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    ///     Returns <see langword="true" /> when the CLI is going to enter an
    ///     interactive TUI session that owns the screen (and therefore console
    ///     logging must be suppressed to avoid corrupting the rendered frame).
    /// </summary>
    /// <remarks>
    ///     The decision mirrors <see cref="Program.Main" />: when no subcommand
    ///     is supplied (or an unknown one falls back to interactive mode), AND
    ///     the resolved TUI is interactive, this returns <see langword="true" />.
    ///     One-shot commands (<c>ask</c>, <c>providers</c>, <c>sessions</c>, …)
    ///     always return <see langword="false" /> regardless of <c>HARBOR_TUI</c>.
    /// </remarks>
    public static bool WillEnterInteractiveTui(string[] args) =>
        WillEnterInteractiveTui(args, IsInteractiveTerminal());

    internal static bool WillEnterInteractiveTui(string[] args, bool interactiveTerminal)
    {
        // Server mode (HARBOR_MODE=ipc-server: `harbor serve`, the systemd
        // unit) never enters a TUI, whatever the args look like. Without this
        // guard a bare invocation under ipc-server classified as interactive
        // and logging setup attached the in-TUI diagnostics panel to a daemon.
        if (IsServerMode())
            return false;

        if (!IsInteractiveCommand(args))
            return false;
        string[] commandArgs = CliArgs.StripLogArgs(args);
        if (commandArgs.Length > 0
            && CliVerbCatalog.TryResolve(commandArgs[0], out CliVerb verb)
            && string.Equals(verb.Name, "attach", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        string resolvedTuiId = ResolveTuiId();
        if (!IsInteractiveTuiId(resolvedTuiId))
            return false;
        if (IsCellForgeId(resolvedTuiId) && !IsCellForgeSelected(interactiveTerminal))
            return false;
        return true;
    }

    /// <summary>True when the resolved TUI id owns the alternate screen buffer.</summary>
    public static bool IsInteractiveTuiId(string tuiId)
    {
        if (string.IsNullOrWhiteSpace(tuiId))
            return false;
        string trimmed = tuiId.Trim();
        if (!CompiledBackends.ContainsKey(trimmed))
            return false;
        ITuiRendererFactory factory = CompiledBackends[trimmed];
        foreach (string nonInteractive in NonInteractiveBackendIds)
        {
            if (string.Equals(factory.BackendId, nonInteractive, StringComparison.OrdinalIgnoreCase))
                return false;
        }
        return true;
    }

    /// <summary>
    ///     Canonical backend ids available in this build, derived from
    ///     <see cref="TuiBackendRegistry.Build()" /> — the same registry the
    ///     runtime swap table uses. Aliases (such as <c>consoleex</c>) are input
    ///     spellings only and never listed; CellForge first, then the line
    ///     backends, then any additional compiled-in backend in registry order.
    /// </summary>
    public static IReadOnlyList<string> GetSelectableBackendIds()
    {
        var ids = new List<string>();
        foreach (string preferred in PreferredPickerOrder)
        {
            if (CompiledBackends.ContainsKey(preferred) && !ids.Contains(preferred, StringComparer.OrdinalIgnoreCase))
                ids.Add(preferred);
        }
        foreach (ITuiRendererFactory factory in CompiledBackends.Values)
        {
            if (!ids.Contains(factory.BackendId, StringComparer.OrdinalIgnoreCase))
                ids.Add(factory.BackendId);
        }
        return ids;
    }

    /// <summary>
    ///     Resolve a raw id or alias to the compiled backend's canonical id, or
    ///     <see langword="null" /> when the id is not compiled into this build.
    ///     <c>consoleex</c> therefore resolves to <c>cellforge</c>.
    /// </summary>
    public static string? CanonicalBackendIdOrNull(string? rawId)
    {
        if (string.IsNullOrWhiteSpace(rawId))
            return null;
        string trimmed = rawId.Trim();
        return CompiledBackends.ContainsKey(trimmed)
            ? CompiledBackends[trimmed].BackendId
            : null;
    }

    /// <summary>
    ///     Canonical id for a raw id or alias; an unknown id is returned trimmed
    ///     unchanged so the backend registry's single fallback rule logs it.
    /// </summary>
    public static string CanonicalizeTuiId(string rawId) =>
        CanonicalBackendIdOrNull(rawId) ?? rawId.Trim();

    /// <summary>
    ///     Resolve the TUI id from <c>HARBOR_TUI</c>, the persisted
    ///     <c>CliConfig.DefaultTuiRenderer</c>, or <c>HarborConfig.Ui.Tui</c>
    ///     (written by <c>/tui</c>). Every compiled backend id is honored, and
    ///     the legacy <c>consoleex</c> alias resolves to canonical
    ///     <c>cellforge</c>. When no source selects a compiled backend, falls
    ///     back to CellForge (the interactive TTY default). Marked explicit
    ///     <c>plain</c>/<c>ansi</c> selections (or <c>HARBOR_TUI</c>) still win,
    ///     unmarked legacy line defaults migrate to CellForge, and the runtime
    ///     raw-mode probe falls back to the line REPL on a non-TTY.
    /// </summary>
    public static string ResolveTuiId() =>
        TryResolveExplicitTui(out string id) ? id : CellForgeId;

    private static bool TryResolveExplicitTui(out string id)
    {
        string envTui = HarborEnv.Get(HarborEnv.Tui) ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(envTui))
        {
            id = CanonicalizeTuiId(envTui);
            return true;
        }

        // Best-effort read of the persisted CliConfig — a missing or unreadable
        // file falls through to the default. We deliberately do NOT throw here:
        // the host-build path also reads CliConfig and tolerates the same failure
        // modes, so logging setup must be at least as permissive.
        string? configTui = TryReadDefaultTuiFromConfig();
        if (!string.IsNullOrWhiteSpace(configTui) && !string.Equals(configTui, "auto", StringComparison.OrdinalIgnoreCase))
        {
            id = CanonicalizeTuiId(configTui!);
            return true;
        }

        // CE-4: HarborConfig (~/.harbor/config.json) persists the `/tui`
        // selection under `tui`. Honor every compiled backend id there, not
        // just the CellForge alias pair, so a selected plain/ansi backend
        // survives restart. Legacy builds wrote the old default "ansi" (or
        // "plain") on every save without recording a choice; an unmarked
        // line-mode value is migrated to the interactive default, while a
        // marked selection (`tuiExplicit: true`) still wins. Unknown ids
        // fall through to the default below (the backend registry owns the
        // fallback warning).
        (string? harborConfigTui, bool harborConfigTuiExplicit) = TryReadHarborConfigTuiSelection();
        if (!string.IsNullOrWhiteSpace(harborConfigTui)
            && (harborConfigTuiExplicit || !PresentationConfig.IsLegacyLineDefaultTui(harborConfigTui))
            && CanonicalBackendIdOrNull(harborConfigTui) is { } canonicalConfigTui)
        {
            id = canonicalConfigTui;
            return true;
        }

        id = CellForgeId;
        return false;
    }

    /// <summary>
    ///     True when both stdin and stdout are an attached terminal, the
    ///     condition under which the default renderer is CellForge.
    /// </summary>
    private static bool IsInteractiveTerminal() =>
        !Console.IsInputRedirected && !Console.IsOutputRedirected;

    /// <summary>
    ///     Returns <see langword="true" /> for CLI invocations that end up in
    ///     <see cref="Repl.ReplRunner.RunInteractiveAsync" /> — i.e. no
    ///     subcommand, or an unknown subcommand that falls back to interactive
    ///     mode.
    /// </summary>
    internal static bool IsInteractiveCommand(string[] args)
    {
        if (args is null || args.Length == 0)
            return true;

        // Global log flags are not the command; strip them before classifying.
        string[] commandArgs = CliArgs.StripLogArgs(args);
        if (commandArgs.Length == 0)
            return true;

        string first = commandArgs[0];
        if (CliVerbCatalog.TryResolve(first, out CliVerb verb))
            return !verb.OneShot;

        // An unknown command or unknown leading flag falls back to interactive.
        return true;
    }

    /// <summary>
    ///     Best-effort read of <c>tui</c> and its <c>tuiExplicit</c> marker
    ///     directly from <c>~/.harbor/config.json</c>. Returns
    ///     <see langword="null" />/<see langword="false" /> if the file is
    ///     missing or unreadable. Mirrors
    ///     <see cref="TryReadDefaultTuiFromConfig" />: pre-DI, never throws.
    /// </summary>
    private static (string? Tui, bool Explicit) TryReadHarborConfigTuiSelection()
    {
        try
        {
            string path = Path.Combine(HarborPaths.GetHarborHome(), "config.json");
            if (!File.Exists(path))
                return (null, false);
            string json = File.ReadAllText(path);
            using var doc = JsonDocument.Parse(json);
            string? tui = doc.RootElement.TryGetProperty("tui", out var el)
                          && el.ValueKind == JsonValueKind.String
                ? el.GetString()
                : null;
            bool isExplicit = doc.RootElement.TryGetProperty("tuiExplicit", out var explicitEl)
                              && explicitEl.ValueKind == JsonValueKind.True;
            return (tui, isExplicit);
        }
        catch
        {
            // Best-effort — never block logging setup on a config-read failure.
            return (null, false);
        }
    }

    /// <summary>
    ///     Returns <see langword="true" /> when the CellForge renderer should
    ///     serve the interactive REPL. Selection sources (first match wins):
    ///     <c>HARBOR_TUI=cellforge|consoleex</c>, then <c>tui: "cellforge|consoleex"</c> in
    ///     <c>~/.harbor/config.json</c>. The caller additionally gates on
    ///     <c>ui.consoleEx.enabled</c> (legacy JSON key kept for compatibility).
    ///     CellForge is not gated by <c>HARBOR_WITH_SPECTRE_TUI</c> — it lives
    ///     in <c>src/Harbor.Tui.CellForge</c> and is always compiled in.
    /// </summary>
    public static bool IsCellForgeSelected() => IsCellForgeSelected(IsInteractiveTerminal());

    internal static bool IsCellForgeSelected(bool interactiveTerminal)
    {
        if (TryResolveExplicitTui(out string selected))
            return IsCellForgeId(selected);
        return interactiveTerminal;
    }

    /// <summary>
    ///     Opt-out variable for CellForge raw mode on Windows (issue #1249,
    ///     bring-up slice 2). Slices 1 used this same name as an OPT-IN
    ///     (<c>=1</c> enabled a bring-up controller that was not the default);
    ///     slice 2 makes the Win32 controller the Windows default and flips the
    ///     variable to an opt-OUT — <c>HARBOR_CELLFORGE_WINDOWS=0</c> (or
    ///     <c>false</c>, case-insensitive) keeps the legacy renderer on Windows.
    ///     Every other value, unset included, runs CellForge there.
    /// </summary>
    /// <remarks>
    ///     The flip is deliberately in place rather than under a new name: no
    ///     value a user can have set changes meaning in the direction that
    ///     surprises them (<c>1</c> meant CellForge and still does, <c>0</c>
    ///     meant legacy and still does), and the only state that moves is the
    ///     one the issue asks to move — the unset default.
    /// </remarks>
    public const string WindowsCellForgeOptOutVariable = HarborEnv.CellForgeWindows;

    /// <summary>
    ///     True when the Windows opt-out above is set. Platform-independent
    ///     parsing — the OS half of the gate lives in
    ///     <see cref="IsCellForgeBlocked" />.
    /// </summary>
    public static bool IsWindowsCellForgeOptedOut()
    {
        string? raw = HarborEnv.Get(WindowsCellForgeOptOutVariable)?.Trim();
        return string.Equals(raw, "0", StringComparison.OrdinalIgnoreCase)
            || string.Equals(raw, "false", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    ///     Opt-in variable for the legacy first-run path (issue #1248, slice 2):
    ///     <c>HARBOR_LEGACY_SETUP=1</c> (or <c>true</c>, case-insensitive — the
    ///     same shape as <c>HARBOR_CELLFORGE_WINDOWS</c>). Without it, a
    ///     first run (<c>config.Onboarded == false</c>) enters CellForge with
    ///     the setup overlay up; with it, the run diverts to the legacy
    ///     line-reader wizard exactly as before slice 2.
    /// </summary>
    public const string LegacySetupOptInVariable = HarborEnv.LegacySetup;

    /// <summary>
    ///     True when the legacy first-run path above is requested.
    ///     Platform-independent parsing — the caller owns the rest of the gate.
    /// </summary>
    public static bool IsLegacySetupRequested()
    {
        string? raw = HarborEnv.Get(LegacySetupOptInVariable)?.Trim();
        return string.Equals(raw, "1", StringComparison.OrdinalIgnoreCase)
            || string.Equals(raw, "true", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    ///     Whether CellForge must stay off the named platform. Pure in the
    ///     platform bit so the rule — Windows by default, opt-out on request,
    ///     never blocked elsewhere — is testable on every OS the CI matrix
    ///     runs. Checked by <c>ReplRunner.RunCellForgeAsync</c> before the
    ///     raw-mode probe: a blocked run returns a failure the caller already
    ///     turns into the logged legacy fallback.
    /// </summary>
    public static bool IsCellForgeBlocked(bool platformIsWindows) =>
        platformIsWindows && IsWindowsCellForgeOptedOut();

    /// <summary>
    ///     <see cref="IsCellForgeBlocked" /> for the platform this process runs on.
    ///     Off Windows the platform raw-mode controller is established (Windows
    ///     and Unix alike — see <c>TerminalModeControllers</c>), so the gate
    ///     never fires there.
    /// </summary>
    public static bool IsCellForgeBlockedOnThisOs() =>
        IsCellForgeBlocked(OperatingSystem.IsWindows());

    /// <summary>
    ///     The first-run gate (issue #1248, slice 2): CellForge serves the run
    ///     when it is selected and enabled; <c>onboarded == false</c> no longer
    ///     diverts to legacy by itself — the setup overlay (slice 1) is the
    ///     entry point, and legacy survives only behind
    ///     <see cref="LegacySetupOptInVariable" />.
    /// </summary>
    /// <param name="uiCellForgeEnabled"><c>ui.consoleEx.enabled</c> (the kill-switch).</param>
    /// <param name="onboarded"><c>config.Onboarded</c>.</param>
    public static bool ShouldEnterCellForge(bool uiCellForgeEnabled, bool onboarded) =>
        IsCellForgeSelected()
        && uiCellForgeEnabled
        && (onboarded || !IsLegacySetupRequested());

    /// <summary>
    ///     Best-effort read of <c>CliConfig.DefaultTuiRenderer</c> directly from
    ///     <c>~/.harbor/cli.json</c>. Returns <see langword="null" /> if the file
    ///     is missing or unreadable. We deliberately avoid the full
    ///     <c>JsonAppConfigStore&lt;CliConfig&gt;</c> pipeline here because the
    ///     logging builder runs before DI exists — and we want to know whether to
    ///     attach a console logger before the host is built.
    /// </summary>
    private static string? TryReadDefaultTuiFromConfig()
    {
        try
        {
            string path = Path.Combine(HarborPaths.GetHarborHome(), "cli.json");
            if (!File.Exists(path))
                return null;
            string json = File.ReadAllText(path);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("defaultTuiRenderer", out var el)
                && el.ValueKind == JsonValueKind.String)
            {
                return el.GetString();
            }
            return null;
        }
        catch
        {
            // Best-effort — never block logging setup on a config-read failure.
            return null;
        }
    }
}

/// <summary>
///     Process-wide owner of the shared <see cref="InMemoryDiagnosticsPanel" />.
///     Both <c>Program.Main</c> (which builds a tiny logger factory for
///     one-shot commands) and <c>HostBuilder.Build</c> (which builds the full
///     host) call <see cref="Initialize" /> to obtain the same singleton, so
///     every log line — from the very first line of <c>Main</c> to the last line
///     emitted during host disposal — can flow into the in-TUI diagnostics panel
///     when an interactive TUI is active.
/// </summary>
/// <remarks>
///     <para>
///         <b>Why a singleton:</b> the file logger is shared via
///         <see cref="Logging.HarborLogManager" /> for the same reason — having
///         one IDiagnosticsPanel means the F12 panel shows entries from every
///         logger (Program.cs's factory + the host's factory + any plugin
///         factory), in arrival order.
///     </para>
///     <para>
///         <b>Null when not interactive:</b> when the CLI runs a one-shot
///         command (or a non-interactive TUI like <c>plain</c>/<c>ansi</c>),
///         <see cref="Current" /> stays <see langword="null" /> and
///         <see cref="Initialize" /> is a no-op. In that mode the console logger
///         stays attached and no diagnostics panel is rendered.
///     </para>
/// </remarks>
internal static class DiagnosticsSink
{
    private static readonly object InitLock = new();

    /// <summary>
    ///     The shared panel, or <see langword="null" /> when no interactive TUI
    ///     is active (one-shot command, plain/ansi TUI).
    /// </summary>
    public static InMemoryDiagnosticsPanel? Current
    {
        get;
        private set;
    }

    /// <summary>
    ///     Create (or reuse) the shared <see cref="InMemoryDiagnosticsPanel" />.
    ///     Subsequent calls return the already-initialized instance. Safe to
    ///     call from any thread.
    /// </summary>
    public static InMemoryDiagnosticsPanel Initialize()
    {
        lock (InitLock)
        {
            Current ??= new InMemoryDiagnosticsPanel();
            return Current;
        }
    }

}
