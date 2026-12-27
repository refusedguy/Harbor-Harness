using System.Text;
using Harbor.App.Cli.Repl.Commands;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.App.Panels;
using Harbor.Ui.App.Commands;
using Microsoft.Extensions.Logging;

using Harbor.Ui.App.State;
namespace Harbor.App.Cli.Repl;

/// <summary>
///     Command surface behind the CellForge REPL (G2 split of
///     <see cref="CellForgeReplRunner"/>, issue #174): the command palette,
///     slash-command palette, vim-mode toggle, leader-chord bindings and the
///     palette/info execution paths. Stateless service — all mutable state
///     stays on the runner and is reached through its internal accessors, so
///     the split moves code without moving behavior.
/// </summary>
internal sealed class ReplCommandHost(CellForgeReplRunner host)
{
    internal const string PanelItemPrefix = "panel:";

    // ── Command palette ────────────────────────────────────────────────────

    private static bool TryParsePanelItemId(string id, out string panelId)
    {
        if (id.StartsWith(PanelItemPrefix, StringComparison.Ordinal) && id.Length > PanelItemPrefix.Length)
        {
            panelId = id[PanelItemPrefix.Length..];
            return true;
        }

        panelId = string.Empty;
        return false;
    }

    private void AddAliases(CommandPaletteModel model, IReadOnlyList<string> aliases, string canonical)
    {
        foreach (string alias in aliases)
        {
            if (!string.IsNullOrWhiteSpace(alias))
            {
                model.AddAlias(alias, canonical);
            }
        }
    }

    private void AddAliases(IReadOnlyList<string> aliases, string canonical) =>
        AddAliases(host._palette.Model, aliases, canonical);

    /// <summary>
    /// Ctrl+P / command launcher surface: Workspace and App commands plus
    /// Panels section rows. Slash-only commands never appear here; panel rows
    /// carry live placement + open/closed status and the Space toggle hook.
    /// </summary>
    internal void OpenCommandPalette()
    {
        if (host.Panels.ShellPanelFocused)
        {
            host.Panels.ExitShellPanelFocus();
        }

        host._palette.Model.ClearAliases();
        host._palette.Model.PushFrame(new PaletteFrame(
            "Commands",
            "",
            BuildCommandPaletteItems(),
            OnCommitAsync: (item, frameCt) => ExecutePaletteItemAsync(item, frameCt),
            PreserveOrder: true));
    }

    internal IReadOnlyList<CommandItem> BuildCommandPaletteItems()
    {
        IReadOnlyList<PanelRow> panelRows = PanelRowCatalog.Rows(
            host.Panels.Registry, host._replStore.State, host.SettingsFlow.Current);
        var items = new List<CommandItem>(SlashCommandCatalog.All.Count + panelRows.Count);
        AddPalettePanelRows(items, panelRows);
        foreach (SlashCommandDefinition descriptor in SlashCommandCatalog.ForSurface(CommandSurface.Palette))
        {
            items.Add(new CommandItem(
                descriptor.Name,
                descriptor.DisplayTitle,
                descriptor.Description,
                descriptor.Shortcut ?? string.Empty,
                descriptor.Group));
            AddAliases(descriptor.Aliases, descriptor.Name);
        }

        return items;
    }

    private static void AddPalettePanelRows(List<CommandItem> items, IReadOnlyList<PanelRow> panelRows)
    {
        for (int i = 0; i < panelRows.Count; i++)
        {
            PanelRow row = panelRows[i];
            items.Add(new CommandItem(
                PanelItemPrefix + row.Id,
                row.Title,
                row.StatusText,
                row.Shortcut,
                "Panels"));
        }
    }

    /// <summary>
    /// <c>/</c> slash palette: Prompt and Session commands only, as
    /// <c>/name</c> with scope + description, no shortcut column. Compact
    /// anchored presentation above the composer.
    /// </summary>
    internal void OpenSlashPalette()
    {
        host._palette.Model.ClearAliases();
        var items = new List<CommandItem>(SlashCommandCatalog.All.Count);
        foreach (SlashCommandDefinition descriptor in SlashCommandCatalog.ForSurface(CommandSurface.Slash))
        {
            items.Add(new CommandItem(
                descriptor.Name,
                "/" + descriptor.Name,
                $"{descriptor.Scope} · {descriptor.Description}",
                string.Empty,
                string.Empty));
            AddAliases(descriptor.Aliases, descriptor.Name);
        }

        host._palette.Model.PushFrame(new PaletteFrame(
            "Commands",
            "slash",
            items,
            OnCommitAsync: (item, frameCt) => ExecutePaletteItemAsync(item, frameCt),
            PreserveOrder: true,
            Compact: true));
    }

