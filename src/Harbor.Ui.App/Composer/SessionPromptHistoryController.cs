namespace Harbor.Ui.App.Composer;

/// <summary>
///     Narrow port over the session-scoped prompt history backing store
///     (ADR-088 S7). The renderer-neutral session binding lives in
///     <see cref="SessionPromptHistoryController"/>; the CLI composition root
///     adapts the infrastructure store to this port.
/// </summary>
public interface IPromptHistoryStore
{
    /// <summary>Record one submitted prompt for a session; trims and drops blanks.</summary>
    void Record(string sessionId, string? text);

    /// <summary>Number of remembered prompts for the session.</summary>
    int Count(string sessionId);

    /// <summary>Entry at <paramref name="indexFromNewest"/> (0 = newest); null when absent.</summary>
    string? At(string sessionId, int indexFromNewest);
}

/// <summary>
///     Owns the session boundary of the composer prompt history: records
///     submitted lines against the active session and refills the composer's
///     readline rail whenever the active session changes, so Up/Down can never
///     recall a prompt from another conversation (ADR-088 S7 moved this logic
///     out of the CLI REPL).
/// </summary>
public sealed class SessionPromptHistoryController
{
    private readonly ComposerStateController _composer;
    private readonly IPromptHistoryStore _store;
    private string? _boundSessionId;

    public SessionPromptHistoryController(ComposerStateController composer, IPromptHistoryStore store)
    {
        _composer = composer ?? throw new ArgumentNullException(nameof(composer));
        _store = store ?? throw new ArgumentNullException(nameof(store));
    }

    /// <summary>
    /// Rebinds the composer rail when the active session changed. The rail is
    /// cleared first, so a prompt from the previous conversation cannot leak
    /// into the new one.
    /// </summary>
    public void Sync(string sessionId)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        if (string.Equals(_boundSessionId, sessionId, StringComparison.Ordinal))
        {
            return;
        }

        _boundSessionId = sessionId;
        Populate(sessionId);
    }

    /// <summary>Records a submitted line against its session (trims, ignores blank).</summary>
    public void Record(string sessionId, string? text)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        _store.Record(sessionId, text?.Trim());
    }

    private void Populate(string sessionId)
    {
        int count = _store.Count(sessionId);
        var entries = new List<string>(Math.Max(0, count));
        for (int indexFromNewest = count - 1; indexFromNewest >= 0; indexFromNewest--)
        {
            string? entry = _store.At(sessionId, indexFromNewest);
            if (entry is not null)
            {
                entries.Add(entry);
            }
        }

        _composer.SyncHistory(entries);
    }
}
