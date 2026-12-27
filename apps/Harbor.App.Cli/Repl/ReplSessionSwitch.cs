using Harbor.Abstractions.Sessions;
using Harbor.App.Cli.Repl.Commands;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.App.Overlays;
using Harbor.Ui.App.Projection;
using Harbor.Ui.App.SessionPicker;
using Harbor.Ui.App.Palette;

namespace Harbor.App.Cli.Repl;

/// <summary>
///     TUI fallback path for <c>/sessions</c> when the host has no grouped
///     picker: pushes the switch-session palette from the direct session store.
///     The renderer-neutral command lives in <c>Harbor.Ui.App.Commands</c>.
/// </summary>
internal static class ReplSessionSwitch
{
    /// <summary>
    ///     Opens the grouped picker, or falls back to the palette when the host
    ///     owns no picker overlay. Returns true when the host handled the open.
    /// </summary>
    internal static async Task<bool> ShowSwitchListAsync(ITuiCommandSurface host, CancellationToken ct)
    {
        var store = host.SessionStore;
        if (store is null)
        {
            host.Bridge.AppendSystemLine("⇄ переключение недоступно: хост без хранилища сессий");
            host.Palette.Hide();
            host.WakeUp();
            return true;
        }

        if (await host.TryOpenSessionPickerAsync(ct).ConfigureAwait(false))
        {
            return true;
        }

        var result = await store.ListAsync().ConfigureAwait(false);
        if (result.IsFailure)
        {
            host.Bridge.AppendSystemLine($"! {result.Error}");
            host.Palette.Hide();
            host.WakeUp();
            return true;
        }

        string activeId = host.CurrentSessionId;
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var sessionItems = new List<CommandItem>();
        foreach (var s in result.Value)
        {
            int msgCount = s.Metadata.MessageCount;
            if (msgCount == 0)
            {
                var msgs = await store.GetMessagesAsync(s.Id, ct).ConfigureAwait(false);
                if (msgs.IsSuccess)
                {
                    msgCount = msgs.Value.Count;
                }
                else
                {
                    msgCount = 0;
                }
            }

            bool isCurrent = string.Equals(s.Id, activeId, StringComparison.Ordinal);
            string shortId = s.Id[..Math.Min(8, s.Id.Length)];
            string age = SessionRowProjection.FormatAge(s.UpdatedAt, now);
            string directory = SideBarDirectory.TailTruncate(s.Directory, 24) ?? string.Empty;
            string title = isCurrent
                ? "● " + TitleOrFallback(s.Title)
                : TitleOrFallback(s.Title);
            string detail = $"{s.ProviderId}/{s.Model} · {msgCount} {(msgCount == 1 ? "msg" : "msgs")} · {age} · {shortId}";
            if (directory.Length > 0)
            {
                detail += $" · {directory}";
            }

            if (isCurrent)
            {
                detail = "current · " + detail;
            }

            sessionItems.Add(new CommandItem(s.Id, title, detail, string.Empty, DateBucket(s.UpdatedAt)));
        }

        host.Palette.PushFrame(new PaletteFrame(
            "Switch Session",
            "sessions / switch",
            sessionItems),
            onCommitAsync: (sessionItem, frameCt) => SwitchAsync(host, sessionItem, frameCt));
        host.WakeUp();
        return true;
    }

    private static string DateBucket(DateTimeOffset ts) => SessionTreeModel.DateBucket(ts);

    private static string TitleOrFallback(string? title) =>
        string.IsNullOrWhiteSpace(title) ? "(untitled)" : title.Trim();

    private static async Task SwitchAsync(ITuiCommandSurface host, CommandItem sessionItem, CancellationToken ct)
    {
        await host.SwitchToSessionAsync(sessionItem.Id, ct).ConfigureAwait(false);
        host.Palette.Hide();
        host.WakeUp();
    }
}
