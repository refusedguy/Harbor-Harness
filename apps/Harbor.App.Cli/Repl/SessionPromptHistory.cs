using Harbor.Abstractions.Models.Identifiers;
using Harbor.Tui.CellForge.Rendering;
using Store = Harbor.Tools.Builtin.SessionPromptHistory;

namespace Harbor.App.Cli.Repl;

/// <summary>
///     Owns the CellForge REPL's session-scoped prompt history: the bounded
///     backing store, the currently bound session id, and refilling the
///     composer's readline rail whenever the active session changes.
/// </summary>
/// <remarks>
///     #3111: the composer owns the readline walk (draft save/restore), but
///     its rail is in-memory and survives a session switch unchanged. This
///     owner is the session boundary: submits are recorded against the active
///     <see cref="SessionId" /> and the rail is refilled from the store whenever
///     that id changes, so Up/Down can only ever recall prompts from the
///     conversation being viewed.
/// </remarks>
internal sealed class SessionPromptHistory(ComposerController composer)
{
    private readonly Store _store = new();

    /// <summary>Last session id the composer rail was populated for.</summary>
    private string? _boundSessionId;

    /// <summary>
    ///     Rebinds the composer rail when the active session changed. Called
    ///     on every input event so every switch path (palette, quick-switch
    ///     chord, new session) is covered in one place — no edit to the switch
    ///     manager itself. The rail is cleared first, so an unrecoverable
    ///     prompt from the previous conversation cannot leak into the new one.
    /// </summary>
    internal void Sync(string sessionId)
    {
        if (string.Equals(_boundSessionId, sessionId, StringComparison.Ordinal))
        {
            return;
        }

        _boundSessionId = sessionId;
        Populate(sessionId);
    }

    /// <summary>
    ///     Records a submitted line against its session. Trims like the
    ///     composer rail does, so the two stay in step; blank lines are ignored
    ///     by <see cref="Harbor.Tools.Builtin.SessionPromptHistory.Record" />
    ///     itself.
    /// </summary>
    internal void Record(string sessionId, string? text) =>
        _store.Record(SessionId.Create(sessionId), text?.Trim());

    /// <summary>
    ///     Refills the composer's readline rail from the session store. Reads
    ///     through <see cref="Harbor.Tools.Builtin.SessionPromptHistory.At" />
    ///     (index from newest) and pushes oldest-first, so the rail's newest
    ///     entry is the last prompt submitted in this session — exactly what Up
    ///     recalls first.
    /// </summary>
    private void Populate(string sessionId)
    {
        composer.History.Clear();
        var id = SessionId.Create(sessionId);
        int count = _store.Count(id);
        for (int indexFromNewest = count - 1; indexFromNewest >= 0; indexFromNewest--)
        {
            string? entry = _store.At(id, indexFromNewest);
            if (entry is not null)
            {
                composer.History.Push(entry);
            }
        }
    }
}
