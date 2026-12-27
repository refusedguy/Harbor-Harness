using CSharpFunctionalExtensions;
using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Filesystem;
using Harbor.Abstractions.Git;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Permissions;
using Harbor.Abstractions.Providers;
using Harbor.Abstractions.Sessions;
using Harbor.Application.Configuration;
using Harbor.Application.Diagnostics;
using Harbor.Application.Filesystem;
using Harbor.Application.Git;
using Harbor.Application.Observability;
using Harbor.Application.Providers;
using Harbor.Application.Sessions;
using Harbor.Ipc.Protocol;
using Harbor.Ui.Framework.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;

namespace Harbor.Ipc.Operations;

/// <summary>
///     Shared daemon-side operation layer for the IPC contracts added in
///     ADR-088 I1/I2. The IPC server handlers and <c>InProcessHarborClient</c>
///     call these methods so local and remote modes execute the same logic and
///     return the same <see cref="Result" /> / DTO semantics.
/// </summary>
public sealed partial class HarborDaemonOperations
{
    private readonly IAgent _agent;
    private readonly IAgentRegistry _agents;
    private readonly IApprovalCoordinator? _coordinator;
    private readonly ISessionStore _sessions;
    private readonly IProviderRegistry _providers;
    private readonly IConfigStore? _configStore;
    private readonly AuthStore? _authStore;
    private readonly IProviderHealthCheck _healthCheck;
    private readonly DiagnosticsAggregator? _diagnostics;
    private readonly TurnChangeOracle? _turnChanges;
    private readonly IGitQuery _git;
    private readonly IDirectoryLister _directoryLister;
    private readonly IFileTreePolicy _fileTreePolicy;
    private readonly IDiagnosticsPanel? _logPanel;

