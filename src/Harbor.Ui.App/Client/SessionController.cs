using System.Collections.Immutable;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Sessions;
using Harbor.Ipc;
using Harbor.Ui.App.State;
using Microsoft.Extensions.Logging;

namespace Harbor.Ui.App.Client;

/// <summary>
///     Client-side session role: CRUD, tail-anchored paging, transcript reads,
///     hydration and the history cache used when an agent run starts. All reads
///     and writes cross <see cref="IHarborSessionClient" />; the daemon owns the
///     canonical session store.
/// </summary>
public sealed class SessionController
{
    private readonly IHarborSessionClient _client;
    private readonly HarborUiStore _store;
    private readonly Func<string, Maybe<IReadOnlyList<AgentMessage>>>? _externalHistoryCache;
    private readonly Func<long>? _externalHistoryGeneration;
    private readonly ILogger? _logger;
    private readonly Lock _historyLock = new();
    private readonly SessionHistoryPager _pager;
    private string? _cachedHistorySessionId;
    private ImmutableList<AgentMessage>? _cachedHistory;
    private HashSet<string>? _cachedHistoryIds;
    private long _cachedHistoryGeneration;
    private long _historyEpoch;
    private volatile bool _ready = true;
    private volatile string? _activeSessionId;
    private Session? _activeSession;

