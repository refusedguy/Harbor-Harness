using System.Globalization;
using Harbor.Abstractions.Extensions;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.App.Palette;

using Harbor.Tui.CellForge.Host;

namespace Harbor.Tui.CellForge.Host.Commands;

/// <summary>
///     Compact About view (Ctrl+P → About): app metadata, install facts, and
///     live update state with explicit Check now / Install actions. Palette
///     only; slash input for it is rejected with the Ctrl+P redirect.
/// </summary>
internal sealed class AboutCommand : ITuiCommand
{

    public Task ExecuteAsync(TuiCommandContext ctx, CancellationToken ct)
    {
        Ensure.NotNull(ctx);
        Show(ctx.Host);
        ctx.Host.WakeUp();
        return Task.CompletedTask;
    }

    /// <summary>Pushes or refreshes the About frame on the host palette.</summary>
    internal static void Show(ITuiCommandSurface host)
    {
        Ensure.NotNull(host);
        if (IsAboutOpen(host))
        {
            Refresh(host);
            return;
        }

        host.Palette.ClearAliases();
        host.Palette.PushFrame(new PaletteFrame(
            "About",
            "about",
            BuildItems(host),
            PreserveOrder: true),
            onCommitAsync: (item, frameCt) => HandleCommitAsync(host, item, frameCt));
    }

    /// <summary>Rebuilds the frame items when the update state changed while the view is open.</summary>
    internal static void Refresh(ITuiCommandSurface host)
    {
        if (!IsAboutOpen(host))
        {
            return;
        }

        host.Palette.RefreshItems(BuildItems(host));
    }

    private static IReplUpdatePort UpdateOf(ITuiCommandSurface host) => host.Update;

    private static bool IsAboutOpen(ITuiCommandSurface host) =>
        host.Palette.State.Visible
        && string.Equals(host.Palette.State.CurrentBreadcrumb, "about", StringComparison.Ordinal);

    internal static IReadOnlyList<CommandItem> BuildItems(ITuiCommandSurface host)
    {
        IReplUpdatePort update = UpdateOf(host);
        ReplUpdateSnapshot snapshot = update.Snapshot;
        ReplUpdateInfo info = update.Info;
        var items = new List<CommandItem>(16);

        items.Add(new CommandItem(
            "about:app", info.Name + " v" + info.Version, "App version", string.Empty, "Application"));
        items.Add(new CommandItem(
            "about:author", info.Author, "Author / maintainer", string.Empty, "Application"));
        items.Add(new CommandItem(
            "about:license", info.License, "License", string.Empty, "Application"));
        items.Add(new CommandItem(
            "about:repo", info.RepositoryUrl, "GitHub repository", string.Empty, "Application"));
        items.Add(new CommandItem(
            "about:releases", info.ReleasesUrl, "Releases and downloads", string.Empty, "Application"));

        items.Add(new CommandItem(
            "about:install", Clip(info.InstallDir, 76), "Install path", string.Empty, "Installation"));
        items.Add(new CommandItem(
            "about:platform", info.Rid, "Platform / RID", string.Empty, "Installation"));
        items.Add(new CommandItem(
            "about:source", info.InstallSource, "Download / install source", string.Empty, "Installation"));

        items.Add(new CommandItem(
            "about:state", StatusTitle(snapshot), "Update state", string.Empty, "Updates"));
        items.Add(new CommandItem(
            "about:latest", LatestTitle(snapshot), "Latest version", string.Empty, "Updates"));
        items.Add(new CommandItem(
            "about:checked", LastCheckText(snapshot), "Last check (UTC)", string.Empty, "Updates"));
        string? error = snapshot.Error;
        if (!string.IsNullOrEmpty(error))
        {
            items.Add(new CommandItem(
                "about:error", Clip(error, 76), "Error", string.Empty, "Updates"));
        }

        string? note = snapshot.Note;
        if (!string.IsNullOrEmpty(note))
        {
            items.Add(new CommandItem(
                "about:note", Clip(note, 76), "Note", string.Empty, "Updates"));
        }

        string? blockedReason = snapshot.ApplyBlockedReason;
        if (!string.IsNullOrEmpty(blockedReason)
            && snapshot.Phase == ReplUpdatePhase.Available
            && !snapshot.HasAvailableUpdate)
        {
            items.Add(new CommandItem(
                "about:blocked", Clip(blockedReason, 76), "Install blocked", string.Empty, "Updates"));
        }

        items.Add(new CommandItem(
            "about:check", "Check for updates now", "Query GitHub Releases", string.Empty, "Updates"));
        if (snapshot.HasAvailableUpdate)
        {
            string detail = string.IsNullOrEmpty(blockedReason)
                ? "download, verify, replace, restart service"
                : Clip(blockedReason, 64);
            items.Add(new CommandItem(
                "about:update",
                "Install v" + snapshot.LatestVersion + " now",
                detail,
                string.Empty,
                "Updates"));
        }

        return items;
    }

    private static async Task HandleCommitAsync(ITuiCommandSurface host, CommandItem item, CancellationToken ct)
    {
        if (string.Equals(item.Id, "about:check", StringComparison.Ordinal))
        {
            IReplUpdatePort update = UpdateOf(host);
            await update.CheckNowAsync(ct).ConfigureAwait(false);
            Refresh(host);
            host.Palette.Hide();
            Show(host);
            host.WakeUp();
            return;
        }

        if (string.Equals(item.Id, "about:update", StringComparison.Ordinal))
        {
            IReplUpdatePort update = UpdateOf(host);
            _ = await update.ApplyAvailableAsync(ct).ConfigureAwait(false);
            Refresh(host);
            host.Palette.Hide();
            Show(host);
            host.WakeUp();
        }
    }

    private static string StatusTitle(ReplUpdateSnapshot snapshot) => snapshot.Phase switch
    {
        ReplUpdatePhase.Idle => "Not checked yet",
        ReplUpdatePhase.Checking => "Checking for updates…",
        ReplUpdatePhase.UpToDate => "Up to date",
        ReplUpdatePhase.Available => "Update available · v" + snapshot.LatestVersion,
        ReplUpdatePhase.Applying => "Installing v" + snapshot.LatestVersion + "…",
        ReplUpdatePhase.Installed => "Updated to v" + snapshot.LatestVersion,
        ReplUpdatePhase.Failed => snapshot.HasAvailableUpdate
            ? "Update failed · v" + snapshot.LatestVersion + " still available"
            : "Update check failed",
        ReplUpdatePhase.Disabled => "Updates unavailable in this host",
        _ => "Not checked yet",
    };

    private static string LatestTitle(ReplUpdateSnapshot snapshot) =>
        snapshot.LatestVersion.Length > 0 ? "v" + snapshot.LatestVersion : "none";

    private static string LastCheckText(ReplUpdateSnapshot snapshot) =>
        snapshot.LastCheckAt is { } at
            ? at.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture)
            : "never";

    private static string Clip(string text, int max) =>
        text.Length <= max ? text : text[..(max - 1)] + "…";
}
