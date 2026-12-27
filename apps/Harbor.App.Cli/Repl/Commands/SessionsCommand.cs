using Harbor.Abstractions.Extensions;
using Harbor.Abstractions.Sessions;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.App.Overlays;
using Harbor.Ui.App.Projection;

namespace Harbor.App.Cli.Repl.Commands;

/// <summary>Sessions menu: switch / branch-tree / new session.</summary>
internal sealed class SessionsCommand : ITuiCommand
{

    public async Task ExecuteAsync(TuiCommandContext ctx, CancellationToken ct)
    {
        Ensure.NotNull(ctx);
        var host = ctx.Host;
        if (host.SessionStore is null)
        {
            host.Bridge.AppendSystemLine("⇄ переключение недоступно: хост без хранилища сессий");
            host.WakeUp();
            return;
        }

        await ShowSwitchListAsync(host, ct).ConfigureAwait(false);
    }

    /// <summary>
    ///     Title regeneration from the sessions menu (issue #2684 S06). The
    ///     shared core is the same one <c>harbor sessions retitle</c> uses, so
    ///     the palette and the CLI cannot drift apart.
    /// </summary>
    private static async Task RegenerateTitleAsync(ITuiCommandSurface host, CancellationToken ct)
    {
        host.Palette.Model.Hide();
        // The ProviderRegistry/SessionModel reads live in SessionTitleService,
        // whose measured consumer shape already includes them (FatInterfaceShapeRatchet).
        var result = await SessionTitleService.RegenerateForHostAsync(host, ct).ConfigureAwait(false);
        host.Bridge.AppendSystemLine(result.IsSuccess
            ? $"✎ новое название: {result.Value}"
            : $"! не удалось обновить название: {result.Error}");
        host.WakeUp();
    }

    /// <summary>
    ///     Pushes the "switch session" list. Public so the tab strip's
    ///     <c>Ctrl+T</c> open/switch action (#389) can reach the very same
    ///     palette instead of growing a second session browser.
    /// </summary>
    public static async Task ShowSwitchListAsync(ITuiCommandSurface host, CancellationToken ct)
    {
        var store = host.SessionStore;
        if (store is null)
        {
            host.Bridge.AppendSystemLine("⇄ переключение недоступно: хост без хранилища сессий");
            host.Palette.Model.Hide();
            host.WakeUp();
            return;
        }

        if (await host.TryOpenSessionPickerAsync(ct).ConfigureAwait(false))
        {
            return;
        }

        var result = await store.ListAsync().ConfigureAwait(false);
        if (result.IsFailure)
        {
            host.Bridge.AppendSystemLine($"! {result.Error}");
            host.Palette.Model.Hide();
            host.WakeUp();
            return;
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
                    // The picker stays usable when one row's count cannot be read.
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

        host.Palette.Model.PushFrame(new PaletteFrame(
            "Switch Session", "sessions / switch", sessionItems,
            OnCommitAsync: (sessionItem, frameCt) => SwitchAsync(host, sessionItem, frameCt)));
        host.WakeUp();
    }

    // Numbered prefixes keep ascending-group sort chronological (the palette
    // sorts empty-query results by group, then title). Single source of truth
    // lives in SessionTreeModel so the tree panel groups identically.
    private static string DateBucket(DateTimeOffset ts) => SessionTreeModel.DateBucket(ts);

    private static string TitleOrFallback(string? title) =>
        string.IsNullOrWhiteSpace(title) ? "(untitled)" : title.Trim();

    private static async Task SwitchAsync(ITuiCommandSurface host, CommandItem sessionItem, CancellationToken ct)
    {
        await host.SwitchToSessionAsync(sessionItem.Id, ct).ConfigureAwait(false);
        host.Palette.Model.Hide();
        host.WakeUp();
    }
}