    private bool TryResolvePanelId(string panelId, out string error)
    {
        if (host.Panels.Registry.Get(panelId) is null)
        {
            error = $"! panel '{panelId}' is not registered.";
            return false;
        }

        if (!host.SettingsFlow.Current.IsPanelEnabled(panelId))
        {
            error = $"! panel '{panelId}' is disabled (enable it in Settings → Panels).";
            return false;
        }

        error = string.Empty;
        return true;
    }

    private void OpenPanelRow(string panelId)
    {
        if (!TryResolvePanelId(panelId, out string error))
        {
            host.Bridge.AppendSystemLine(error);
            host._wake.Writer.TryWrite(null);
            return;
        }

        host.Panels.OpenShellPanel(panelId, toggle: false);
    }

    private void TogglePanelRow(string panelId)
    {
        if (!TryResolvePanelId(panelId, out string error))
        {
            host.Bridge.AppendSystemLine(error);
            host._wake.Writer.TryWrite(null);
            return;
        }

        host.Panels.OpenShellPanel(panelId, toggle: true);
    }

    /// <summary>
    /// Space on a focused panel row toggles its open/closed state without
    /// closing the palette. Only the unfiltered root palette consumes Space;
    /// with a query typed the character remains a filter keystroke.
    /// </summary>
    internal bool TryToggleSelectedPanelRow()
    {
        if (!host._palette.Model.Visible || host._palette.Model.IsCompact)
        {
            return false;
        }

        string breadcrumb = host._palette.Model.CurrentBreadcrumb;
        bool root = breadcrumb.Length == 0;
        bool panelsPicker = string.Equals(breadcrumb, "panels", StringComparison.Ordinal);
        if ((!root && !panelsPicker) || host._palette.Model.Query.Length != 0)
        {
            return false;
        }

        IReadOnlyList<CommandItem> results = host._palette.Model.Results;
        int index = host._palette.Model.SelectedIndex;
        if (index < 0 || index >= results.Count)
        {
            return false;
        }

        string panelId;
        if (root)
        {
            if (!TryParsePanelItemId(results[index].Id, out panelId))
            {
                return false;
            }
        }
        else
        {
            panelId = results[index].Id;
        }

        if (host.Panels.Registry.Get(panelId) is null)
        {
            return false;
        }

        TogglePanelRow(panelId);
        host._palette.Model.RefreshItems(root ? BuildCommandPaletteItems() : PanelsCommand.BuildItems(host));
        return true;
    }

    internal void ToggleVimMode()
    {
        if (host._composer.VimEnabled)
        {
            host._composer.SetVimEnabled(false);
            host._composer.ResetVim();
        }
        else
        {
            host._composer.SetVimEnabled(true);
        }

        host.Bridge.AppendSystemLine(host._composer.VimEnabled
            ? "vim: on — Esc = normal, i/a/A/I = insert"
            : "vim: off");
    }

    /// <summary>Sessions already checked for auto-titling (one check per session lifetime).</summary>
    /// <summary>Leader-chord bindings: scroll anchors, palette, vim, slash
    /// shortcuts, and quick-switch digits 1..9 (recent sessions, sprint UI-V2 P2.2).
    /// Scroll anchors are msg-bound (epic C): resolving them stages a store
    /// KeyInput the frame loop dispatches — the reducer owns the meaning.</summary>
    internal void BindLeaderKeys()
    {
        host._leader.Bind('g', VirtualizedChatTimeline.ScrollTopMsg(),
            () => host._wake.Writer.TryWrite(null));
        host._leader.Bind('b', VirtualizedChatTimeline.ScrollBottomMsg(),
            () => host._wake.Writer.TryWrite(null));
        host._leader.Bind('e', () => host._leaderSlash = "editor");
        host._leader.Bind('p', () => { OpenCommandPalette(); host._wake.Writer.TryWrite(null); });
        host._leader.Bind('v', () => { ToggleVimMode(); host._wake.Writer.TryWrite(null); });
        // Floating terminal pane (issue #1491): Ctrl+X t attaches the pane; the
        // same chord detaches through the dedicated router while it is focused.
        host._leader.Bind('t', () => { host.FloatingTerminal.Attach(); host._wake.Writer.TryWrite(null); });
        host._terminalLeader.Bind('t', () => { host.FloatingTerminal.Detach(); host._wake.Writer.TryWrite(null); });
        host._leader.Bind('h', () => host._leaderSlash = "help");
        host._leader.Bind('s', () => host._leaderSlash = "sessions");
        host._leader.Bind('m', () => host._leaderSlash = "model");
        host._leader.Bind('a', () => host._leaderSlash = "agent");
        host._leader.Bind('n', () => host._leaderSlash = "new");
        host._leader.Bind('q', () => { host.Overlays.QueuedDock.Open(); });
        host._leader.Bind('w', () => { host.Tabs.CloseFocusedTab(); host._wake.Writer.TryWrite(null); });
        host._leader.Bind('o', () => { host.Tabs.CloseOtherTabs(); host._wake.Writer.TryWrite(null); });
        foreach (char d in "123456789")
        {
            host._leader.Bind(d, () => host._quickSwitchChord = d);
        }
    }

