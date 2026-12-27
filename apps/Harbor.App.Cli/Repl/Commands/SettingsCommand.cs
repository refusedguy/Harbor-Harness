using Harbor.Abstractions.Extensions;
using Harbor.Tui.CellForge.Widgets;

namespace Harbor.App.Cli.Repl.Commands;

/// <summary>Opens the interactive settings window (<c>/settings</c> / Ctrl+,).</summary>
internal sealed class SettingsCommand : IReplCommand
{
    public string Id => "settings";
    public IReadOnlyList<string> Aliases => ["preferences"];
    public string Title => "Settings";
    public string Description => "open terminal UI settings";
    public string Group => "Config";
    public string? Shortcut => SettingsWindow.Shortcut;

    public Task ExecuteAsync(ReplCommandContext ctx, CancellationToken ct)
    {
        Ensure.NotNull(ctx);
        var host = ctx.Host;
        host.Palette.Model.Hide();
        if (host is ISettingsOverlayHost settingsHost)
        {
            settingsHost.OpenSettings();
        }
        else
        {
            host.Bridge.AppendSystemLine("! settings unavailable in this host");
            host.WakeUp();
        }

        return Task.CompletedTask;
    }
}
