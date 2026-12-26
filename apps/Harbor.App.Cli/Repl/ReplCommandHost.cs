using System.Text;
using Harbor.App.Cli.Repl.Commands;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.Panels;
using Harbor.Ui.Framework.State;
using Microsoft.Extensions.Logging;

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

    private void AddAliases(CommandPaletteView palette, IReadOnlyList<string> aliases, string canonical)
    {
        foreach (string alias in aliases)
        {
            if (!string.IsNullOrWhiteSpace(alias))
            {
                palette.AddAlias(alias, canonical);
            }
        }
    }

    private void AddAliases(IReadOnlyList<string> aliases, string canonical) =>
        AddAliases(host._palette, aliases, canonical);

    /// <summary>
    /// Ctrl+P / command launcher surface: Workspace and App commands plus
    /// Panels section rows. Slash-only commands never appear here; panel rows
    /// carry live placement + open/closed status and the Space toggle hook.
    /// </summary>
    internal void OpenCommandPalette()
    {
        if (host.ShellPanelFocused)
        {
            host.ExitShellPanelFocus();
        }

        host._palette.ClearAliases();
        host._palette.PushFrame(new PaletteFrame(
            "Commands",
            "",
            BuildCommandPaletteItems(),
            OnCommitAsync: (item, frameCt) => ExecutePaletteItemAsync(item, frameCt),
            PreserveOrder: true));
    }

    internal IReadOnlyList<CommandItem> BuildCommandPaletteItems()
    {
        IReadOnlyList<PanelRow> panelRows = PanelRowCatalog.Rows(
            host.Panels.Registry, host._replStore.State, host.CurrentUiSettings);
        var items = new List<CommandItem>(ReplCommandRegistry.All.Count + panelRows.Count);
        AddPalettePanelRows(items, panelRows);
        foreach (ReplCommandDescriptor descriptor in ReplCommandRegistry.ForSurface(ReplCommandRegistry.PaletteSurface))
        {
            items.Add(new CommandItem(
                descriptor.Id,
                descriptor.Title,
                descriptor.Description,
                descriptor.Shortcut ?? string.Empty,
                descriptor.Group));
            AddAliases(descriptor.Aliases, descriptor.Id);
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
        host._palette.ClearAliases();
        var items = new List<CommandItem>(ReplCommandRegistry.All.Count);
        foreach (ReplCommandDescriptor descriptor in ReplCommandRegistry.ForSurface(ReplCommandRegistry.SlashSurface))
        {
            items.Add(new CommandItem(
                descriptor.Id,
                "/" + descriptor.Id,
                $"{descriptor.Scope} · {descriptor.Description}",
                string.Empty,
                string.Empty));
            AddAliases(descriptor.Aliases, descriptor.Id);
        }

        host._palette.PushFrame(new PaletteFrame(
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

        if (!host.CurrentUiSettings.IsPanelEnabled(panelId))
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

        bool wasHidden = !host._replStore.State.Ui.PanelStates.TryGetValue(panelId, out TuiPanelState state)
            || state == TuiPanelState.Hidden;
        if (wasHidden)
        {
            host._replStore.Dispatch(new AppMsg.TogglePanel(panelId));
        }

        host._replStore.Dispatch(new AppMsg.FocusPanel(panelId));
        _ = host.TryFocusShellPanel();
        host._wake.Writer.TryWrite(null);
    }

    private void TogglePanelRow(string panelId)
    {
        if (!TryResolvePanelId(panelId, out string error))
        {
            host.Bridge.AppendSystemLine(error);
            host._wake.Writer.TryWrite(null);
            return;
        }

        bool wasHidden = !host._replStore.State.Ui.PanelStates.TryGetValue(panelId, out TuiPanelState state)
            || state == TuiPanelState.Hidden;
        host._replStore.Dispatch(new AppMsg.TogglePanel(panelId));
        if (wasHidden)
        {
            host._replStore.Dispatch(new AppMsg.FocusPanel(panelId));
        }

        host._wake.Writer.TryWrite(null);
    }

    /// <summary>
    /// Space on a focused panel row toggles its open/closed state without
    /// closing the palette. Only the unfiltered root palette consumes Space;
    /// with a query typed the character remains a filter keystroke.
    /// </summary>
    internal bool TryToggleSelectedPanelRow()
    {
        if (!host._palette.Visible || host._palette.IsCompact)
        {
            return false;
        }

        string breadcrumb = host._palette.CurrentBreadcrumb;
        bool root = breadcrumb.Length == 0;
        bool panelsPicker = string.Equals(breadcrumb, "panels", StringComparison.Ordinal);
        if ((!root && !panelsPicker) || host._palette.Query.Length != 0)
        {
            return false;
        }

        IReadOnlyList<CommandItem> results = host._palette.Results;
        int index = host._palette.SelectedIndex;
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
        host._palette.RefreshItems(root ? BuildCommandPaletteItems() : PanelsCommand.BuildItems(host));
        return true;
    }

    internal void ToggleVimMode()
    {
        if (host._vim.Enabled)
        {
            host._vim.Enabled = false;
            host._vim.Reset();
        }
        else
        {
            host._vim.Enabled = true;
        }

        host.Bridge.AppendSystemLine(host._vim.Enabled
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
        host._leader.Bind('q', () => { host.OpenQueuedDock(); });
        host._leader.Bind('w', () => { host.CloseFocusedTab(); host._wake.Writer.TryWrite(null); });
        host._leader.Bind('o', () => { host.CloseOtherTabs(); host._wake.Writer.TryWrite(null); });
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
            var outcome = await host.LegacySlash.RunAsync(
                text,
                writer,
                prompt =>
                {
                    captured.Add($"{prompt} — interactive input unavailable in consoleex");
                    return Task.FromResult(string.Empty);
                },
                host.Agent, host.SessionModel).ConfigureAwait(false);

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
        host._palette.Hide();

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
            await cmd.ExecuteAsync(new ReplCommandContext(host, item.Id), ct).ConfigureAwait(false);
            return;
        }

        string slash = '/' + item.Id;
        try
        {
            SlashCommandOutcome outcome = await host.LegacySlash.RunAsync(
                slash,
                line => { host.Bridge.AppendSystemLine(line); host._wake.Writer.TryWrite(null); },
                prompt =>
                {
                    host.Bridge.AppendSystemLine($"{prompt} — интерактивный ввод недоступен в consoleex, используйте legacy TUI (/exit)");
                    host._wake.Writer.TryWrite(null);
                    return Task.FromResult(string.Empty);
                },
                host.Agent, host.SessionModel).ConfigureAwait(false);

            // #462: the slash palette now lists every registry entry, which
            // includes /exit. Mirror the composer submit path (PromptPipeline)
            // so committing it from the palette actually quits instead of
            // silently doing nothing. RequestQuit is an explicit IReplHost
            // implementation, hence the interface-typed call.
            if (outcome.ShouldQuit)
            {
                ((IReplHost)host).RequestQuit(outcome.ExitCode);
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
