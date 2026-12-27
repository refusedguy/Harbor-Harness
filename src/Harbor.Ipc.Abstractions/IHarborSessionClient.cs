using CSharpFunctionalExtensions;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Sessions;
using Harbor.Ipc.Protocol;

namespace Harbor.Ipc;

/// <summary>
///     Session role: session CRUD, history paging/transcript, stats, lineage,
///     fork, rewind, retitle and search.
/// </summary>
public interface IHarborSessionClient
{
    /// <summary>Create a new session and persist it.</summary>
    Task<Result<Session>> CreateSessionAsync(
        string dir,
        string agent,
        string provider,
        string model,
        CancellationToken ct = default);

    /// <summary>List all sessions.</summary>
    Task<Result<IReadOnlyList<Session>>> ListSessionsAsync(CancellationToken ct = default);

    /// <summary>Get a session by id.</summary>
    Task<Result<Session>> GetSessionAsync(string sessionId, CancellationToken ct = default);

    /// <summary>Delete a session and all of its messages.</summary>
    Task<Result> DeleteSessionAsync(string sessionId, CancellationToken ct = default);

    /// <summary>Persist updated metadata for an existing session.</summary>
    Task<Result> UpdateSessionAsync(Session session, CancellationToken ct = default);

    /// <summary>Get all messages for a session in chronological order.</summary>
    Task<Result<IReadOnlyList<AgentMessage>>> GetMessagesAsync(string sessionId, CancellationToken ct = default);

    /// <summary>
    ///     Read one tail-anchored page of a session's message surface. The
    ///     default implementation slices <see cref="GetMessagesAsync" />; clients
    ///     that can page on the server override it to avoid transferring history.
    /// </summary>
    async Task<Result<SessionMessagePage>> GetMessagesPageAsync(
        string sessionId,
        int limit,
        string? beforeMessageId = null,
        CancellationToken ct = default)
    {
        if (limit <= 0)
        {
            return Result.Failure<SessionMessagePage>("Page limit must be greater than zero.");
        }

        Result<IReadOnlyList<AgentMessage>> all = await GetMessagesAsync(sessionId, ct).ConfigureAwait(false);
        return all.Bind(messages => MessagePageSlicer.Slice(messages, limit, beforeMessageId));
    }

    /// <summary>Read one page of sessions, optionally filtered by project.</summary>
    Task<Result<SessionPage>> ListSessionsPageAsync(
        SessionListQuery query,
        CancellationToken ct = default) =>
        HarborClientErrors.UnsupportedAsync<SessionPage>(nameof(ListSessionsPageAsync));

    /// <summary>Read aggregated usage/cost metadata for a session.</summary>
    Task<Result<SessionStatsInfo>> GetSessionStatsAsync(
        string sessionId,
        CancellationToken ct = default) =>
        HarborClientErrors.UnsupportedAsync<SessionStatsInfo>(nameof(GetSessionStatsAsync));

    /// <summary>Read the session lineage tree rooted at a session.</summary>
    Task<Result<SessionTreeResult>> GetSessionTreeAsync(
        string sessionId,
        CancellationToken ct = default) =>
        HarborClientErrors.UnsupportedAsync<SessionTreeResult>(nameof(GetSessionTreeAsync));

    /// <summary>Fork a session at a message boundary (or the tail when null).</summary>
    Task<Result<Session>> ForkSessionAsync(
        string sessionId,
        string? messageId = null,
        CancellationToken ct = default) =>
        HarborClientErrors.UnsupportedAsync<Session>(nameof(ForkSessionAsync));

    /// <summary>Rewind a session's surface to the given message id.</summary>
    Task<Result<int>> RewindSessionAsync(
        string sessionId,
        string messageId,
        CancellationToken ct = default) =>
        HarborClientErrors.UnsupportedAsync<int>(nameof(RewindSessionAsync));

    /// <summary>Set or regenerate a session's title.</summary>
    Task<Result<Session>> RetitleSessionAsync(
        string sessionId,
        string title,
        CancellationToken ct = default) =>
        HarborClientErrors.UnsupportedAsync<Session>(nameof(RetitleSessionAsync));

    /// <summary>Search sessions by text, optionally scoped to a project.</summary>
    Task<Result<IReadOnlyList<Session>>> SearchSessionsAsync(
        string query,
        int limit = 50,
        string? projectId = null,
        CancellationToken ct = default) =>
        HarborClientErrors.UnsupportedAsync<IReadOnlyList<Session>>(nameof(SearchSessionsAsync));

    /// <summary>Read a session transcript together with its integrity report.</summary>
    Task<Result<SessionTranscriptResult>> GetTranscriptAsync(
        string sessionId,
        CancellationToken ct = default) =>
        HarborClientErrors.UnsupportedAsync<SessionTranscriptResult>(nameof(GetTranscriptAsync));
}