    /// <summary>Construct over the session role and shared UI store.</summary>
    public SessionController(
        IHarborSessionClient client,
        HarborUiStore store,
        Func<string, Maybe<IReadOnlyList<AgentMessage>>>? cachedHistory = null,
        Func<long>? historyGeneration = null,
        ILogger? logger = null)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _externalHistoryCache = cachedHistory;
        _externalHistoryGeneration = historyGeneration;
        _logger = logger;
        _pager = new SessionHistoryPager(client);
    }

    /// <summary>History paging state shared with renderer adapters.</summary>
    public SessionHistoryPager HistoryPager => _pager;

    /// <summary>Whether reads are exposed (false before attach bootstrap handshake).</summary>
    public bool IsReady => _ready;

    /// <summary>Set the attach readiness gate.</summary>
    public void SetReady(bool ready) => _ready = ready;

    /// <summary>Mark the attach handshake ready.</summary>
    public void MarkReady() => _ready = true;

    /// <summary>Active session id used as the fallback for events without one.</summary>
    public string? ActiveSessionId => _activeSessionId;

    /// <summary>Active session snapshot when one was bound.</summary>
    public Session? ActiveSession => Volatile.Read(ref _activeSession);

    /// <summary>Record the active session id without an RPC.</summary>
    public void SetActiveSession(string? sessionId)
    {
        _activeSessionId = sessionId;
        if (sessionId is null)
        {
            _activeSession = null;
        }
        else if (_activeSession is not null
            && !string.Equals(_activeSession.Id, sessionId, StringComparison.Ordinal))
        {
            _activeSession = null;
        }
    }

    /// <summary>Record the active session snapshot.</summary>
    public void SetActiveSession(Session session)
    {
        ArgumentNullException.ThrowIfNull(session);
        _activeSession = session;
        _activeSessionId = session.Id;
    }

    /// <summary>Resolve an existing session or create/resume one for attach.</summary>
    public Task<Result<Session>> ResolveAsync(
        string? sessionId,
        string directory,
        string agent,
        string provider,
        string model,
        bool newSession = false,
        CancellationToken ct = default) =>
        ResolveAsync(_client, sessionId, directory, agent, provider, model, newSession, ct);

    /// <summary>Resolve the attach session against a session role.</summary>
    public static async Task<Result<Session>> ResolveAsync(
        IHarborSessionClient client,
        string? sessionId,
        string directory,
        string agent,
        string provider,
        string model,
        bool newSession = false,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        if (!string.IsNullOrWhiteSpace(sessionId))
        {
            Result<Session> existing = await client.GetSessionAsync(sessionId, ct).ConfigureAwait(false);
            return existing.MapError(error => $"session '{sessionId}' not found: {error}");
        }

        if (!newSession)
        {
            Result<IReadOnlyList<Session>> listed = await client.ListSessionsAsync(ct).ConfigureAwait(false);
            if (!listed.IsSuccess)
            {
                return listed
                    .MapError(error => $"could not list sessions: {error}")
                    .ConvertFailure<Session>();
            }

            string normalizedDirectory = NormalizeDirectory(directory);
            Session? mostRecent = null;
            IReadOnlyList<Session> sessions = listed.Value;
            for (int i = 0; i < sessions.Count; i++)
            {
                Session candidate = sessions[i];
                if (candidate.IsSubagent()
                    || !string.Equals(NormalizeDirectory(candidate.Directory), normalizedDirectory, StringComparison.Ordinal))
                {
                    continue;
                }

                if (mostRecent is null || candidate.UpdatedAt > mostRecent.UpdatedAt)
                {
                    mostRecent = candidate;
                }
            }

            if (mostRecent is not null)
            {
                return Result.Success(mostRecent);
            }
        }

        return await client.CreateSessionAsync(directory, agent, provider, model, ct).ConfigureAwait(false);
    }

    /// <summary>Create a new session.</summary>
    public Task<Result<Session>> CreateAsync(
        string directory, string agentName, string providerId, string modelId, CancellationToken ct = default) =>
        _client.CreateSessionAsync(directory, agentName, providerId, modelId, ct);

    /// <summary>Read one session by id.</summary>
    public Task<Result<Session>> GetAsync(string sessionId, CancellationToken ct = default) =>
        _client.GetSessionAsync(sessionId, ct);

    /// <summary>List sessions, optionally filtered to one project.</summary>
    public async Task<Result<IReadOnlyList<Session>>> ListAsync(
        string? projectId = null, CancellationToken ct = default)
    {
        if (!_ready)
        {
            return Result.Success<IReadOnlyList<Session>>([]);
        }

        Result<IReadOnlyList<Session>> listed = await _client.ListSessionsAsync(ct).ConfigureAwait(false);
        if (listed.IsFailure || string.IsNullOrEmpty(projectId))
        {
            return listed;
        }

        return Result.Success<IReadOnlyList<Session>>(
            listed.Value.Where(session => string.Equals(session.ProjectId, projectId, StringComparison.Ordinal)).ToArray());
    }

    /// <summary>Delete a session.</summary>
    public Task<Result> DeleteAsync(string sessionId, CancellationToken ct = default) =>
        _client.DeleteSessionAsync(sessionId, ct);

    /// <summary>Persist updated session metadata.</summary>
    public Task<Result> UpdateAsync(Session session, CancellationToken ct = default) =>
        _client.UpdateSessionAsync(session, ct);

    /// <summary>Appending messages is not supported over an attach client.</summary>
    public Task<Result> AppendMessageAsync(string sessionId, AgentMessage message, CancellationToken ct = default) =>
        Task.FromResult(Result.Failure("Appending messages is not supported over IPC attach."));

    /// <summary>Updating messages is not supported over an attach client.</summary>
    public Task<Result> UpdateMessageAsync(string sessionId, AgentMessage message, CancellationToken ct = default) =>
        Task.FromResult(Result.Failure("Updating messages is not supported over IPC attach."));

    /// <summary>Read one tail-anchored page of session messages.</summary>
    public async Task<Result<SessionMessagePage>> GetMessagesPageAsync(
        string sessionId,
        int limit,
        string? beforeMessageId = null,
        CancellationToken ct = default)
    {
        if (!_ready)
        {
            return Result.Success(new SessionMessagePage(Array.Empty<AgentMessage>(), false, null));
        }

        return await _client.GetMessagesPageAsync(sessionId, limit, beforeMessageId, ct).ConfigureAwait(false);
    }

    /// <summary>Read all messages for a session.</summary>
    public async Task<Result<IReadOnlyList<AgentMessage>>> GetMessagesAsync(
        string sessionId, CancellationToken ct = default)
    {
        if (!_ready)
        {
            return Result.Success<IReadOnlyList<AgentMessage>>([]);
        }

        return await _client.GetMessagesAsync(sessionId, ct).ConfigureAwait(false);
    }

    /// <summary>Read the session transcript with integrity metadata.</summary>
    public async Task<Result<SessionTranscript>> GetTranscriptAsync(
        string sessionId, CancellationToken ct = default)
    {
        if (!_ready)
        {
            return Result.Success(new SessionTranscript(
                Array.Empty<AgentMessage>(),
                new TranscriptIntegrity(0, false, Array.Empty<ToolCallPart>())));
        }

        Result<SessionMessagePage> page = await _client
            .GetMessagesPageAsync(sessionId, SessionHistoryPager.DefaultPageSize, null, ct)
            .ConfigureAwait(false);
        return page.Map(ToTranscript);
    }

    /// <summary>Read aggregated stats for a session.</summary>
    public async Task<Result<SessionMetadata>> GetStatsAsync(
        string sessionId, CancellationToken ct = default)
    {
        Result<SessionStatsInfo> stats = await _client.GetSessionStatsAsync(sessionId, ct).ConfigureAwait(false);
        if (stats.IsSuccess)
        {
            return Result.Success(stats.Value.Metadata);
        }

        if (!stats.Error.StartsWith(HarborClientErrors.Unsupported, StringComparison.Ordinal))
        {
            return stats.ConvertFailure<SessionMetadata>();
        }

        Result<Session> session = await _client.GetSessionAsync(sessionId, ct).ConfigureAwait(false);
        return session.Map(bound => bound.Metadata);
    }

    /// <summary>Updating session stats is not supported over an attach client.</summary>
    public Task<Result> UpdateStatsAsync(
        string sessionId, SessionMetadata metadata, CancellationToken ct = default) =>
        Task.FromResult(Result.Failure("Updating session stats is not supported over IPC attach."));

    /// <summary>Record the tail page in the shared history pager.</summary>
    public void RecordPagedHistory(string sessionId, SessionMessagePage page) => _pager.Record(sessionId, page);

    /// <summary>Reset the shared history pager.</summary>
    public void ResetPagedHistory() => _pager.Reset();

    /// <summary>Drop the agent-start history cache after a connection change.</summary>
    public void InvalidateHistoryCache()
    {
        lock (_historyLock)
        {
            _cachedHistorySessionId = null;
            _cachedHistory = null;
            _cachedHistoryIds = null;
            _cachedHistoryGeneration = 0;
            _historyEpoch++;
        }
    }

    /// <summary>
    ///     Load or reuse the history an AgentStarted event carries. The cache
    ///     is one session wide, exactly like the attach event adapter before it;
    ///     a reconnect or session switch invalidates it.
    /// </summary>
    public async Task<IReadOnlyList<AgentMessage>> GetHistoryForAgentAsync(
        string sessionId, CancellationToken ct = default)
    {
        long generation = _externalHistoryGeneration?.Invoke() ?? 0L;
        long epoch = Volatile.Read(ref _historyEpoch);
        lock (_historyLock)
        {
            if (_cachedHistory is not null
                && string.Equals(_cachedHistorySessionId, sessionId, StringComparison.Ordinal)
                && _cachedHistoryGeneration == generation
                && _historyEpoch == epoch)
            {
                return _cachedHistory;
            }
        }

        Maybe<IReadOnlyList<AgentMessage>> external = _externalHistoryCache?.Invoke(sessionId) ?? Maybe<IReadOnlyList<AgentMessage>>.None;
        if (external.HasValue)
        {
            StoreHistory(sessionId, external.Value, generation, epoch);
            return external.Value;
        }

        try
        {
            Result<IReadOnlyList<AgentMessage>> messages = await _client
                .GetMessagesAsync(sessionId, ct)
                .ConfigureAwait(false);
            if (messages.IsSuccess)
            {
                long afterGeneration = _externalHistoryGeneration?.Invoke() ?? 0L;
                long afterEpoch = Volatile.Read(ref _historyEpoch);
                if (afterGeneration == generation && afterEpoch == epoch)
                {
                    StoreHistory(sessionId, messages.Value, afterGeneration, afterEpoch);
                }

                return messages.Value;
            }

            if (_logger is not null)
            {
                HarborClientHostLog.HistoryFetchFailed(_logger);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (_logger is not null)
            {
                HarborClientHostLog.HistoryFetchFailed(_logger);
            }
        }

        return Array.Empty<AgentMessage>();
    }

    /// <summary>Append a finalized message to the cached history when it matches.</summary>
    public void RememberHistoryMessage(string sessionId, AgentMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        lock (_historyLock)
        {
            if (_cachedHistory is null
                || !string.Equals(_cachedHistorySessionId, sessionId, StringComparison.Ordinal))
            {
                return;
            }

            if (!string.IsNullOrEmpty(message.Id)
                && _cachedHistoryIds is not null
                && !_cachedHistoryIds.Add(message.Id))
            {
                return;
            }

            _cachedHistory = _cachedHistory.Add(message);
        }
    }

    /// <summary>Hydrate the shared store with a session and transcript.</summary>
    public void Hydrate(
        Session session,
        ImmutableArray<ChatLine> lines,
        int scrollOffset,
        IReadOnlyList<AgentMessage>? history = null,
        SessionMetadata? usage = null) =>
        SessionHydration.Hydrate(_store, session, lines, scrollOffset, history, usage);

    private void StoreHistory(
        string sessionId, IReadOnlyList<AgentMessage> history, long generation, long epoch)
    {
        ImmutableList<AgentMessage> immutable = history as ImmutableList<AgentMessage>
            ?? ImmutableList.CreateRange(history);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (AgentMessage message in immutable)
        {
            if (!string.IsNullOrEmpty(message.Id))
            {
                ids.Add(message.Id);
            }
        }

        lock (_historyLock)
        {
            if (_historyEpoch != epoch && Volatile.Read(ref _historyEpoch) != epoch)
            {
                return;
            }

            _cachedHistorySessionId = sessionId;
            _cachedHistory = immutable;
            _cachedHistoryIds = ids;
            _cachedHistoryGeneration = generation;
        }
    }

    private static SessionTranscript ToTranscript(SessionMessagePage page)
    {
        IReadOnlyList<AgentMessage> messages = page.Messages;
        IReadOnlyList<ToolCallPart> unclosed = TranscriptInspector.FindUnclosedToolCalls(messages);
        IReadOnlyList<AgentMessage> closed = TranscriptInspector.CloseUnclosedToolCalls(messages);
        return new SessionTranscript(closed, new TranscriptIntegrity(0, false, unclosed));
    }

    private static string NormalizeDirectory(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory))
        {
            return string.Empty;
        }

        string trimmed = directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return trimmed.Length == 0 ? directory : trimmed;
    }
}
