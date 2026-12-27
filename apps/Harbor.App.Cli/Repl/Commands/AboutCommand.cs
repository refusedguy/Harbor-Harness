using System.Globalization;
using Harbor.Abstractions.Extensions;
using Harbor.App.Cli.Update;
using Harbor.Tui.CellForge.Widgets;

namespace Harbor.App.Cli.Repl.Commands;

/// <summary>
///     Compact About view (Ctrl+P → About): app metadata, install facts, and
///     live update state with explicit Check now / Install actions. Palette
///     only; slash input for it is rejected with the Ctrl+P redirect.
/// </summary>
internal sealed class AboutCommand : IReplCommand
{
    public string Id => "about";
    public IReadOnlyList<string> Aliases => ["updates"];
    public string Title => "About";
    public string Description => "version, install info, and updates";
    public string Group => "App";

    public Task ExecuteAsync(ReplCommandContext ctx, CancellationToken ct)
    {
        Ensure.NotNull(ctx);
        Show(ctx.Host);
        ctx.Host.WakeUp();
        return Task.CompletedTask;
    }

    /// <summary>Pushes or refreshes the About frame on the host palette.</summary>
    internal static void Show(IReplHost host)
    {
        Ensure.NotNull(host);
        if (IsAboutOpen(host))
        {
            Refresh(host);
            return;
        }

        host.Palette.Model.ClearAliases();
        host.Palette.Model.PushFrame(new PaletteFrame(
            "About",
            "about",
            BuildItems(host),
            OnCommitAsync: (item, frameCt) => HandleCommitAsync(host, item, frameCt),
            PreserveOrder: true));
    }

    /// <summary>Rebuilds the frame items when the update state changed while the view is open.</summary>
    internal static void Refresh(IReplHost host)
    {
        if (!IsAboutOpen(host))
        {
            return;
        }

        host.Palette.Model.RefreshItems(BuildItems(host));
    }

    private static UpdateService UpdateOf(IReplHost host) =>
        host is IUpdateHost updateHost ? updateHost.Update : UpdateService.Inert;

    private static bool IsAboutOpen(IReplHost host) =>
        host.Palette.Model.Visible
        && string.Equals(host.Palette.Model.CurrentBreadcrumb, "about", StringComparison.Ordinal);

    internal static IReadOnlyList<CommandItem> BuildItems(IReplHost host)
    {
        UpdateService update = UpdateOf(host);
        UpdateSnapshot snapshot = update.Snapshot;
        UpdateOptions options = update.Options;
        var items = new List<CommandItem>(16);

        items.Add(new CommandItem(
            "about:app", AppInfo.Name + " v" + AppInfo.Version, "App version", string.Empty, "Application"));
        items.Add(new CommandItem(
            "about:author", AppInfo.Author, "Author / maintainer", string.Empty, "Application"));
        items.Add(new CommandItem(
            "about:license", AppInfo.License, "License", string.Empty, "Application"));
        items.Add(new CommandItem(
            "about:repo", AppInfo.RepositoryUrl, "GitHub repository", string.Empty, "Application"));
        items.Add(new CommandItem(
            "about:releases", AppInfo.ReleasesUrl, "Releases and downloads", string.Empty, "Application"));

        items.Add(new CommandItem(
            "about:install", Clip(options.InstallDir, 76), "Install path", string.Empty, "Installation"));
        items.Add(new CommandItem(
            "about:platform", options.Rid, "Platform / RID", string.Empty, "Installation"));
        items.Add(new CommandItem(
            "about:source", AppInfo.InstallSource, "Download / install source", string.Empty, "Installation"));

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
            && snapshot.Phase == UpdatePhase.Available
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

    private static async Task HandleCommitAsync(IReplHost host, CommandItem item, CancellationToken ct)
    {
        if (string.Equals(item.Id, "about:check", StringComparison.Ordinal))
        {
            UpdateService update = UpdateOf(host);
            await update.CheckNowAsync(ct).ConfigureAwait(false);
            Refresh(host);
            host.Palette.Model.Hide();
            Show(host);
            host.WakeUp();
            return;
        }

        if (string.Equals(item.Id, "about:update", StringComparison.Ordinal))
        {
            UpdateService update = UpdateOf(host);
            _ = await update.ApplyAvailableAsync(ct).ConfigureAwait(false);
            Refresh(host);
            host.Palette.Model.Hide();
            Show(host);
            host.WakeUp();
        }
    }

    private static string StatusTitle(UpdateSnapshot snapshot) => snapshot.Phase switch
    {
        UpdatePhase.Idle => "Not checked yet",
        UpdatePhase.Checking => "Checking for updates…",
        UpdatePhase.UpToDate => "Up to date",
        UpdatePhase.Available => "Update available · v" + snapshot.LatestVersion,
        UpdatePhase.Applying => "Installing v" + snapshot.LatestVersion + "…",
        UpdatePhase.Installed => "Updated to v" + snapshot.LatestVersion,
        UpdatePhase.Failed => snapshot.HasAvailableUpdate
            ? "Update failed · v" + snapshot.LatestVersion + " still available"
            : "Update check failed",
        UpdatePhase.Disabled => "Updates unavailable in this host",
        _ => "Not checked yet",
    };

    private static string LatestTitle(UpdateSnapshot snapshot) =>
        snapshot.LatestVersion.Length > 0 ? "v" + snapshot.LatestVersion : "none";

    private static string LastCheckText(UpdateSnapshot snapshot) =>
        snapshot.LastCheckAt is { } at
            ? at.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture)
            : "never";

    private static string Clip(string text, int max) =>
        text.Length <= max ? text : text[..(max - 1)] + "…";
}
