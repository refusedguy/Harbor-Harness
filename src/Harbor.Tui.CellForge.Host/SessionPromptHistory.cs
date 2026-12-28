using Harbor.Abstractions.Models.Identifiers;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Ui.App.Composer;

namespace Harbor.Tui.CellForge.Host;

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

    public SessionPromptHistory(ComposerController composer, IPromptHistoryStore store)
    {
        ArgumentNullException.ThrowIfNull(composer);
        ArgumentNullException.ThrowIfNull(store);
        _controller = new SessionPromptHistoryController(
            composer.StateController,
            store);
    }

    /// <summary>Rebinds the composer rail when the active session changed.</summary>
    internal void Sync(string sessionId) => _controller.Sync(sessionId);

    /// <summary>Records a submitted line against its session.</summary>
    internal void Record(string sessionId, string? text) => _controller.Record(sessionId, text);
}
