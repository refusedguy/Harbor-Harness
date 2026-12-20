using Harbor.Abstractions.Extensions;
using Harbor.Ui.Framework.Services;

namespace Harbor.App.Cli.Repl.Commands;

/// <summary><c>/copy</c> — copy the full raw text of the last assistant answer
/// (not the collapsed visible slice) via OSC 52, with toast-only feedback.</summary>
internal sealed class CopyCommand : IReplCommand
{
    public string Id => "copy";
    public IReadOnlyList<string> Aliases => ["copy-last"];
    public string Title => "Copy last answer";
    public string Description => "copy the last assistant answer to the clipboard";
    public string Group => "Context";

    public async Task ExecuteAsync(ReplCommandContext ctx, CancellationToken ct)
    {
        Ensure.NotNull(ctx);
        var host = ctx.Host;
        string? text = host.Bridge.LastAssistantRawText();
        if (string.IsNullOrEmpty(text))
        {
            host.Screen.Toasts.Show("⧉ нечего копировать", ToastKind.Warning);
            host.WakeUp();
            return;
        }

        await host.CopyToClipboardAsync(text, ct).ConfigureAwait(false);
        host.WakeUp();
    }
}
