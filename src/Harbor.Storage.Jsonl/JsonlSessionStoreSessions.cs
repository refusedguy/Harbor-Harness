// JsonlSessionStoreSessions.cs — session lifecycle and stats of the JSONL store.
//
// Core CRUD for the session record itself: create/read/list/update/delete
// plus the derived stats fold. Message records live in
// JsonlSessionStoreMessages.cs; the collaborators own the lock strip, the
// caches and the write policy.

using Harbor.Storage.Shared;

namespace Harbor.Storage.Jsonl;

public sealed partial class JsonlSessionStore
{
    /// <summary>
    ///     Create a new session and write its header to the JSONL file.
    /// </summary>
    /// <remarks>
    ///     <b>CT note (§3.4):</b> the supplied <paramref name="ct" /> is
    ///     observed via <see cref="CancellationToken.ThrowIfCancellationRequested" />
    ///     before the directory-create and file-write.
    ///     <c>Directory.CreateDirectory</c> is synchronous I/O that does not accept
    ///     a CT; the header append itself is CT-aware (<c>File.AppendAllBytesAsync</c>).
    ///     <b>ROP-B П.11:</b> the whole body rides <see cref="Result.Try" />
    ///     with <see cref="Harbor.Abstractions.Results.ResultErrors.Message" />,
    ///     so cancellation propagates as <see cref="OperationCanceledException" />
    ///     instead of being masked as a store failure ("Operation was cancelled."
    ///     used to surface as a red session error for an Esc press).
    /// </remarks>
    public Task<Result<Session>> CreateAsync(
        string directory,
        string agentName,
        string providerId,
        string modelId,
        CancellationToken ct = default)
    {
        return Result.Try(async () =>
        {
            ct.ThrowIfCancellationRequested();
            var session = Session.Create(directory, agentName, providerId, modelId);
            string sessionFile = SessionFilePaths.GetSessionFilePath(_rootDirectory, session.Id);

            var semaphore = await _sessionLocks.AcquireAsync(session.Id, ct).ConfigureAwait(false);
            await semaphore.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                ct.ThrowIfCancellationRequested();
                Directory.CreateDirectory(Path.GetDirectoryName(sessionFile)!);

                var header = new SessionHeaderEntry(
                    "session",
                    1,
                    SessionFormatCatalog.Current,
                    session.Id,
                    session.ProjectId,
                    session.Directory,
                    _writes.ScrubTextForWrite(session.Title),
                    session.Agent,
                    session.Model,
                    session.ProviderId,
                    session.CreatedAt,
                    session.CreatedAt,
                    session.ParentSessionId,
                    session.Status,
                    session.GitBranch,
                    session.GitIsDirty,
                    session.Kind,
                    _writes.TierMarker());

                // #177: source-gen straight to UTF-8 bytes + newline byte, async
                // append — no intermediate string, no Serialize + concat.
                byte[] line = SessionFileIO.EncodeLine(header, JsonlCodecContext.Default.SessionHeaderEntry);
                await File.AppendAllBytesAsync(sessionFile, line, ct).ConfigureAwait(false);
            }
            finally
            {
                semaphore.Release();
            }

            _cache.InvalidateSession(session.Id);
            return session;
        }, ResultErrors.Message)
            .TapError(e => JsonlSessionStoreLog.CreateSessionFailed(_logger, e));
    }

    /// <summary>
    ///     Read one session by id. <b>ROP-C Z1:</b> disk access rides
    ///     <see cref="Result.Try" /> with <see cref="ResultErrors.Message" /> —
    ///     cancellation propagates instead of being masked as a store failure.
    ///     The expected "not found" outcome stays a plain <see cref="Result.Failure{T}" />
    ///     (no exception, no error log); only unexpected I/O failures are converted.
    ///     A missing/unparseable header is likewise a failure naming the session,
    ///     the reason, and the file path (see <see cref="SessionFileReader.TryReadHeaderAsync" />).
    /// </summary>
    public async Task<Result<Session>> GetAsync(string sessionId, CancellationToken ct = default)
    {
        // §3.4: observe cancellation BEFORE the existence policy.
        ct.ThrowIfCancellationRequested();
        var resolved = SessionFilePaths.TryResolveSessionFile(_rootDirectory, sessionId);
        if (resolved.IsFailure)
            return resolved.ConvertFailure<Session>();
        string sessionFile = resolved.Value; // guarded: returned above on failure.
        if (!File.Exists(sessionFile))
            return Result.Failure<Session>(SessionStoreErrors.SessionNotFound(sessionId));

        // #199: header decode is its own Result step — corrupt/empty files
        // surface as failures (session + reason + path), never throws.
        var headerResult = await SessionFileReader.TryReadHeaderAsync(sessionFile, sessionId, ct).ConfigureAwait(false);
        if (headerResult.IsFailure)
            return headerResult.ConvertFailure<Session>();
        SessionHeaderEntry header = headerResult.Value; // guarded: returned above on failure.

        Result<Session> loaded = await Result.Try(async () =>
        {
            ct.ThrowIfCancellationRequested();

            var metadata = await GetStatsAsync(sessionId, ct).ConfigureAwait(false);
            return Session.Rehydrate(
                id: header.Id,
                projectId: header.ProjectId,
                directory: header.Directory,
                title: header.Title,
                agent: header.Agent,
                model: header.Model,
                providerId: header.ProviderId,
                createdAt: header.CreatedAt,
                updatedAt: SessionFileIO.ResolveUpdatedAt(header, sessionFile),
                metadata: metadata.IsSuccess ? metadata.Value : SessionMetadata.Empty,
                parentSessionId: header.ParentSessionId,
                status: header.Status,
                gitBranch: header.GitBranch,
                gitIsDirty: header.GitIsDirty,
                kind: header.Kind);
        }, ResultErrors.Message).ConfigureAwait(false);

        return loaded.TapError(e => JsonlSessionStoreLog.ReadSessionFailed(_logger, sessionId, e));
    }

    /// <summary>
    ///     List sessions header-only (#1101 N+1): one header-line read per
    ///     <c>.jsonl</c> file, no <see cref="GetMessagesAsync" /> reparse.
    ///     <see cref="GetAsync" /> derives <see cref="SessionMetadata" /> from
    ///     history, so routing <c>List</c> through it paid a full file parse
    ///     per session. Callers (session picker, lifecycle switch, IPC list)
    ///     only need identity + recency — metadata stays
    ///     <see cref="SessionMetadata.Empty" /> here, <see cref="GetStatsAsync" />
    ///     remains the derived-stats path.
    /// </summary>
    public Task<Result<IReadOnlyList<Session>>> ListAsync(string? projectId = null, CancellationToken ct = default)
    {
        return Result.Try(async () =>
        {
            ct.ThrowIfCancellationRequested();
            var sessions = new List<Session>();
            foreach (string file in Directory.EnumerateFiles(_rootDirectory, "*.jsonl"))
            {
                ct.ThrowIfCancellationRequested();
                string sessionId = Path.GetFileNameWithoutExtension(file);
                var headerResult = await SessionFileReader.TryReadHeaderAsync(file, sessionId, ct).ConfigureAwait(false);
                if (headerResult.IsFailure)
                {
                    // #1749: a file this build cannot read is not skipped in
                    // silence. The reason travels into the log — a session in
                    // a format generation this build does not read is exactly
                    // the case a reader must be told about, not the case a
                    // reader may forget.
                    JsonlSessionStoreLog.SessionHeaderUnreadable(_logger, sessionId, headerResult.Error);
                    continue;
                }
#pragma warning disable CFE0001
                // CFE0001: false positive — the IsFailure guard above continues,
                // a control-flow shape the analyzer does not model.
                SessionHeaderEntry header = headerResult.Value;
#pragma warning restore CFE0001
                if (projectId is not null && header.ProjectId != projectId)
                    continue;
                sessions.Add(Session.Rehydrate(
                    id: header.Id,
                    projectId: header.ProjectId,
                    directory: header.Directory,
                    title: header.Title,
                    agent: header.Agent,
                    model: header.Model,
                    providerId: header.ProviderId,
                    createdAt: header.CreatedAt,
                    updatedAt: SessionFileIO.ResolveUpdatedAt(header, file),
                    metadata: SessionMetadata.Empty,
                    parentSessionId: header.ParentSessionId,
                    status: header.Status,
                    gitBranch: header.GitBranch,
                    gitIsDirty: header.GitIsDirty,
                    kind: header.Kind));
            }

            sessions.Sort((a, b) => b.UpdatedAt.CompareTo(a.UpdatedAt));
            return (IReadOnlyList<Session>)sessions;
        }, ResultErrors.Message)
            .TapError(e => JsonlSessionStoreLog.ListSessionsFailed(_logger, e));
    }

    public Task<Result> DeleteAsync(string sessionId, CancellationToken ct = default)
    {
        // §3.4: observe cancellation BEFORE the existence policy — an Esc must
        // never surface as "session not found".
        ct.ThrowIfCancellationRequested();
        var resolved = SessionFilePaths.TryResolveSessionFile(_rootDirectory, sessionId);
        if (resolved.IsFailure)
            return Task.FromResult(resolved.ConvertFailure());
        string sessionFile = resolved.Value; // guarded: returned above on failure.
        // #199: the expected "not found" outcome is decided before the try
        // boundary so it stays a plain failure (no throw, no error log).
        if (!File.Exists(sessionFile))
        {
            _cache.InvalidateSession(sessionId);
            return Task.FromResult(Result.Failure(SessionStoreErrors.SessionNotFound(sessionId)));
        }
        return Result.Try(async () =>
        {
            ct.ThrowIfCancellationRequested();
            _cache.InvalidateSession(sessionId);

            var semaphore = await _sessionLocks.AcquireAsync(sessionId, ct).ConfigureAwait(false);
            await semaphore.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                // Re-checked under the lock: a concurrent delete winning the
                // race already achieved the goal, so that is success, not loss.
                if (File.Exists(sessionFile))
                {
                    File.Delete(sessionFile);
                }
                _sessionLocks.Evict(sessionId);
            }
            finally
            {
                semaphore.Release();
            }
        }, ResultErrors.Message)
            .TapError(e => JsonlSessionStoreLog.DeleteSessionFailed(_logger, sessionId, e));
    }

    /// <summary>
    ///     Aggregate per-session stats from the message history. Every fallible
    ///     step (<see cref="GetMessagesAsync" />) already returns a
    ///     <see cref="Result{T}" /> and nothing here throws, so no try boundary
    ///     is needed at all (ROP-C Z1: the vestigial catch→Failure was removed).
    /// </summary>
    public async Task<Result<SessionMetadata>> GetStatsAsync(string sessionId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return await SessionFilePaths.TryResolveSessionFile(_rootDirectory, sessionId)
            .Bind(sessionFile => ReadStatsAsync(sessionFile, sessionId, ct))
            .ConfigureAwait(false);
    }

    private async Task<Result<SessionMetadata>> ReadStatsAsync(
        string sessionFile,
        string sessionId,
        CancellationToken ct)
    {
        if (!File.Exists(sessionFile))
        {
            _cache.InvalidateSession(sessionId);
            return Result.Failure<SessionMetadata>(SessionStoreErrors.SessionNotFound(sessionId));
        }

        var stat = SessionFileStat.Read(sessionFile);
        if (_cache.TryGetMessage(sessionId, out SessionCacheEntry? cached) && cached is not null && cached.IsFreshFor(stat))
        {
            return Result.Success(SessionStatsAggregator.Aggregate(cached.Surface));
        }

        // Stats only need each message's identity and assistant usage: stream
        // the file without materializing the log or the message strings.
        return await Result.Try(
                async () => await SessionFileStatsReader.ReadAsync(sessionFile, sessionId, ct).ConfigureAwait(false),
                ResultErrors.Message)
            .Bind(x => x)
            .ConfigureAwait(false);
    }

    public async Task<Result> UpdateStatsAsync(string sessionId, SessionMetadata metadata, CancellationToken ct = default)
    {
        // Stats are derived from messages; nothing to write
        await Task.CompletedTask.ConfigureAwait(false);
        return Result.Success();
    }

    /// <summary>
    ///     Rewrite the session header line (title/agent/model edits).
    ///     <b>ROP-C Z1:</b> the rewrite rides <see cref="Result.Try" /> with
    ///     <see cref="ResultErrors.Message" />; the expected "not found" outcome
    ///     is decided before the try boundary.
    /// </summary>
    public async Task<Result> UpdateAsync(Session session, CancellationToken ct = default)
    {
        // §3.4: observe cancellation BEFORE the existence policy.
        ct.ThrowIfCancellationRequested();
        var resolved = SessionFilePaths.TryResolveSessionFile(_rootDirectory, session.Id);
        if (resolved.IsFailure)
            return resolved.ConvertFailure();
        string sessionFile = resolved.Value;
        if (!File.Exists(sessionFile))
            return Result.Failure(SessionStoreErrors.SessionNotFound(session.Id));

        return await Result.Try(async () =>
        {
            ct.ThrowIfCancellationRequested();
            var semaphore = await _sessionLocks.AcquireAsync(session.Id, ct).ConfigureAwait(false);
            await semaphore.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                ct.ThrowIfCancellationRequested();

                // #199: an empty file is a Result outcome, not a throw — the
                // Bind below maps it to a failure naming the session + path.
                // The plan reports it by never seeing a record to replace.
                //
                // #1749: the rewritten header states the CURRENT format
                // generation, so a legacy file is upgraded on disk by the
                // first header rewrite. The writer always writes the current
                // generation — that is what makes the generation a contract
                // rather than a description.
                var header = new SessionHeaderEntry(
                    "session",
                    1,
                    SessionFormatCatalog.Current,
                    session.Id,
                    session.ProjectId,
                    session.Directory,
                    _writes.ScrubTextForWrite(session.Title),
                    session.Agent,
                    session.Model,
                    session.ProviderId,
                    session.CreatedAt,
                    DateTimeOffset.UtcNow,
                    session.ParentSessionId,
                    session.Status,
                    session.GitBranch,
                    session.GitIsDirty,
                    session.Kind,
                    _writes.TierMarker());

                // #460: streamed. Only the first record is replaced; every
                // record after it is copied through byte for byte, so a
                // title/status/git-branch edit no longer materializes the
                // session twice inside this semaphore.
                byte[] headerRecord = JsonSerializer.SerializeToUtf8Bytes(
                    header, JsonlCodecContext.Default.SessionHeaderEntry);
                return SessionFileIO.RewriteRecordsAtomic(
                    sessionFile, new HeaderRewritePlan(headerRecord));
            }
            finally
            {
                semaphore.Release();
            }
        }, ResultErrors.Message)
            .Bind(wrote => wrote
                ? Result.Success()
                : Result.Failure($"Session '{session.Id}' is empty: {sessionFile}."))
            .Tap(() => _cache.InvalidateSession(session.Id))
            .TapError(e => JsonlSessionStoreLog.UpdateSessionFailed(_logger, session.Id, e));
    }
}
