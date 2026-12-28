using CSharpFunctionalExtensions;
using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Tools;
using Harbor.Ipc;
using Harbor.Ui.App.State;
using Microsoft.Extensions.Logging;

namespace Harbor.Ui.App.Client;

/// <summary>
///     Client-side run role: session binding, prompt submission, steering and
///     abort over <see cref="IHarborRunClient" />. It mirrors the renderer's
///     legacy agent state without reaching into a daemon-side <c>IAgent</c>.
/// </summary>
public sealed class RunController
{
    private readonly IHarborRunClient _run;
    private readonly HarborUiStore _store;
    private readonly ILogger? _logger;
    private readonly Lock _gate = new();
    private CancellationTokenSource _abortSource = new();
    private TaskCompletionSource<bool> _idle = CompletedIdle();
    private Session? _session;
    private AgentDefinition? _agent;
    private string? _boundSessionId;
    private bool _running;
    private int _currentTurn;
    private DateTimeOffset? _startedAt;
    private DateTimeOffset? _lastActivityAt;

    /// <summary>Construct over the run role and the shared UI store.</summary>
    public RunController(IHarborRunClient run, HarborUiStore store, ILogger? logger = null)
    {
        _run = run ?? throw new ArgumentNullException(nameof(run));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _logger = logger;
    }

    /// <summary>Current bound agent state, or absence before any session is bound.</summary>
    public Maybe<AgentState> State
    {
        get
        {
            lock (_gate)
            {
                if (_session is not { } session || _agent is not { } agent)
                {
                    return Maybe<AgentState>.None;
                }

                return Maybe.From(new AgentState(
                    session.Id,
                    agent,
                    _running,
                    _currentTurn,
                    _startedAt,
                    _lastActivityAt));
            }
        }
    }

    /// <summary>Token observing the current internal abort source.</summary>
    public CancellationToken AbortToken
    {
        get
        {
            lock (_gate)
            {
                return _abortSource.Token;
            }
        }
    }

    /// <summary>Active session id bound to this controller, or null.</summary>
    public string? ActiveSessionId
    {
        get
        {
            lock (_gate)
            {
                return _session?.Id ?? _boundSessionId;
            }
        }
    }

    /// <summary>Whether a run is in flight locally or in the shared UI store.</summary>
    public bool IsRunning
    {
        get
        {
            lock (_gate)
            {
                return _running || _store.State.Chat.IsAgentRunning;
            }
        }
    }

