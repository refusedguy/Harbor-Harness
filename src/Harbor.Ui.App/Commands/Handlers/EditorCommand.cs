using Harbor.Abstractions.Extensions;

namespace Harbor.Ui.App.Commands.Handlers;

/// <summary>Hands the terminal to $VISUAL/$EDITOR for the current workspace.</summary>
public sealed class EditorCommand : IHarborCommand
{
    public async Task ExecuteAsync(CommandContext ctx, CancellationToken ct)
    {
        Ensure.NotNull(ctx);
        if (!await ctx.Ports.OpenExternalEditorAsync(ct).ConfigureAwait(false))
        {
            ctx.Writer("external editor is available in the interactive CellForge REPL");
            ctx.Ports.WakeUp();
        }
    }
}
