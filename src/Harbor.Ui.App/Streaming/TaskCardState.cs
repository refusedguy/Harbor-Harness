using System.Text;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;

namespace Harbor.Ui.App.Streaming;

/// <summary>
/// Live display state of one running <c>task</c> card ([UX5] #265):
/// child-tool tallies for the finish suffix, the currently running child
/// (or retry) for the live header suffix, and the buffered child transcript
/// revealed on expand. The child run itself is untouched — this only observes
/// bus events. Renderer-neutral: owned by the streaming slice, painted by the
/// task card through the shared <see cref="ToolCallCardState" />.
/// </summary>
public sealed class TaskCardState
{
    internal const int MaxTranscriptChars = 8000;
    internal const int MaxTranscriptLines = 200;
    internal const string TranscriptTruncatedMarker = "…[transcript truncated]";
    internal const string TranscriptSeparator = "\n───\n";

    /// <summary>One live child tool call inside the task window.</summary>
    public readonly record struct ChildRun(string ToolName, string Summary);

    /// <summary>Child tool calls that finished inside the task window.</summary>
    public int CompletedChildCalls { get; private set; }

    /// <summary>Currently running child calls, keyed by tool call id.</summary>
    public Dictionary<string, ChildRun> Running { get; } = new(StringComparer.Ordinal);

    /// <summary>Most recent child tool name (suffix fallback and retry line).</summary>
    public string LastChildTool { get; private set; } = string.Empty;

    /// <summary>Current retry attempt (1-based), or null when not retrying.</summary>
    public int? RetryAttempt { get; private set; }

    /// <summary>Current retry budget, or null when not retrying.</summary>
    public int? RetryMax { get; private set; }

    /// <summary>Flushed transcript lines (including the marker/tally lines).</summary>
    public StringBuilder Transcript { get; } = new();

    /// <summary>Number of lines appended to <see cref="Transcript" />.</summary>
    public int TranscriptLines { get; private set; }

    /// <summary>True once the transcript hit the char/line cap.</summary>
    public bool TranscriptTruncated { get; private set; }

    private readonly StringBuilder _pendingText = new();

    /// <summary>Appends one transcript line, truncating at the line/char caps.</summary>
    public void AppendTranscript(string line)
    {
        if (TranscriptTruncated)
        {
            return;
        }

        if (TranscriptLines >= MaxTranscriptLines || Transcript.Length + line.Length + 1 > MaxTranscriptChars)
        {
            MarkTranscriptTruncated();
            return;
        }

        Transcript.AppendLine(line);
        TranscriptLines++;
    }

    /// <summary>Flushes buffered child text as one transcript paragraph.</summary>
    public bool FlushPendingText()
    {
        if (_pendingText.Length == 0)
        {
            return false;
        }

        string text = _pendingText.ToString().Trim();
        _pendingText.Clear();
        if (text.Length == 0)
        {
            return false;
        }

        AppendTranscript(text);
        return true;
    }

    /// <summary>Buffers one child text delta for the expand transcript.</summary>
    public void AppendText(string text)
    {
        if (string.IsNullOrEmpty(text) || TranscriptTruncated)
        {
            return;
        }

        int room = MaxTranscriptChars - Transcript.Length - _pendingText.Length;
        if (room <= 0)
        {
            MarkTranscriptTruncated();
            return;
        }

        _pendingText.Append(text.Length <= room ? text : text[..room]);
        if (text.Length > room)
        {
            MarkTranscriptTruncated();
        }
    }

    /// <summary>Child sub-agent session announced itself — transcript header line.</summary>
    public void NoteSubagentStart(string sessionId) =>
        AppendTranscript($"◇ sub-agent {ShortId(sessionId)} started");

    /// <summary>A child tool started inside the task window.</summary>
    public void StartChild(string childId, string toolName, string? summary)
    {
        _ = FlushPendingText();
        Running[childId] = new ChildRun(toolName, summary ?? string.Empty);
        LastChildTool = toolName;
        RetryAttempt = null;
        RetryMax = null;
    }

    /// <summary>Closes one child transcript line; false when the child was never tracked.</summary>
    public bool TryEndChild(string childId, bool isError, TimeSpan elapsed)
    {
        if (!Running.Remove(childId, out ChildRun run))
        {
            return false;
        }

        _ = FlushPendingText();
        string outcome = isError ? "error" : "ok";
        string duration = ToolResultBody.FormatDuration(elapsed < TimeSpan.Zero ? TimeSpan.Zero : elapsed);
        AppendTranscript(string.IsNullOrEmpty(run.Summary)
            ? $"⚙ {run.ToolName} → {outcome} · {duration}"
            : $"⚙ {run.ToolName} {run.Summary} → {outcome} · {duration}");
        CompletedChildCalls++;
        RetryAttempt = null;
        RetryMax = null;
        return true;
    }

    /// <summary>Retry scheduled inside the task window.</summary>
    public void NoteRetry(int attempt, int maxAttempts)
    {
        RetryAttempt = attempt;
        RetryMax = maxAttempts;
        AppendTranscript(LastChildTool.Length > 0
            ? $"↻ retry {attempt}/{maxAttempts} {LastChildTool}"
            : $"↻ retry {attempt}/{maxAttempts}");
    }

    /// <summary>
    ///     Live header suffix for the running task card: retry red suffix, single
    ///     running child, multi-running child tally, completed tally, or null.
    /// </summary>
    public (string? Suffix, bool IsError) BuildLiveSuffix(string taskToolName)
    {
        if (RetryAttempt is { } attempt && RetryMax is { } max)
        {
            string tool = LastChildTool.Length > 0 ? LastChildTool : taskToolName;
            return ($"↻ {tool} {attempt}/{max}", true);
        }

        if (Running.Count == 1)
        {
            ChildRun run = Running.Values.First();
            return (string.IsNullOrEmpty(run.Summary)
                ? $"› {run.ToolName}"
                : $"› {run.ToolName} {TrimSuffix(run.Summary, 32)}", false);
        }

        if (Running.Count > 1)
        {
            return ($"› {LastChildTool} +{Running.Count - 1}", false);
        }

        if (CompletedChildCalls > 0)
        {
            return ($"· {CompletedChildCalls} toolcall{(CompletedChildCalls == 1 ? string.Empty : "s")}", false);
        }

        return (null, false);
    }

    /// <summary>Finished task body: transcript (if any) followed by the tool output.</summary>
    public string BuildFinalBody(string output)
    {
        _ = FlushPendingText();
        return Transcript.Length > 0
            ? Transcript.ToString().TrimEnd('\n') + TranscriptSeparator + output
            : output;
    }

    /// <summary>Finished task header tally suffix (null when no child call finished).</summary>
    public string? BuildFinalSuffix() =>
        CompletedChildCalls > 0
            ? $"· {CompletedChildCalls} toolcall{(CompletedChildCalls == 1 ? string.Empty : "s")}"
            : null;

    private void MarkTranscriptTruncated()
    {
        if (TranscriptTruncated)
        {
            return;
        }

        TranscriptTruncated = true;
        Transcript.AppendLine(TranscriptTruncatedMarker);
        TranscriptLines++;
    }

    private static string TrimSuffix(string text, int max)
    {
        if (text.Length <= max)
        {
            return text;
        }

        return text[..(max - 1)] + "…";
    }

    private static string ShortId(string sessionId) =>
        sessionId.Length <= 8 ? sessionId : sessionId[..8];
}
