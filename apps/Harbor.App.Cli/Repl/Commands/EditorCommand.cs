namespace Harbor.App.Cli.Repl.Commands;

/// <summary>Hands the terminal to $VISUAL/$EDITOR for the current workspace.</summary>
internal sealed class EditorCommand : IReplCommand
{
    public string Id => "editor";
    public IReadOnlyList<string> Aliases => ["edit"];
    public string Title => "External Editor";
    public string Description => "open $VISUAL or $EDITOR on the current session directory";
    public string Group => "Runtime";
    public string? Shortcut => "Ctrl+X e";

    public Task ExecuteAsync(ReplCommandContext ctx, CancellationToken ct)
    {
        if (ctx.Host is CellForgeReplRunner runner)
        {
            return runner.OpenExternalEditorAsync(ct);
        }

        ctx.Host.Bridge.AppendSystemLine("external editor is available in the interactive CellForge REPL");
        ctx.Host.WakeUp();
        return Task.CompletedTask;
    }
}
