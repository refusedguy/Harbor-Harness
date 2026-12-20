using Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Widgets;

/// <summary>
/// Routes a click on a code block's <c>[copy]</c> button to the terminal's
/// clipboard sequence and a toast confirmation.
/// </summary>
public static class CodeBlockCopy
{
    /// <summary>Copied-to-clipboard toast text.</summary>
    public const string CopiedToast = "Copied code to clipboard";

    /// <summary>
    /// Finds the block under (<paramref name="col"/>, <paramref name="row"/>)
    /// whose <c>[copy]</c> button was hit, writes the OSC 52 sequence through
    /// <paramref name="writeClipboard"/> and enqueues a success toast.
    /// </summary>
    public static bool TryHandle(
        VirtualizedChatTimeline timeline,
        int col,
        int row,
        ToastOverlay toasts,
        Action<string> writeClipboard)
    {
        ArgumentNullException.ThrowIfNull(timeline);
        ArgumentNullException.ThrowIfNull(toasts);
        ArgumentNullException.ThrowIfNull(writeClipboard);

        for (int i = timeline.Count - 1; i >= 0; i--)
        {
            string snippet;
            if (timeline.BlockAt(i) is AssistantMarkdownBlock assistant
                && assistant.TryHitCodeCopy(col, row, out snippet))
            {
                Complete(snippet, toasts, writeClipboard);
                return true;
            }

            if (timeline.BlockAt(i) is StreamingMarkdownBlock streaming
                && streaming.TryHitCodeCopy(col, row, out snippet))
            {
                Complete(snippet, toasts, writeClipboard);
                return true;
            }
        }

        return false;
    }

    private static void Complete(string snippet, ToastOverlay toasts, Action<string> writeClipboard)
    {
        writeClipboard(Osc52Clipboard.Encode(snippet));
        toasts.Show(CopiedToast, Harbor.Ui.Framework.Services.ToastKind.Success);
    }
}
