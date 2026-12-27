using Harbor.Tui.CellForge.Widgets;

namespace Harbor.Tui.CellForge.Streaming;

/// <summary>One drained attachment for the inline-image pipeline.</summary>
public readonly record struct InlineImage(string Path, string MimeType, byte[] Data);

/// <summary>
///     Inline-image feed adapter extracted from <see cref="ChatScreenBridge"/>
///     and <see cref="ToolCardTracker"/>: appends an <see cref="ImageBlock"/>
///     into the timeline and queues the payload for the host frame loop to
///     drain through the terminal backend. The adapter itself never touches
///     I/O.
/// </summary>
internal sealed class InlineImageAdapter
{
    private readonly ChatTimelinePanel _panel;
    private readonly Queue<InlineImage> _pendingImages = new();

    public InlineImageAdapter(ChatTimelinePanel panel)
    {
        _panel = panel ?? throw new ArgumentNullException(nameof(panel));
    }

    /// <summary>Host-driven image card into the timeline (issue #400: the
    /// annotated copy the markup overlay baked). Same card the attachment path
    /// appends, so the saved PNG renders with its real dimensions.</summary>
    public void AppendImageCard(string path, string mime, long sizeBytes, byte[]? data)
    {
        // #387: sample the timeline's inline-image capability at construction so
        // the block reserves graphic height only when it will actually draw one.
        // A text-only session (pipes, CI, tmux/screen) then reserves the
        // two-line card exactly as before — no hole in the feed.
        bool graphics = _panel.Timeline.InlineImages is { Enabled: true };
        _panel.Timeline.Append(new ImageBlock(path, mime, sizeBytes, data, graphics));
        if (data is { Length: > 0 })
        {
            // Inline-image hand-off (osc-sprint §1337): the host frame loop
            // drains payloads and emits them through the terminal backend —
            // the adapter itself never touches I/O.
            _pendingImages.Enqueue(new InlineImage(path, mime, data));
        }
    }

    /// <summary>Queues a replayed history image payload for inline emission
    /// without appending a card; the replay path emits its own block.</summary>
    public void QueuePendingImage(string path, string mime, byte[] data) =>
        _pendingImages.Enqueue(new InlineImage(path, mime, data));

    /// <summary>Dequeues the next image attachment awaiting inline emission
    /// (kitty APC / OSC 1337 per terminal capability); false when drained.</summary>
    public bool TryTakePendingImage(out InlineImage image) => _pendingImages.TryDequeue(out image!);
}
