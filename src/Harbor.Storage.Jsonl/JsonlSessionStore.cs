using Harbor.Abstractions.Tools;
using Microsoft.Extensions.Logging;

namespace Harbor.Storage.Jsonl;

/// <summary>
///     JSONL-based session storage. Append-only, atomic writes, no native deps.
///     Each session is one .jsonl file under the configured directory.
/// </summary>
/// <remarks>
///     <para>
///         <b>Architecture audit v2 §3.3 (RESOLVED):</b> a parsed-message cache
///         keyed by <c>sessionId</c> eliminates the per-call re-parse cost in
///         <see cref="GetMessagesAsync" /> and the double-parse that
///         <see cref="GetStatsAsync" /> used to pay. The cache records the
///         file's <c>(mtime, length)</c> identity; <see cref="AppendMessageAsync" />
///         invalidates just the affected session's entry.
///     </para>
///     <para>
///         <b>Architecture audit v2 §3.4 (RESOLVED):</b> the synchronous I/O
///         methods (<see cref="AppendMessageAsync" />,
///         <see cref="CreateAsync" />, <see cref="DeleteAsync" />) now observe
///         the supplied <see cref="CancellationToken" /> via
///         <see cref="CancellationToken.ThrowIfCancellationRequested" /> guards
///         before each <c>File.*</c> call; appends (#177) additionally pass the
///         token to <c>File.AppendAllBytesAsync</c>, so cancellation is observed
///         during the write itself, not just before it.
///     </para>
/// </remarks>
public sealed partial class JsonlSessionStore : ISessionStore, ISessionCheckpointStore, ISessionFeedbackStore, ISessionGoalStore, ICompactionEventStore, ISessionOperationEventStore
{
    private readonly string _rootDirectory;
    private readonly ILogger<JsonlSessionStore> _logger;
    private readonly JsonlSessionLockRegistry _sessionLocks;
    private readonly JsonlSessionCache _cache;
    private readonly JsonlSessionWritePolicy _writes;
    private readonly JsonlCheckpointStore _checkpoints;
    private readonly JsonlFeedbackStore _feedback;
    private readonly JsonlGoalStore _goals;

    /// <summary>Internal seam over the bounded message/tail cache for tests and benchmarks.</summary>
    internal JsonlSessionCache Cache => _cache;

    /// <summary>Internal seam over the per-session lock registry for tests.</summary>
    internal JsonlSessionLockRegistry SessionLocks => _sessionLocks;

    public JsonlSessionStore(string rootDirectory, ILogger<JsonlSessionStore> logger)
        : this(rootDirectory, logger, SessionLogTier.Local, null)
    {
    }

    /// <summary>
    ///     Construct the store.
    /// </summary>
    /// <param name="rootDirectory">The directory the session files live in.</param>
    /// <param name="logger">The logger.</param>
    /// <param name="tier">
    ///     The tier the logs are written in. <see cref="SessionLogTier.Keyless" />
    ///     scrubs provider credentials out of every text-bearing field before
    ///     it reaches the file (#1740).
    /// </param>
    /// <param name="literalSecrets">
    ///     The credential values the process holds. The keyless tier replaces
    ///     every occurrence of them, which is what removes a provider key
    ///     whose shape no rule could recognise.
    /// </param>
    /// <param name="spillStore">
    ///     Optional tool-output spill store used to persist oversized tool
    ///     results once and hydrate them on read.
    /// </param>
    /// <param name="spillMaxChars">
    ///     Inline tool-output budget matching the context converter.
    /// </param>
    public JsonlSessionStore(
        string rootDirectory,
        ILogger<JsonlSessionStore> logger,
        SessionLogTier tier,
        IReadOnlyCollection<string>? literalSecrets = null,
        IToolOutputSpillStore? spillStore = null,
        int spillMaxChars = ToolOutputSpillPolicy.DefaultMaxInlineChars)
    {
        _rootDirectory = rootDirectory;
        _logger = logger;
        _sessionLocks = new JsonlSessionLockRegistry();
        _writes = new JsonlSessionWritePolicy(tier, literalSecrets, spillStore, spillMaxChars);
        _cache = new JsonlSessionCache(_writes);
        _checkpoints = new JsonlCheckpointStore(this, _sessionLocks, _cache, rootDirectory, logger);
        _feedback = new JsonlFeedbackStore(this, _sessionLocks, _cache, _writes, rootDirectory, logger);
        _goals = new JsonlGoalStore(_sessionLocks, _cache, _writes, rootDirectory, logger);

        if (!Directory.Exists(_rootDirectory))
        {
            Directory.CreateDirectory(_rootDirectory);
        }
    }

