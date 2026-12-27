using Harbor.Abstractions.Models.Identifiers;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Ui.App.Composer;
using Store = Harbor.Tools.Builtin.SessionPromptHistory;

namespace Harbor.App.Cli.Repl;

/// <summary>
///     CLI/wiring adapter for session-scoped composer prompt history (ADR-088
///     S7). The renderer-neutral session binding and rail refill live in
///     <see cref="SessionPromptHistoryController"/>; this adapter only binds the
///     infrastructure backing store to the <see cref="IPromptHistoryStore"/>
///     port and keeps the existing runner seam.
/// </summary>
internal sealed class SessionPromptHistory
{
    private readonly SessionPromptHistoryController _controller;

    public SessionPromptHistory(ComposerController composer)
    {
        ArgumentNullException.ThrowIfNull(composer);
        _controller = new SessionPromptHistoryController(
            composer.StateController,
            new BuiltinPromptHistoryStore());
    }

    /// <summary>Rebinds the composer rail when the active session changed.</summary>
    internal void Sync(string sessionId) => _controller.Sync(sessionId);

    /// <summary>Records a submitted line against its session.</summary>
    internal void Record(string sessionId, string? text) => _controller.Record(sessionId, text);

    private sealed class BuiltinPromptHistoryStore : IPromptHistoryStore
    {
        private readonly Store _store = new();

        public void Record(string sessionId, string? text) =>
            _store.Record(SessionId.Create(sessionId), text);

        public int Count(string sessionId) => _store.Count(SessionId.Create(sessionId));

        public string? At(string sessionId, int indexFromNewest) =>
            _store.At(SessionId.Create(sessionId), indexFromNewest);
    }
}
