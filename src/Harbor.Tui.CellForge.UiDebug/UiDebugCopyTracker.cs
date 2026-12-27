using System.Globalization;
using System.Text;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.Services;

namespace Harbor.Tui.CellForge.UiDebug;

/// <summary>Owns UI debug copy hit regions and the synthetic clipboard state.</summary>
internal sealed class UiDebugCopyTracker(ToastOverlay toasts)
{
    private readonly List<CopyHit> _hits = [];

    public string? ClipboardText { get; private set; }

    public string? ClipboardSource { get; private set; }

    public int CopyCount { get; private set; }

    public void ClearFrameHits() => _hits.Clear();

    public void RegisterHit(int blockIndex, Rect rect) =>
        _hits.Add(new CopyHit(blockIndex, UiDebugCaptureHelpers.ToDebugRect(rect)));

    public bool TryHitAt(int x, int y, out int blockIndex)
    {
        for (int i = 0; i < _hits.Count; i++)
        {
            CopyHit hit = _hits[i];
            if (hit.Rect.Contains(x, y))
            {
                blockIndex = hit.BlockIndex;
                return true;
            }
        }

        blockIndex = -1;
        return false;
    }

    public bool TryCopyAt(int x, int y, VirtualizedChatTimeline timeline)
    {
        if (!TryHitAt(x, y, out int blockIndex))
        {
            return false;
        }

        CopyCodeBlock(blockIndex, timeline);
        return true;
    }

    public void CopyText(string text, string source)
    {
        ClipboardText = text;
        ClipboardSource = source;
        CopyCount++;
        toasts.Show(
            "⧉ скопировано " + text.Length.ToString(CultureInfo.InvariantCulture) + " симв.",
            ToastKind.Success);
    }

    public UiDebugClipboard Capture() => new(ClipboardText, ClipboardSource, CopyCount);

    private void CopyCodeBlock(int blockIndex, VirtualizedChatTimeline timeline)
    {
        if (blockIndex < 0 || blockIndex >= timeline.Count)
        {
            return;
        }

        string code = ExtractCodeBlock(timeline.BlockAt(blockIndex).RawText());
        if (code.Length == 0)
        {
            toasts.Show("⧉ нечего копировать", ToastKind.Warning);
            return;
        }

        CopyText(code, "code-block");
    }

    private static string ExtractCodeBlock(string raw)
    {
        string normalized = raw.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        string[] lines = normalized.Split('\n');
        bool inFence = false;
        var builder = new StringBuilder();
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            string trimmed = line.TrimStart();
            if (!inFence && trimmed.StartsWith("```", StringComparison.Ordinal))
            {
                inFence = true;
                continue;
            }

            if (inFence && trimmed.StartsWith("```", StringComparison.Ordinal))
            {
                break;
            }

            if (inFence)
            {
                if (builder.Length > 0)
                {
                    builder.Append('\n');
                }

                builder.Append(line);
            }
        }

        return inFence ? builder.ToString().TrimEnd('\n') : raw.Trim();
    }

    private readonly record struct CopyHit(int BlockIndex, UiDebugRect Rect);
}
