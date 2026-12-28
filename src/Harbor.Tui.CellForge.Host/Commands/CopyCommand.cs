using Harbor.Abstractions.Extensions;
using Harbor.Ui.Framework.Services;

using Harbor.Tui.CellForge.Host;

namespace Harbor.Tui.CellForge.Host.Commands;

/// <summary><c>/copy</c> — copy the full raw text of the last assistant answer
/// (not the collapsed visible slice) via OSC 52, with toast-only feedback.</summary>
internal sealed class CopyCommand : ITuiCommand
{

    public async Task ExecuteAsync(TuiCommandContext ctx, CancellationToken ct)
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