    /// <summary>
    ///     Construct the shared operations over the daemon services. Core
    ///     services are required; daemon integrations are optional so a
    ///     minimal/test host gets stable <c>UNSUPPORTED</c> answers for the
    ///     operations whose backing service is absent instead of a fabricated
    ///     success.
    /// </summary>
    public HarborDaemonOperations(
        IAgent agent,
        IAgentRegistry agents,
        ISessionStore sessions,
        IProviderRegistry providers,
        IConfigStore? configStore = null,
        AuthStore? authStore = null,
        IProviderHealthCheck? healthCheck = null,
        DiagnosticsAggregator? diagnostics = null,
        TurnChangeOracle? turnChanges = null,
        IGitQuery? git = null,
        IDirectoryLister? directoryLister = null,
        IFileTreePolicy? fileTreePolicy = null,
        IDiagnosticsPanel? logPanel = null,
        IApprovalCoordinator? coordinator = null)
    {
        _agent = agent ?? throw new ArgumentNullException(nameof(agent));
        _agents = agents ?? throw new ArgumentNullException(nameof(agents));
        _sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));
        _providers = providers ?? throw new ArgumentNullException(nameof(providers));
        _configStore = configStore;
        _authStore = authStore;
        _coordinator = coordinator;
        _healthCheck = healthCheck
            ?? new ProviderHealthCheck(providers, NullLogger<ProviderHealthCheck>.Instance);
        _diagnostics = diagnostics;
        _turnChanges = turnChanges;
        _git = git ?? new ProcessGitQuery(NullLogger<ProcessGitQuery>.Instance);
        _directoryLister = directoryLister
            ?? new SystemDirectoryLister(NullLogger<SystemDirectoryLister>.Instance);
        _fileTreePolicy = fileTreePolicy ?? new DefaultFileTreePolicy();
        _logPanel = logPanel;
    }

    /// <summary>
    ///     Construct the shared operations over core daemon services only, for
    ///     minimal hosts that do not reference the optional daemon integrations.
    /// </summary>
    public static HarborDaemonOperations CreateMinimal(
        IAgent agent,
        IAgentRegistry agents,
        ISessionStore sessions,
        IProviderRegistry providers,
        IApprovalCoordinator? coordinator = null) =>
        new(agent, agents, sessions, providers, coordinator: coordinator);

    // ── Run ──────────────────────────────────────────────────────────────

    /// <summary>Bind the agent loop to a session and return its binding descriptor.</summary>
    public async Task<Result<SessionBinding>> BindSessionAsync(
        string sessionId,
        string? agentName = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return Result.Failure<SessionBinding>($"{HarborClientErrors.InvalidRequest}: sessionId is required.");
        }

        Result<Session> sessionResult = await _sessions.GetAsync(sessionId, ct).ConfigureAwait(false);
        return sessionResult.Bind(session =>
        {
            string requestedAgent = string.IsNullOrWhiteSpace(agentName) ? session.Agent : agentName!;
            Result<AgentDefinition> agentResult = _agents.ResolveAgent(requestedAgent);
            return agentResult.Bind(definition =>
            {
                AgentDefinition bound = definition with
                {
                    Model = session.Model,
                    ProviderId = session.ProviderId,
                };
                _agent.Initialize(session, bound);
                return Result.Success(new SessionBinding(
                    session.Id,
                    bound.Name.Value,
                    session.Model,
                    session.ProviderId,
                    LeaseId: null,
                    Generation: 1));
            });
        });
    }

    /// <summary>Steer the running turn of a session with an additional user message.</summary>
    public Task<Result> SteerAsync(string sessionId, string message, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return Task.FromResult(Result.Failure($"{HarborClientErrors.InvalidRequest}: sessionId is required."));
        }

        if (string.IsNullOrWhiteSpace(message))
        {
            return Task.FromResult(Result.Failure($"{HarborClientErrors.InvalidRequest}: message is required."));
        }

        Result<AgentState> active = RequireActiveSession(sessionId);
        if (active.IsFailure)
        {
            return Task.FromResult(active.ConvertFailure());
        }

        Result steered = active.Bind(current =>
        {
            var userMessage = new UserMessage(
                Guid.NewGuid().ToString("N"),
                sessionId,
                DateTimeOffset.UtcNow,
                message,
                current.Agent.Name.Value,
                current.Agent.Model);
            _agent.Steer(userMessage);
            return Result.Success();
        });
        return Task.FromResult(steered);
    }

    /// <summary>
    ///     Abort the active run, or — when <paramref name="sessionId" /> names
    ///     the currently bound running session — that session's run. A
    ///     session-scoped abort for an idle or different session fails with
    ///     <see cref="HarborClientErrors.SessionNotActive" /> rather than
    ///     cancelling an unrelated run.
    /// </summary>
    public Task<Result> AbortAsync(string? sessionId = null, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (sessionId is null)
        {
            RequestCancel();
            return Task.FromResult(Result.Success());
        }

        Result<AgentState> active = RequireActiveSession(sessionId);
        if (active.IsFailure)
        {
            return Task.FromResult(active.ConvertFailure());
        }

        RequestCancel();
        return Task.FromResult(Result.Success());
    }

    private Result<AgentState> RequireActiveSession(string sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return Result.Failure<AgentState>(
                $"{HarborClientErrors.InvalidRequest}: sessionId is required.");
        }

        Maybe<AgentState> state = _agent.State;
        if (!state.HasValue)
        {
            return Result.Failure<AgentState>($"{HarborClientErrors.SessionNotActive}: no active run.");
        }

        AgentState current = state.Value;

        if (!string.Equals(current.SessionId, sessionId, StringComparison.Ordinal))
        {
            return Result.Failure<AgentState>(
                $"{HarborClientErrors.SessionNotActive}: session '{sessionId}' is not the active session.");
        }

        if (!current.IsRunning)
        {
            return Result.Failure<AgentState>(
                $"{HarborClientErrors.SessionNotActive}: session '{sessionId}' has no active run.");
        }

        return Result.Success(current);
    }

    private void RequestCancel()
    {
        if (_coordinator is not null)
        {
            _coordinator.RequestCancel(_agent);
        }
        else
        {
            _agent.RequestAbort();
        }
    }

    // ── Sessions ─────────────────────────────────────────────────────────

    /// <summary>Read one keyset-paginated page of sessions, newest activity first.</summary>
    public async Task<Result<SessionPage>> ListSessionsPageAsync(
        SessionListQuery query,
        CancellationToken ct = default)
    {
        if (query.Limit <= 0)
        {
            return Result.Failure<SessionPage>(
                $"{HarborClientErrors.InvalidRequest}: Page limit must be greater than zero.");
        }

        Result<IReadOnlyList<Session>> listed = await _sessions.ListAsync(query.ProjectId, ct).ConfigureAwait(false);
        return listed.Bind(sessions => BuildSessionPage(sessions, query));
    }

    private static Result<SessionPage> BuildSessionPage(IReadOnlyList<Session> sessions, SessionListQuery query)
    {
        long? afterTicks = null;
        string? afterId = null;
        if (!string.IsNullOrEmpty(query.Cursor))
        {
            int split = query.Cursor.IndexOf(':');
            if (split <= 0
                || !long.TryParse(
                    query.Cursor.AsSpan(0, split),
                    System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out long parsedTicks))
            {
                return Result.Failure<SessionPage>($"{HarborClientErrors.InvalidRequest}: Invalid session cursor.");
            }

            afterTicks = parsedTicks;
            afterId = query.Cursor[(split + 1)..];
        }

        List<Session> ordered = OrderNewestFirst(sessions);
        var filtered = new List<Session>(ordered.Count);
        for (int i = 0; i < ordered.Count; i++)
        {
            Session session = ordered[i];
            if (afterTicks is { } ticks && afterId is not null)
            {
                long sessionTicks = session.UpdatedAt.ToUniversalTime().Ticks;
                bool after = sessionTicks < ticks
                    || (sessionTicks == ticks && string.CompareOrdinal(session.Id, afterId) < 0);
                if (!after)
                {
                    continue;
                }
            }

            filtered.Add(session);
        }

        int take = Math.Min(query.Limit, filtered.Count);
        var page = new List<Session>(take);
        for (int i = 0; i < take; i++)
        {
            page.Add(filtered[i]);
        }

        bool hasMore = filtered.Count > take;
        string? nextCursor = null;
        if (hasMore && page.Count > 0)
        {
            Session last = page[^1];
            nextCursor = last.UpdatedAt.ToUniversalTime().Ticks
                .ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" + last.Id;
        }

        return Result.Success(new SessionPage(page, hasMore, nextCursor));
    }

    private static List<Session> OrderNewestFirst(IReadOnlyList<Session> sessions)
    {
        var ordered = new List<Session>(sessions.Count);
        for (int i = 0; i < sessions.Count; i++)
        {
            ordered.Add(sessions[i]);
        }

        ordered.Sort(static (left, right) =>
        {
            int byTime = right.UpdatedAt.ToUniversalTime().Ticks.CompareTo(left.UpdatedAt.ToUniversalTime().Ticks);
            return byTime != 0 ? byTime : string.CompareOrdinal(right.Id, left.Id);
        });
        return ordered;
    }

    /// <summary>Read aggregated usage/cost stats for one session.</summary>
    public async Task<Result<SessionStatsInfo>> GetSessionStatsAsync(string sessionId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return Result.Failure<SessionStatsInfo>($"{HarborClientErrors.InvalidRequest}: sessionId is required.");
        }

        Result<SessionMetadata> stats = await _sessions.GetStatsAsync(sessionId, ct).ConfigureAwait(false);
        return stats.Map(metadata => new SessionStatsInfo(sessionId, metadata));
    }

    /// <summary>Read the lineage tree rooted at one session, including descendants.</summary>
    public async Task<Result<SessionTreeResult>> GetSessionTreeAsync(string sessionId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return Result.Failure<SessionTreeResult>($"{HarborClientErrors.InvalidRequest}: sessionId is required.");
        }

        Result<IReadOnlyList<Session>> listed = await _sessions.ListAsync(null, ct).ConfigureAwait(false);
        return listed.Bind(sessions => BuildSessionTree(sessions, sessionId));
    }

    private static Result<SessionTreeResult> BuildSessionTree(IReadOnlyList<Session> sessions, string rootId)
    {
        var byId = new Dictionary<string, Session>(sessions.Count, StringComparer.Ordinal);
        var children = new Dictionary<string, List<Session>>(StringComparer.Ordinal);
        for (int i = 0; i < sessions.Count; i++)
        {
            Session session = sessions[i];
            byId[session.Id] = session;
            if (session.ParentSessionId is { } parent)
            {
                if (!children.TryGetValue(parent, out List<Session>? list))
                {
                    children[parent] = list = [];
                }

                list.Add(session);
            }
        }

        if (!byId.TryGetValue(rootId, out Session? root))
        {
            return Result.Failure<SessionTreeResult>($"Session '{rootId}' not found.");
        }

        foreach (List<Session> list in children.Values)
        {
            list.Sort(static (left, right) =>
            {
                int byTime = left.CreatedAt.CompareTo(right.CreatedAt);
                return byTime != 0 ? byTime : string.CompareOrdinal(left.Id, right.Id);
            });
        }

        var entries = new List<SessionTreeEntry>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        AppendTreeEntry(root, parentId: null, depth: 0, children, entries, visited);
        return Result.Success(new SessionTreeResult(rootId, entries));
    }

    private static void AppendTreeEntry(
        Session node,
        string? parentId,
        int depth,
        Dictionary<string, List<Session>> children,
        List<SessionTreeEntry> entries,
        HashSet<string> visited)
    {
        if (!visited.Add(node.Id))
        {
            return;
        }

        entries.Add(new SessionTreeEntry(node.Id, parentId, node.Title, depth));
        if (!children.TryGetValue(node.Id, out List<Session>? kids))
        {
            return;
        }

        for (int i = 0; i < kids.Count; i++)
        {
            AppendTreeEntry(kids[i], node.Id, depth + 1, children, entries, visited);
        }
    }

    /// <summary>Fork a session at a message boundary, or the tail when null.</summary>
    public async Task<Result<Session>> ForkSessionAsync(
        string sessionId,
        string? messageId = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return Result.Failure<Session>(
                $"{HarborClientErrors.InvalidRequest}: sessionId is required.");
        }

        if (messageId is not null && string.IsNullOrWhiteSpace(messageId))
        {
            return Result.Failure<Session>(
                $"{HarborClientErrors.InvalidRequest}: messageId must not be empty.");
        }

        Result<SessionFork> forked = await new SessionForkService()
            .ForkAsync(_sessions, sessionId, upToMessageId: messageId, ct: ct)
            .ConfigureAwait(false);
        return forked.Map(fork => fork.Session);
    }

    /// <summary>Rewind a session surface to the given anchor message.</summary>
    public Task<Result<int>> RewindSessionAsync(string sessionId, string messageId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(sessionId) || string.IsNullOrWhiteSpace(messageId))
        {
            return Task.FromResult(Result.Failure<int>(
                $"{HarborClientErrors.InvalidRequest}: sessionId and messageId are required."));
        }

        return _sessions.RewindMessagesAfterAsync(sessionId, messageId, ct);
    }

    /// <summary>Set a session title explicitly, or regenerate it via the provider when blank.</summary>
    public async Task<Result<Session>> RetitleSessionAsync(
        string sessionId,
        string title,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return Result.Failure<Session>($"{HarborClientErrors.InvalidRequest}: sessionId is required.");
        }

        Result<Session> loaded = await _sessions.GetAsync(sessionId, ct).ConfigureAwait(false);
        return await loaded.Bind(async session =>
        {
            Result<string> resolved = string.IsNullOrWhiteSpace(title)
                ? await SessionTitleRegenerator.RegenerateAsync(_sessions, _providers, sessionId, ct).ConfigureAwait(false)
                : Result.Success(title.Trim());
            return await resolved.Bind(async value =>
            {
                Session updated = session with { Title = value };
                Result saved = await _sessions.UpdateAsync(updated, ct).ConfigureAwait(false);
                return saved.Map(() => updated);
            }).ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    /// <summary>Search sessions by title and persisted message text.</summary>
    public async Task<Result<IReadOnlyList<Session>>> SearchSessionsAsync(
        string query,
        int limit = 50,
        string? projectId = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return Result.Failure<IReadOnlyList<Session>>(
                $"{HarborClientErrors.InvalidRequest}: query is required.");
        }

        if (limit <= 0)
        {
            return Result.Failure<IReadOnlyList<Session>>(
                $"{HarborClientErrors.InvalidRequest}: limit must be greater than zero.");
        }

        Result<IReadOnlyList<Session>> listed = await _sessions.ListAsync(projectId, ct).ConfigureAwait(false);
        return await listed.Bind(sessions => SearchCoreAsync(sessions, query, limit, ct)).ConfigureAwait(false);
    }

    private async Task<Result<IReadOnlyList<Session>>> SearchCoreAsync(
        IReadOnlyList<Session> sessions,
        string query,
        int limit,
        CancellationToken ct)
    {
        List<Session> ordered = OrderNewestFirst(sessions);
        var matches = new List<Session>(Math.Min(limit, ordered.Count));
        for (int i = 0; i < ordered.Count && matches.Count < limit; i++)
        {
            ct.ThrowIfCancellationRequested();
            Session session = ordered[i];
            bool matched = session.Title.Contains(query, StringComparison.OrdinalIgnoreCase);
            if (!matched)
            {
                Result<IReadOnlyList<AgentMessage>> messages =
                    await _sessions.GetMessagesAsync(session.Id, ct).ConfigureAwait(false);
                matched = messages.Match(
                    list => ContainsQuery(list, query),
                    _ => false);
            }

            if (matched)
            {
                matches.Add(session);
            }
        }

        return Result.Success<IReadOnlyList<Session>>(matches);
    }

    private static bool ContainsQuery(IReadOnlyList<AgentMessage> messages, string query)
    {
        for (int i = 0; i < messages.Count; i++)
        {
            string? text = MessageText(messages[i]);
            if (text is not null && text.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static string? MessageText(AgentMessage message) => message switch
    {
        UserMessage user => user.Content,
        AssistantMessage assistant => JoinTextParts(assistant.Parts),
        ToolResultMessage toolResult => string.Join("\n", toolResult.Results.Select(static result => result.Output)),
        _ => null,
    };

    private static string JoinTextParts(IReadOnlyList<ContentPart> parts)
    {
        if (parts.Count == 1 && parts[0] is TextPart single)
        {
            return single.Text;
        }

        string? joined = null;
        for (int i = 0; i < parts.Count; i++)
        {
            if (parts[i] is not TextPart part)
            {
                continue;
            }

            joined = joined is null ? part.Text : $"{joined}\n{part.Text}";
        }

        return joined ?? string.Empty;
    }

    /// <summary>Read a transcript together with its integrity report.</summary>
    public async Task<Result<SessionTranscriptResult>> GetTranscriptAsync(
        string sessionId,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return Result.Failure<SessionTranscriptResult>(
                $"{HarborClientErrors.InvalidRequest}: sessionId is required.");
        }

        Result<SessionTranscript> transcript = await _sessions.GetTranscriptAsync(sessionId, ct).ConfigureAwait(false);
        return transcript.Map(value => new SessionTranscriptResult(
            value.Messages,
            value.Integrity.UnreadableRecordCount,
            value.Integrity.IsTailTruncated,
            value.Integrity.UnclosedToolCalls.Select(static call => call.Id).ToArray()));
    }
}