    /// <summary>Bind the client-side session/agent view (no RPC).</summary>
    public void SetActiveSession(Session session, AgentDefinition agent)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(agent);
        lock (_gate)
        {
            bool bindingChanged = _session is null
                || !string.Equals(_session.Id, session.Id, StringComparison.Ordinal)
                || _agent is null
                || !string.Equals(_agent.Name.Value, agent.Name.Value, StringComparison.Ordinal)
                || !string.Equals(_agent.Model, agent.Model, StringComparison.Ordinal)
                || !string.Equals(_agent.ProviderId, agent.ProviderId, StringComparison.Ordinal);
            if (bindingChanged)
            {
                _boundSessionId = null;
            }

            _session = session;
            _agent = agent;
            _lastActivityAt = DateTimeOffset.UtcNow;
        }
    }

    /// <summary>
    ///     Bind the session on the daemon through the role. Falls back to the
    ///     legacy start-agent member for minimal clients that do not implement
    ///     the richer bind operation.
    /// </summary>
    public async Task<Result> BindAsync(string sessionId, string? agentName = null, CancellationToken ct = default)
    {
        Result<SessionBinding> binding = await _run
            .BindSessionAsync(sessionId, agentName, ct)
            .ConfigureAwait(false);
        Result result;
        if (binding.IsFailure && binding.Error.StartsWith(HarborClientErrors.Unsupported, StringComparison.Ordinal))
        {
            result = await _run.StartAgentAsync(sessionId, agentName ?? string.Empty, ct).ConfigureAwait(false);
        }
        else
        {
            result = binding.IsSuccess ? Result.Success() : binding.ConvertFailure();
        }

        if (result.IsSuccess)
        {
            lock (_gate)
            {
                _boundSessionId = sessionId;
                _lastActivityAt = DateTimeOffset.UtcNow;
            }
        }

        return result;
    }

    /// <summary>Submit one prompt, binding the active session first when needed.</summary>
    public async Task<Result> PromptAsync(string text, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        string? sessionId;
        string? agentName;
        bool needsBind;
        TaskCompletionSource<bool> idle;
        lock (_gate)
        {
            if (_running)
            {
                return Result.Failure("Agent is already running.");
            }

            _running = true;
            _currentTurn = 0;
            _startedAt = DateTimeOffset.UtcNow;
            _lastActivityAt = _startedAt;
            idle = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _idle = idle;
            sessionId = _session?.Id ?? _boundSessionId;
            agentName = _agent?.Name.Value;
            needsBind = !string.IsNullOrEmpty(sessionId)
                && !string.Equals(_boundSessionId, sessionId, StringComparison.Ordinal);
        }

        try
        {
            if (needsBind && sessionId is not null)
            {
                Result bound = await BindAsync(sessionId, agentName, ct).ConfigureAwait(false);
                if (bound.IsFailure)
                {
                    return bound;
                }
            }

            return await _run.SendPromptAsync(text, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return Result.Failure("Prompt cancelled.");
        }
        catch (Exception ex)
        {
            if (_logger is not null)
            {
                HarborClientHostLog.PromptFailed(_logger, ex);
            }

            return Result.Failure(ex.Message);
        }
        finally
        {
            lock (_gate)
            {
                _running = false;
                _currentTurn = 0;
                _startedAt = null;
                _lastActivityAt = DateTimeOffset.UtcNow;
            }

            idle.TrySetResult(true);
        }
    }

    /// <summary>Submit a pre-built user message (its text content).</summary>
    public Task<Result> PromptAsync(UserMessage message, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        return PromptAsync(message.Content, ct);
    }

    /// <summary>Steer the active run with one additional user message.</summary>
    public Task<Result> SteerAsync(string sessionId, string text, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(sessionId);
        ArgumentNullException.ThrowIfNull(text);
        return _run.SteerAsync(sessionId, text, ct);
    }

    /// <summary>Fire-and-forget steering ingress for the renderer agent adapter.</summary>
    public void Steer(AgentMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        string? sessionId;
        lock (_gate)
        {
            sessionId = _session?.Id ?? _boundSessionId;
        }

        if (string.IsNullOrEmpty(sessionId))
        {
            if (_logger is not null)
            {
                HarborClientHostLog.SteerWithoutSession(_logger);
            }

            return;
        }

        string text = message is UserMessage user ? user.Content : message.Id;
        TaskFireAndForget.Forget(
            SteerAsync(sessionId, text),
            ex =>
            {
                if (_logger is not null)
                {
                    HarborClientHostLog.SteerFailed(_logger, ex);
                }
            });
    }

    /// <summary>Request an abort through the internal token and the unscoped role.</summary>
    public void RequestAbort()
    {
        lock (_gate)
        {
            _abortSource.Cancel();
        }

        TaskFireAndForget.Forget(
            AbortRemoteAsync(),
            ex =>
            {
                if (_logger is not null)
                {
                    HarborClientHostLog.AbortFailed(_logger, ex);
                }
            });
    }

    /// <summary>Explicit abort call for callers that await the result.</summary>
    public async Task<Result> AbortAsync(string? sessionId = null, CancellationToken ct = default)
    {
        Result result = await _run.AbortAsync(sessionId, ct).ConfigureAwait(false);
        if (result.IsFailure
            && result.Error.StartsWith(HarborClientErrors.Unsupported, StringComparison.Ordinal))
        {
            return await _run.AbortAgentAsync(ct).ConfigureAwait(false);
        }

        return result;
    }

    /// <summary>Wait for the in-flight prompt to settle.</summary>
    public async Task WaitForIdleAsync(CancellationToken ct = default)
    {
        Task<bool> idle;
        lock (_gate)
        {
            idle = _idle.Task;
        }

        await idle.WaitAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    ///     Recreate the internal abort source after an abort, but only when it
    ///     was actually cancelled so a live run keeps its token.
    /// </summary>
    public void ResetAbortSource()
    {
        lock (_gate)
        {
            if (!_abortSource.IsCancellationRequested)
            {
                return;
            }

            _abortSource.Dispose();
            _abortSource = new CancellationTokenSource();
        }
    }

    private async Task AbortRemoteAsync()
    {
        try
        {
            _ = await _run.AbortAgentAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            if (_logger is not null)
            {
                HarborClientHostLog.AbortFailed(_logger, ex);
            }
        }
    }

    private static TaskCompletionSource<bool> CompletedIdle()
    {
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        completion.SetResult(true);
        return completion;
    }
}
