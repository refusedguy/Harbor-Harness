using Harbor.Abstractions.Models;

namespace Harbor.Abstractions.Sessions;

/// <summary>
///     One page of a session's message surface, ordered oldest first inside the
///     page. <see cref="NextCursor" /> names the oldest message on the page; pass
///     it as <c>beforeMessageId</c> to load the page before this one.
/// </summary>
/// <param name="Messages">Messages in chronological order.</param>
/// <param name="HasEarlier">True when the surface holds messages before this page.</param>
/// <param name="NextCursor">Id of the page's oldest message, or null for an empty page.</param>
public sealed record SessionMessagePage(
    IReadOnlyList<AgentMessage> Messages,
    bool HasEarlier,
    string? NextCursor);

/// <summary>
///     Optional session-store capability: read the history in tail-anchored
///     pages instead of materializing the whole surface. A store that does not
///     implement this keeps the full-read path through
///     <see cref="ISessionStore.GetMessagesAsync" />.
/// </summary>
public interface IPagedSessionStore
{
    /// <summary>
    ///     Read one page of a session's message surface. A null
    ///     <paramref name="beforeMessageId" /> requests the newest page;
    ///     otherwise the page ends just before that message.
    /// </summary>
    /// <param name="sessionId">The session id.</param>
    /// <param name="limit">Maximum messages to return; must be positive.</param>
    /// <param name="beforeMessageId">Cursor from the previous page, or null for the tail.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The page, or failure when the session or cursor does not exist.</returns>
    public Task<Result<SessionMessagePage>> GetMessagesPageAsync(
        string sessionId,
        int limit,
        string? beforeMessageId = null,
        CancellationToken ct = default);
}