    /// <summary>
    ///     Mark a checkpoint over a message (#1247): the anchor's zero-based
    ///     index in message order is recorded as a <c>"type":"checkpoint"</c>
    ///     line appended to the session file.
    /// </summary>
    /// <remarks>
    ///     Forwarder over <see cref="JsonlCheckpointStore" /> (#1513, #95 slice:
    ///     verbatim move) — the checkpoint axis has one home; the
    ///     <see cref="ISessionCheckpointStore" /> impl site stays here.
    /// </remarks>
    /// <param name="sessionId">The session id.</param>
    /// <param name="messageId">Anchor message id to mark.</param>
    /// <param name="label">Optional human label.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The recorded checkpoint, or failure if session/message not found.</returns>
    public Task<Result<SessionCheckpoint>> CreateCheckpointAsync(
        string sessionId, string messageId, string? label = null, CancellationToken ct = default) =>
        _checkpoints.CreateCheckpointAsync(sessionId, messageId, label, ct);

    /// <summary>
    ///     List checkpoints (and rewind trail markers) for a session in file
    ///     order (#1247). Unparseable checkpoint lines are skipped with a
    ///     warning, never a whole-list failure (§ROP-001).
    /// </summary>
    /// <remarks>
    ///     Forwarder over <see cref="JsonlCheckpointStore" /> (#1513, #95 slice:
    ///     verbatim move).
    /// </remarks>
    public Task<Result<IReadOnlyList<SessionCheckpoint>>> ListCheckpointsAsync(
        string sessionId, CancellationToken ct = default) =>
        _checkpoints.ListCheckpointsAsync(sessionId, ct);

    /// <summary>
    ///     Rewind a session to a checkpoint (#1247): the session is truncated
    ///     to the checkpoint's anchor message and a trail marker is appended
    ///     — the honest trail: which checkpoint was restored, how many
    ///     messages were dropped, when.
    /// </summary>
    /// <remarks>
    ///     Forwarder over <see cref="JsonlCheckpointStore" /> (#1513, #95 slice:
    ///     verbatim move).
    /// </remarks>
    /// <param name="sessionId">The session id.</param>
    /// <param name="checkpointId">Id of the checkpoint to restore (from <see cref="ListCheckpointsAsync" />).</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>How many messages were dropped and how many remain.</returns>
    public Task<Result<SessionRewindOutcome>> RewindToCheckpointAsync(
        string sessionId, string checkpointId, CancellationToken ct = default) =>
        _checkpoints.RewindToCheckpointAsync(sessionId, checkpointId, ct);

    /// <summary>
    ///     Record the user's rating of one message (#1746): the rating line
    ///     is appended to the session file, so it survives a restart and
    ///     stays out of the message history the model reads.
    /// </summary>
    /// <remarks>
    ///     Forwarder over <see cref="JsonlFeedbackStore" /> — the feedback
    ///     axis has one home; the <see cref="ISessionFeedbackStore" /> impl
    ///     site stays here.
    /// </remarks>
    /// <param name="sessionId">The session id.</param>
    /// <param name="messageId">The rated message id.</param>
    /// <param name="rating">The value the user gave.</param>
    /// <param name="category">The axis the value was given on.</param>
    /// <param name="note">Optional free-text note from the user.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The recorded rating, or failure if the session/message is not found.</returns>
    public Task<Result<MessageRating>> RecordMessageRatingAsync(
        string sessionId,
        string messageId,
        FeedbackRating rating,
        FeedbackCategory category,
        string? note = null,
        CancellationToken ct = default) =>
        _feedback.RecordMessageRatingAsync(sessionId, messageId, rating, category, note, ct);

    /// <summary>
    ///     Record a remark about the session as a whole (#1746): the remark
    ///     line is appended to the session file, so it survives a restart
    ///     and stays out of the message history the model reads.
    /// </summary>
    /// <remarks>
    ///     Forwarder over <see cref="JsonlFeedbackStore" /> — the feedback
    ///     axis has one home; the <see cref="ISessionFeedbackStore" /> impl
    ///     site stays here.
    /// </remarks>
    /// <param name="sessionId">The session id.</param>
    /// <param name="text">The user's text; it must not be blank.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The recorded remark, or failure if the session is not found.</returns>
    public Task<Result<SessionRemark>> RecordSessionRemarkAsync(
        string sessionId,
        string text,
        CancellationToken ct = default) =>
        _feedback.RecordSessionRemarkAsync(sessionId, text, ct);

