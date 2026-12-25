using System.Linq;
using System.Text;
using Harbor.App.Cli.Repl.Commands;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.Commands;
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
    private SlashCommandDispatcher? _dispatcher;

    private SlashCommandDispatcher GetDispatcher()
    {
        _dispatcher ??= host.LegacySlash.Dispatcher;
        return _dispatcher;
    }

    // ── Command palette ────────────────────────────────────────────────────

    private static readonly string[] CommandSurfaceOrder = ["Suggested", "Actions", "Settings", "Prompt", "Skills", "Session"];

    private static readonly string[] SlashGroupOrder =
    [
        SlashCommandCatalog.GroupGeneral,
        SlashCommandCatalog.GroupSessions,
        SlashCommandCatalog.GroupConfig,
        SlashCommandCatalog.GroupRuntime,
        "Context",
        SlashCommandCatalog.GroupOther,
    ];

    private static string CommandSurfaceGroup(string id) => id switch
    {
        "new" or "sessions" or "model" or "agent" or "settings" => "Suggested",
        "config" or "providers" or "auth" or "setup" or "cost-alert" or "vim" or "tui" or "renderer"
            or "storage" or "plugins" or "panels" or "permissions" => "Settings",
        "queue" or "attach" or "copy" or "context" => "Prompt",
        "skills" => "Skills",
        "tree" or "fork" or "jump" or "cd" or "close-other-tabs" or "undo" => "Session",
        _ => "Actions",
    };

    private static string SlashGroup(string group) => group switch
    {
        "Local" or "Fun" => SlashCommandCatalog.GroupGeneral,
        _ => group,
    };

    private static int OrderIndex(IReadOnlyList<string> order, string group)
    {
        for (int i = 0; i < order.Count; i++)
        {
            if (string.Equals(order[i], group, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return order.Count;
    }

    private void AddAliases(IReadOnlyList<string> aliases, string canonical)
    {
        foreach (string alias in aliases)
        {
            if (!string.IsNullOrWhiteSpace(alias))
            {
                host._palette.AddAlias(alias, canonical);
            }
        }
    }

    /// <summary>
    /// Ctrl+P / command launcher surface: actions, settings, prompt, skills
    /// and session commands grouped under Suggested/Actions/Settings/Prompt/
    /// Skills/Session with their shortcut hints in the palette's shortcut
    /// column. Slash-only commands stay in the <c>/</c> palette.
    /// </summary>
    internal void OpenCommandPalette()
    {
        var commands = GetDispatcher().GetRegisteredCommands();
        var localCommands = host._catalog.GetAll();
        var items = new List<CommandItem>(commands.Count + localCommands.Count);
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        host._palette.ClearAliases();

        foreach (var command in localCommands)
        {
            if (!known.Add(command.Id))
            {
                continue;
            }

            items.Add(new CommandItem(
                Id: command.Id,
                Title: command.Title,
                Detail: command.Description,
                Shortcut: command.Shortcut ?? string.Empty,
                Group: CommandSurfaceGroup(command.Id)));
            AddAliases(command.Aliases, command.Id);
        }

        foreach (var cmd in commands)
        {
            if (!known.Add(cmd.Name))
            {
                continue;
            }

            items.Add(new CommandItem(
                Id: cmd.Name,
                Title: CommandNameHumanizer.Humanize(cmd.Name),
                Detail: cmd.Description,
                Shortcut: cmd.Name == "exit" ? "Ctrl+C ×2" : string.Empty,
                Group: CommandSurfaceGroup(cmd.Name)));
            AddAliases(cmd.Aliases, cmd.Name);
        }

        items = items
            .OrderBy(i => OrderIndex(CommandSurfaceOrder, i.Group))
            .ThenBy(i => i.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();
        host._palette.PushFrame(new PaletteFrame(
            "Commands",
            "",
            items,
            OnCommitAsync: (item, frameCt) => ExecutePaletteItemAsync(item, frameCt),
            PreserveOrder: true));
    }

    /// <summary>
    /// <c>/</c> slash palette: every runnable slash command as
    /// <c>/name</c> plus one concise description, grouped by registry
    /// section, with no shortcut column. It uses the compact anchored
    /// presentation so the picker sits above the composer instead of
    /// covering the screen.
    /// </summary>
    internal void OpenSlashPalette()
    {
        var commands = GetDispatcher().GetRegisteredCommands();
        var localCommands = host._catalog.GetAll();
        var items = new List<CommandItem>(commands.Count + localCommands.Count);
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // #3629: the same aliases the slash dispatcher accepts now resolve in
        // the palette, so typing "quit" finds the /exit row instead of nothing.
        host._palette.ClearAliases();
        foreach (var cmd in commands)
        {
            if (!known.Add(cmd.Name))
            {
                continue;
            }

            items.Add(new CommandItem(
                Id: cmd.Name,
                Title: "/" + cmd.Name,
                Detail: cmd.Description,
                Shortcut: string.Empty,
                // #462: the group comes from the shared registry, so this list cannot
                // drift from the commands it groups.
                Group: SlashCommandCatalog.Find(cmd.Name)?.Group ?? SlashCommandCatalog.GroupOther));
            AddAliases(cmd.Aliases, cmd.Name);
        }

        // CellForge-local commands (/settings, /cd, /attach, …) live in
        // ReplCommandCatalog and run on submit, so the palette must advertise
        // them too; otherwise / on an empty composer opens a frontier that
        // cannot reach the local commands.
        foreach (var command in localCommands)
        {
            if (!known.Add(command.Id))
            {
                continue;
            }

            items.Add(new CommandItem(
                Id: command.Id,
                Title: "/" + command.Id,
                Detail: command.Description,
                Shortcut: string.Empty,
                Group: SlashGroup(command.Group)));
            AddAliases(command.Aliases, command.Id);
        }

        items = items
            .OrderBy(i => OrderIndex(SlashGroupOrder, i.Group))
            .ThenBy(i => i.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();
        host._palette.PushFrame(new PaletteFrame(
            "Commands",
            "slash",
            items,
            OnCommitAsync: (item, frameCt) => ExecutePaletteItemAsync(item, frameCt),
            PreserveOrder: true,
            Compact: true));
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
