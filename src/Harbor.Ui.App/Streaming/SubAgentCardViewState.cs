namespace Harbor.Ui.App.Streaming;

/// <summary>
///     Renderer-neutral card-level state for the unified sub-agent card
///     (ADR-088 S14): collapse/expand, selected child row and the open
///     read-only transcript (session id + scroll offset). CellForge's
///     <c>SubAgentCardBlock</c> keeps paint geometry (row rects / last paint
///     rect) and forwards key/click actions here; callers guard access with
///     <see cref="SubAgentCardTracker.Gate" />.
/// </summary>
public sealed class SubAgentCardViewState
{
    /// <summary>Card expansion flag (defaults collapsed rows visible).</summary>
    public bool IsExpanded { get; private set; } = true;

    /// <summary>Selected child index, clamped by <see cref="ClampSelection" />.</summary>
    public int SelectedIndex { get; private set; }

    /// <summary>Session id of the open transcript, or null when closed.</summary>
    public string? TranscriptSessionId { get; private set; }

    /// <summary>First visible transcript line (clamped by <see cref="ClampTranscriptScroll" />).</summary>
    public int TranscriptScroll { get; private set; }

    /// <summary>True while a child transcript is open.</summary>
    public bool IsTranscriptOpen => TranscriptSessionId is not null;

    /// <summary>Set the expansion flag explicitly.</summary>
    public void SetExpanded(bool expanded) => IsExpanded = expanded;

    /// <summary>Flip the expansion flag.</summary>
    public void ToggleExpanded() => IsExpanded = !IsExpanded;

    /// <summary>Move the selected child by <paramref name="delta" /> within <paramref name="count" /> rows.</summary>
    public void MoveSelection(int delta, int count)
    {
        if (count <= 0)
        {
            SelectedIndex = 0;
            return;
        }

        SelectedIndex = Math.Clamp(SelectedIndex + delta, 0, count - 1);
    }

    /// <summary>Select one child index within <paramref name="count" /> rows.</summary>
    public void SelectIndex(int index, int count)
    {
        SelectedIndex = count <= 0 ? 0 : Math.Clamp(index, 0, count - 1);
    }

    /// <summary>Clamp the selected child to the current entry count.</summary>
    public void ClampSelection(int count) => SelectIndex(SelectedIndex, count);

    /// <summary>Open the transcript for a known child session, expanding the card.</summary>
    public void OpenTranscript(string sessionId)
    {
        TranscriptSessionId = sessionId;
        TranscriptScroll = 0;
        IsExpanded = true;
    }

    /// <summary>Close the open transcript and reset its scroll offset.</summary>
    public void CloseTranscript()
    {
        TranscriptSessionId = null;
        TranscriptScroll = 0;
    }

    /// <summary>Clamp the transcript scroll offset to <c>[0 .. maxStart]</c>.</summary>
    public void ClampTranscriptScroll(int maxStart)
    {
        int max = Math.Max(0, maxStart);
        TranscriptScroll = Math.Clamp(TranscriptScroll, 0, max);
    }

    /// <summary>Move the transcript scroll by <paramref name="delta" /> within <c>[0 .. maxStart]</c>.</summary>
    public void ScrollTranscript(int delta, int maxStart)
    {
        int max = Math.Max(0, maxStart);
        TranscriptScroll = Math.Clamp(TranscriptScroll + delta, 0, max);
    }

    /// <summary>Set the transcript scroll offset clamped to <c>[0 .. maxStart]</c>.</summary>
    public void SetTranscriptScroll(int offset, int maxStart)
    {
        int max = Math.Max(0, maxStart);
        TranscriptScroll = Math.Clamp(offset, 0, max);
    }
}
