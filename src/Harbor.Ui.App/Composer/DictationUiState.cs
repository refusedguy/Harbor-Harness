namespace Harbor.Ui.App.Composer;

/// <summary>Visible state of one dictation session.</summary>
public enum DictationStatus
{
    /// <summary>No session; no indicator is shown.</summary>
    Idle,

    /// <summary>Audio is being captured; no transcript yet.</summary>
    Listening,

    /// <summary>A partial or final transcript is being applied.</summary>
    Transcribing,

    /// <summary>The session failed; <see cref="DictationUiState.Error"/> explains why.</summary>
    Error,
}

/// <summary>
/// Domain-neutral transcript state for a prompt composer (ADR-088 S7, moved
/// from CellForge primitives into Harbor.Ui.App). The host supplies transcripts
/// and decides when to start; this immutable record owns the baseline, the
/// in-flight partial, the commit count and the status. Messages that drive it
/// through <see cref="ComposerReducer"/> stay pure; the speech backend lifetime
/// lives in <see cref="ComposerStateController"/>.
/// </summary>
public sealed record DictationUiState
{
    /// <summary>The shared idle state with an empty baseline.</summary>
    public static readonly DictationUiState Empty = new();

    /// <summary>Pre-dictation text, restored by <see cref="Cancel"/>.</summary>
    public string Baseline { get; init; } = string.Empty;

    /// <summary>Current in-flight partial transcript.</summary>
    public string Partial { get; init; } = string.Empty;

    /// <summary>Failure message when <see cref="Status"/> is <see cref="DictationStatus.Error"/>; otherwise null.</summary>
    public string? Error { get; init; }

    /// <summary>Current status of the session.</summary>
    public DictationStatus Status { get; init; } = DictationStatus.Idle;

    /// <summary>Number of final transcripts committed. Never more than one per session.</summary>
    public int CommitCount { get; init; }

    /// <summary>True while a session owns the composer text.</summary>
    public bool IsActive => Status is DictationStatus.Listening or DictationStatus.Transcribing;

    /// <summary>
    /// Short glyph-free label for the status indicator: empty when idle,
    /// otherwise "listening", "transcribing" or "error".
    /// </summary>
    public string StatusLabel => Status switch
    {
        DictationStatus.Listening => "listening",
        DictationStatus.Transcribing => "transcribing",
        DictationStatus.Error => "error",
        _ => "",
    };

    /// <summary>
    /// Text the composer should display right now: baseline plus the current
    /// partial while active, baseline otherwise (including on error and cancel).
    /// </summary>
    public string Text => IsActive ? Join(Baseline, Partial) : Baseline;

    /// <summary>Create an idle dictation state with the given baseline text.</summary>
    public static DictationUiState Idle(string? baseline = null) =>
        string.IsNullOrEmpty(baseline) ? Empty : new DictationUiState { Baseline = baseline };

    /// <summary>
    /// Starts a session from the current composer text.
    /// </summary>
    /// <param name="baseline">Composer text to restore on cancel.</param>
    /// <param name="agentStreaming">True when the agent is streaming; dictation is refused then.</param>
    /// <param name="next">Next state on success; unchanged state on refusal.</param>
    /// <param name="rejection">Actionable message when the start is refused; null on success.</param>
    /// <returns>True when the session started.</returns>
    public bool TryStart(string? baseline, bool agentStreaming, out DictationUiState next, out string? rejection)
    {
        next = this;
        if (agentStreaming)
        {
            rejection = "Dictation is unavailable while the agent is streaming.";
            return false;
        }

        if (IsActive)
        {
            rejection = "Dictation is already running.";
            return false;
        }

        next = this with
        {
            Baseline = baseline ?? string.Empty,
            Partial = string.Empty,
            Error = null,
            Status = DictationStatus.Listening,
        };
        rejection = null;
        return true;
    }

    /// <summary>
    /// Applies a partial transcript. Each call recomputes from the baseline, so
    /// a later update replaces the earlier one instead of appending to it.
    /// Ignored when no session is active.
    /// </summary>
    public DictationUiState AcceptPartial(string? transcript) =>
        IsActive
            ? this with { Partial = transcript ?? string.Empty, Status = DictationStatus.Transcribing }
            : this;

    /// <summary>
    /// Commits the final transcript and ends the session. Only the first call
    /// in a session commits; later calls are ignored.
    /// </summary>
    public DictationUiState AcceptFinal(string? transcript)
    {
        if (!IsActive)
        {
            return this;
        }

        return this with
        {
            Baseline = Join(Baseline, transcript ?? string.Empty),
            Partial = string.Empty,
            Error = null,
            Status = DictationStatus.Idle,
            CommitCount = CommitCount + 1,
        };
    }

    /// <summary>
    /// Ends the session without committing, restoring the pre-dictation text.
    /// Also clears an error state so the indicator disappears.
    /// </summary>
    public DictationUiState Cancel() =>
        !IsActive && Status != DictationStatus.Error
            ? this
            : this with { Partial = string.Empty, Error = null, Status = DictationStatus.Idle };

    /// <summary>
    /// Marks the active session as failed. The composer falls back to the
    /// baseline while the indicator shows "error" with <paramref name="message"/>.
    /// </summary>
    public DictationUiState Fail(string message) =>
        IsActive
            ? this with { Partial = string.Empty, Error = message ?? string.Empty, Status = DictationStatus.Error }
            : this;

    private static string Join(string baseline, string transcript)
    {
        if (baseline.Length == 0)
        {
            return transcript;
        }

        return transcript.Length == 0 ? baseline : baseline + " " + transcript;
    }
}