    /// <summary>
    ///     Read the session's feedback (#1746): the ratings in force and the
    ///     remarks, both recorded in the session file and both invisible to
    ///     the message history.
    /// </summary>
    /// <remarks>
    ///     Forwarder over <see cref="JsonlFeedbackStore" /> — the feedback
    ///     axis has one home; the <see cref="ISessionFeedbackStore" /> impl
    ///     site stays here.
    /// </remarks>
    /// <param name="sessionId">The session id.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The feedback, or failure if the session is not found.</returns>
    public Task<Result<SessionFeedback>> GetFeedbackAsync(
        string sessionId,
        CancellationToken ct = default) =>
        _feedback.GetFeedbackAsync(sessionId, ct);

    /// <summary>
    ///     Read the session's goal (#1761): the durable goal the session is
    ///     working toward, read back from the goal lines in the session file.
    /// </summary>
    /// <remarks>
    ///     Forwarder over <see cref="JsonlGoalStore" /> — the goal axis has one
    ///     home; the <see cref="ISessionGoalStore" /> impl site stays here.
    /// </remarks>
    /// <param name="sessionId">The session id.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The goal, or none when the session has none.</returns>
    public Task<Result<Maybe<Goal>>> GetGoalAsync(
        string sessionId,
        CancellationToken ct = default) =>
        _goals.GetGoalAsync(sessionId, ct);

    /// <summary>
    ///     Append a new revision of the session's goal (#1761): the goal line
    ///     is appended to the session file, so the goal survives a restart and
    ///     stays out of the message history the model reads.
    /// </summary>
    /// <remarks>
    ///     Forwarder over <see cref="JsonlGoalStore" /> — the goal axis has one
    ///     home; the <see cref="ISessionGoalStore" /> impl site stays here.
    /// </remarks>
    /// <param name="sessionId">The session id.</param>
    /// <param name="goal">The goal revision to append.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The appended goal, or failure when the revision is stale.</returns>
    public Task<Result<Goal>> AppendGoalAsync(
        string sessionId,
        Goal goal,
        CancellationToken ct = default) =>
        _goals.AppendGoalAsync(sessionId, goal, ct);
}

