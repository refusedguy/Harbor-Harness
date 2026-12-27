using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Tui.CellForge.Widgets;

namespace Harbor.Tui.CellForge.Streaming;

/// <summary>
///     History replay owner extracted from <see cref="ChatScreenBridge"/>:
///     settled-message bookkeeping and timeline append/prepend mutation for
///     replayed sessions. <see cref="HistoryVisitor" /> performs the per-kind
///     walk and hands blocks back here.
/// </summary>
internal sealed class HistoryReplay
{
    private readonly ChatTimelinePanel _panel;
    private readonly StreamCoalescer _streams;
    private readonly InlineImageAdapter _images;
    private readonly HashSet<string> _displayedMessageIds = new();
    private List<IChatBlock>? _prependBuffer;

    public HistoryReplay(ChatTimelinePanel panel, StreamCoalescer streams, InlineImageAdapter images)
    {
        _panel = panel ?? throw new ArgumentNullException(nameof(panel));
        _streams = streams ?? throw new ArgumentNullException(nameof(streams));
        _images = images ?? throw new ArgumentNullException(nameof(images));
    }

    /// <summary>Replays persisted history into the timeline (session switch).</summary>
    public void Replay(IReadOnlyList<AgentMessage> messages)
    {
        bool lastBlockIsMatchingUser = false;
        if (_panel.Timeline.Count > 0 && messages.Count > 0 && messages[^1] is UserMessage lastUm)
        {
            var last = _panel.Timeline.BlockAt(_panel.Timeline.Count - 1);
            lastBlockIsMatchingUser = IsUserBlockMatching(last, lastUm.Content);
        }

        for (int i = 0; i < messages.Count; i++)
        {
            var message = messages[i];
            if (message.Id is not null && _displayedMessageIds.Contains(message.Id))
                continue;

            bool isLastLocallyEchoedUser = i == messages.Count - 1
                && message is UserMessage
                && lastBlockIsMatchingUser;

            if (isLastLocallyEchoedUser)
            {
                if (message.Id is not null)
                    _displayedMessageIds.Add(message.Id);
                continue;
            }

            AppendHistoryMessage(message);
            if (message.Id is not null)
                _displayedMessageIds.Add(message.Id);
        }
    }

    /// <summary>
    ///     Prepends an older history page ahead of the resident transcript. The
    ///     block list is built first and handed to the timeline as one prepend so
    ///     the scroll anchor is adjusted once.
    /// </summary>
    public void Prepend(IReadOnlyList<AgentMessage> messages)
    {
        if (messages.Count == 0)
        {
            return;
        }

        bool ownsBuffer = _prependBuffer is null;
        var buffer = _prependBuffer ?? new List<IChatBlock>();
        _prependBuffer = buffer;
        try
        {
            for (int i = 0; i < messages.Count; i++)
            {
                AgentMessage message = messages[i];
                if (message.Id is not null && _displayedMessageIds.Contains(message.Id))
                {
                    continue;
                }

                AppendHistoryMessage(message);
                if (message.Id is not null)
                {
                    _displayedMessageIds.Add(message.Id);
                }
            }
        }
        finally
        {
            if (ownsBuffer)
            {
                _prependBuffer = null;
            }
        }

        if (ownsBuffer && buffer.Count > 0)
        {
            _panel.Timeline.Prepend(buffer);
        }
    }

    public void ResetMessageTracking() => _displayedMessageIds.Clear();

    /// <summary>Settled-message marker: every message that already owns a
    /// timeline block (live stream slot or committed form) is recorded, so a
    /// later <see cref="AgentStartEvent"/> replay never re-appends it — each
    /// message paints exactly once per timeline lifetime.
    /// <see cref="ResetMessageTracking"/> re-arms on session switch/new
    /// session, where the timeline is cleared alongside.</summary>
    public void MarkSeen(AgentMessage message)
    {
        if (message.Id is not null)
        {
            _displayedMessageIds.Add(message.Id);
        }
    }

    internal void EmitBlock(IChatBlock block)
    {
        if (_prependBuffer is not null)
        {
            _prependBuffer.Add(block);
            return;
        }

        _panel.Timeline.Append(block);
    }

    internal string? ModelHeader() => _streams.ModelHeader();

    internal ChatTimelinePanel Panel => _panel;

    internal InlineImageAdapter Images => _images;

    private void AppendHistoryMessage(AgentMessage message) =>
        new HistoryVisitor(this).Accept(message);

    private static bool IsUserBlockMatching(IChatBlock block, string expectedContent)
    {
        if (block is not UserBlock ub) return false;
        ReadOnlySpan<char> s1 = ub.RawText().AsSpan().Trim();
        if (s1.StartsWith("›")) s1 = s1[1..].TrimStart();
        ReadOnlySpan<char> s2 = expectedContent.AsSpan().Trim();
        if (s2.StartsWith("›")) s2 = s2[1..].TrimStart();
        return s1.SequenceEqual(s2);
    }
}
