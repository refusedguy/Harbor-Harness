using Harbor.Abstractions.Extensions;

namespace Harbor.App.Cli.Repl.Commands;

/// <summary>Quits Harbor from the Ctrl+P palette.</summary>
internal sealed class ExitCommand : IReplCommand
{
    public string Id => "exit";
    public IReadOnlyList<string> Aliases => ["quit"];
    public string Title => "Quit Harbor";
    public string Description => "exit Harbor";
    public string Group => "App";
    public string? Shortcut => "Ctrl+C ×2";

    public Task ExecuteAsync(ReplCommandContext ctx, CancellationToken ct)
    {
        Ensure.NotNull(ctx);
        var host = ctx.Host;
        host.Palette.Model.Hide();
        host.RequestQuit(0);
        host.WakeUp();
        return Task.CompletedTask;
    }
}