/// <summary>
///     SG8: BCL <c>[LoggerMessage]</c> delegates for <see cref="JsonlSessionStore" />.
///     Templates, levels and operands are 1-to-1 with the former <c>LogX</c> calls.
/// </summary>
internal static partial class JsonlSessionStoreLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Error, Message = "Failed to create session: {Error}")]
    public static partial void CreateSessionFailed(ILogger logger, string error);

    [LoggerMessage(EventId = 2, Level = LogLevel.Error, Message = "Failed to read session {SessionId}: {Error}")]
    public static partial void ReadSessionFailed(ILogger logger, string sessionId, string error);

    [LoggerMessage(EventId = 3, Level = LogLevel.Error, Message = "Failed to list sessions: {Error}")]
    public static partial void ListSessionsFailed(ILogger logger, string error);

    [LoggerMessage(EventId = 4, Level = LogLevel.Error, Message = "Failed to append message to session {SessionId}: {Error}")]
    public static partial void AppendMessageFailed(ILogger logger, string sessionId, string error);

    [LoggerMessage(EventId = 5, Level = LogLevel.Error, Message = "Failed to update message in session {SessionId}: {Error}")]
    public static partial void UpdateMessageFailed(ILogger logger, string sessionId, string error);

    [LoggerMessage(EventId = 6, Level = LogLevel.Error, Message = "Failed to read messages of session {SessionId}: {Error}")]
    public static partial void ReadMessagesFailed(ILogger logger, string sessionId, string error);

    [LoggerMessage(EventId = 7, Level = LogLevel.Error, Message = "Failed to delete session {SessionId}: {Error}")]
    public static partial void DeleteSessionFailed(ILogger logger, string sessionId, string error);

    [LoggerMessage(EventId = 8, Level = LogLevel.Error, Message = "Failed to truncate messages after {MessageId} in session {SessionId}: {Error}")]
    public static partial void TruncateMessagesFailed(ILogger logger, string messageId, string sessionId, string error);

    [LoggerMessage(EventId = 9, Level = LogLevel.Error, Message = "Failed to list checkpoints of session {SessionId}: {Error}")]
    public static partial void ListCheckpointsFailed(ILogger logger, string sessionId, string error);

    [LoggerMessage(EventId = 10, Level = LogLevel.Error, Message = "Failed to append checkpoint to session {SessionId}: {Error}")]
    public static partial void AppendCheckpointFailed(ILogger logger, string sessionId, string error);

    [LoggerMessage(EventId = 11, Level = LogLevel.Warning, Message = "Skipping malformed checkpoint line in session {SessionId}.")]
    public static partial void SkippingMalformedCheckpointLine(ILogger logger, Exception ex, string sessionId);

    [LoggerMessage(EventId = 12, Level = LogLevel.Warning, Message = "Skipping malformed checkpoint line in session {SessionId}: missing id/messageId.")]
    public static partial void CheckpointLineMissingIds(ILogger logger, string sessionId);

    [LoggerMessage(EventId = 13, Level = LogLevel.Error, Message = "Failed to update session {SessionId}: {Error}")]
    public static partial void UpdateSessionFailed(ILogger logger, string sessionId, string error);

    [LoggerMessage(EventId = 14, Level = LogLevel.Warning, Message = "Skipping malformed feedback line in session {SessionId}.")]
    public static partial void SkippingMalformedFeedbackLine(ILogger logger, Exception ex, string sessionId);

    [LoggerMessage(EventId = 15, Level = LogLevel.Warning, Message = "Feedback line in session {SessionId} is missing its ids.")]
    public static partial void FeedbackLineMissingIds(ILogger logger, string sessionId);

    [LoggerMessage(EventId = 16, Level = LogLevel.Warning, Message = "Skipping feedback line in session {SessionId}: unknown rating '{Rating}' or category '{Category}'.")]
    public static partial void SkippingUnknownFeedbackValue(ILogger logger, string sessionId, string rating, string category);

    [LoggerMessage(EventId = 17, Level = LogLevel.Error, Message = "Failed to record a message rating in session {SessionId}: {Error}")]
    public static partial void RecordMessageRatingFailed(ILogger logger, string sessionId, string error);

    [LoggerMessage(EventId = 18, Level = LogLevel.Error, Message = "Failed to record a session remark in session {SessionId}: {Error}")]
    public static partial void RecordSessionRemarkFailed(ILogger logger, string sessionId, string error);

    [LoggerMessage(EventId = 19, Level = LogLevel.Error, Message = "Failed to read the feedback of session {SessionId}: {Error}")]
    public static partial void ReadFeedbackFailed(ILogger logger, string sessionId, string error);

    /// <summary>
    ///     #1749: a session file this build cannot read is reported, not
    ///     skipped in silence. The reason names the format generation when
    ///     that is what refused the file.
    /// </summary>
    [LoggerMessage(EventId = 20, Level = LogLevel.Warning, Message = "Skipping session {SessionId}: its header could not be read ({Reason}).")]
    public static partial void SessionHeaderUnreadable(ILogger logger, string sessionId, string reason);

    [LoggerMessage(EventId = 21, Level = LogLevel.Error, Message = "Failed to append a goal to session {SessionId}: {Error}")]
    public static partial void AppendGoalFailed(ILogger logger, string sessionId, string error);

    [LoggerMessage(EventId = 22, Level = LogLevel.Error, Message = "Failed to read the goal of session {SessionId}: {Error}")]
    public static partial void ReadGoalFailed(ILogger logger, string sessionId, string error);

    [LoggerMessage(EventId = 23, Level = LogLevel.Warning, Message = "Skipping malformed goal line in session {SessionId}.")]
    public static partial void SkippingMalformedGoalLine(ILogger logger, Exception ex, string sessionId);

    [LoggerMessage(EventId = 24, Level = LogLevel.Warning, Message = "Goal line in session {SessionId} is missing its objective.")]
    public static partial void GoalLineMissingObjective(ILogger logger, string sessionId);

    [LoggerMessage(EventId = 25, Level = LogLevel.Warning, Message = "Skipping goal line in session {SessionId}: unknown value '{Value}'.")]
    public static partial void SkippingUnknownGoalPhase(ILogger logger, string sessionId, string value);
}