    /// <summary>
    ///     Quick-switch slot resolution (<c>&lt;leader&gt;1..9</c>, sprint UI-V2
    ///     P2.2): loads the bound session from the store and rebinds the idle
    ///     agent to it. The timeline shows only new traffic from the switch on.
    /// </summary>
    internal async Task ExecuteInfoCommandAsync(string text, CancellationToken ct)
    {
        var captured = new List<string>();
        var writer = new Action<string>(s => captured.Add(s));

        try
        {
            var outcome = await host.Slashes.DispatchAsync(
                text,
                writer,
                prompt =>
                {
                    captured.Add($"{prompt} — interactive input unavailable in consoleex");
                    return Task.FromResult(string.Empty);
                },
                host.Agent, host.AgentRegistry, host.ConfigStore, host.AuthStore,
                host.ProviderRegistry, host.SessionModel).ConfigureAwait(false);

            if (outcome.ShouldQuit)
            {
                host._slashExitCode = outcome.ExitCode;
                host._quitRequested = true;
            }
        }
        catch (Exception ex)
        {
            captured.Add($"Error: {ex.Message}");
        }

        if (captured.Count == 0)
        {
            host._wake.Writer.TryWrite(null);
            return;
        }

        string cmd = text[1..].Split(' ', StringSplitOptions.RemoveEmptyEntries)[0];
        string formatted = FormatInfoBlock(cmd, captured);
        host.Bridge.AppendSystemLine(formatted);
        host._wake.Writer.TryWrite(null);
    }

    private static string FormatInfoBlock(string title, IReadOnlyList<string> lines)
    {
        var sb = new StringBuilder();
        sb.Append("┌─ ").Append(title).Append(' ');
        int pad = Math.Max(0, 56 - title.Length - 4);
        sb.Append('─', pad);
        sb.AppendLine("┐");
        foreach (var line in lines)
        {
            sb.Append("│ ").Append(line);
            int trail = Math.Max(0, 56 - line.Length - 2);
            if (trail > 0) sb.Append(' ', trail);
            sb.AppendLine(" │");
        }
        sb.Append("└").Append('─', 56).AppendLine("┘");
        return sb.ToString();
    }

    internal async Task ExecutePaletteItemAsync(CommandItem item, CancellationToken ct)
    {
        // A committed command starts from a closed palette; the command that
        // wants a follow-up frame (picker, input prompt) pushes it itself.
        host._palette.Model.Hide();

        if (TryParsePanelItemId(item.Id, out string panelId))
        {
            OpenPanelRow(panelId);
            return;
        }

        // GoF Command: single catalog lookup; uncatalogued ids fall through
        // to the slash-dispatcher fallback below. New command = new file +
        // Register, no switch edits (OCP).
        if (host._catalog.TryResolve(item.Id, out var cmd) && cmd is not null)
        {
            await cmd.ExecuteAsync(new TuiCommandContext(host, item.Id), ct).ConfigureAwait(false);
            return;
        }

        string slash = '/' + item.Id;
        try
        {
            SlashCommandOutcome outcome = await host.Slashes.DispatchAsync(
                slash,
                line => { host.Bridge.AppendSystemLine(line); host._wake.Writer.TryWrite(null); },
                prompt =>
                {
                    host.Bridge.AppendSystemLine($"{prompt} — интерактивный ввод недоступен в consoleex, используйте legacy TUI (/exit)");
                    host._wake.Writer.TryWrite(null);
                    return Task.FromResult(string.Empty);
                },
                host.Agent, host.AgentRegistry, host.ConfigStore, host.AuthStore,
                host.ProviderRegistry, host.SessionModel).ConfigureAwait(false);

            // #462: the slash palette now lists every registry entry, which
            // includes /exit. Mirror the composer submit path (PromptPipeline)
            // so committing it from the palette actually quits instead of
            // silently doing nothing. RequestQuit is an explicit ITuiCommandSurface
            // implementation, hence the interface-typed call.
            if (outcome.ShouldQuit)
            {
                ((ITuiCommandSurface)host).RequestQuit(outcome.ExitCode);
            }
        }
        catch (Exception ex)
        {
            ReplCommandHostLog.PaletteCommandFailed(host.Log, ex, item.Id);
            host.Bridge.AppendSystemLine($"! {ex.Message}");
            host._wake.Writer.TryWrite(null);
        }
    }
}

/// <summary>
///     SG9: BCL <c>[LoggerMessage]</c> delegates for <see cref="ReplCommandHost" />.
///     Templates, levels and operands are 1-to-1 with the former <c>LogX</c> calls.
/// </summary>
internal static partial class ReplCommandHostLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Error, Message = "Palette command /{Id} failed")]
    public static partial void PaletteCommandFailed(ILogger logger, Exception ex, string id);
}
