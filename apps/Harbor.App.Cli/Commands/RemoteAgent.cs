using CSharpFunctionalExtensions;
using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Ipc;
using Microsoft.Extensions.Logging;

namespace Harbor.App.Cli.Commands;

/// <summary>
///     <see cref="IAgent" /> over <see cref="IHarborClient" />. Prompts run on the
///     daemon; events arrive through the shared <see cref="IEventBus" />.
/// </summary>
internal sealed partial class RemoteAgent : IAgent
{
    private readonly IEventBus _eventBus;
    private readonly IHarborClient _client;
    private readonly Lock _lock = new();
    private readonly ILogger _logger;
    private CancellationTokenSource _abortSource = new();
    private TaskCompletionSource<bool> _idle = CompletedIdle();
    private int _running;
    private AgentState? _state;

    public RemoteAgent(IHarborClient client, IEventBus eventBus, ILogger logger)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _eventBus = eventBus ?? throw new ArgumentNullException(nameof(eventBus));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public CancellationToken AbortToken
    {
        get
        {
            lock (_lock)
            {
                return _abortSource.Token;
            }
        }
    }

    public Maybe<AgentState> State
    {
        get
        {
            lock (_lock)
            {
                return _state is { } bound ? Maybe.From(bound) : Maybe<AgentState>.None;
            }
        }
    }

    public void Initialize(Session session, AgentDefinition agent)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(agent);
        lock (_lock)
        {
            _state = AgentState.Idle(session.Id, agent);
        }
    }

    public IDisposable Subscribe(Func<AgentEvent, CancellationToken, ValueTask> listener) =>
        _eventBus.Subscribe(listener);

    public Task<Result> PromptAsync(UserMessage message, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        return PromptAsync(message.Content, ct);
    }

    public async Task<Result> PromptAsync(string text, CancellationToken ct = default)
    {
        AgentState? state;
        TaskCompletionSource<bool> idle;
        lock (_lock)
        {
            state = _state;
            if (state is null)
                return Result.Failure("Agent is not initialized.");
            if (_running == 1)
                return Result.Failure("Agent is already running.");
            _running = 1;
            idle = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _idle = idle;
            _state = state with
            {
                IsRunning = true,
                StartedAt = DateTimeOffset.UtcNow,
                LastActivityAt = DateTimeOffset.UtcNow,
            };
        }

        try
        {
            Result start = await _client.StartAgentAsync(state.SessionId, state.Agent.Name.Value, ct).ConfigureAwait(false);
            if (start.IsFailure)
                return start;
            return await _client.SendPromptAsync(text, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return Result.Failure("Prompt cancelled.");
        }
        catch (Exception ex)
        {
            RemoteAgentLog.PromptFailed(_logger, ex);
            return Result.Failure(ex.Message);
        }
        finally
        {
            lock (_lock)
            {
                _running = 0;
                if (_state is { } current)
                {
                    _state = current with
                    {
                        IsRunning = false,
                        CurrentTurn = 0,
                        StartedAt = null,
                        LastActivityAt = DateTimeOffset.UtcNow,
                    };
                }
            }

            idle.TrySetResult(true);
        }
    }

    public async Task WaitForIdleAsync(CancellationToken ct = default)
    {
        Task<bool> idle;
        lock (_lock)
        {
            idle = _idle.Task;
        }

        await idle.WaitAsync(ct).ConfigureAwait(false);
    }

    public void RequestAbort()
    {
        lock (_lock)
        {
            _abortSource.Cancel();
        }

        Harbor.Abstractions.Tools.TaskFireAndForget.Forget(
            AbortRemoteAsync(),
            ex => RemoteAgentLog.AbortFailed(_logger, ex));
    }

    public void ResetAbortSource()
    {
        lock (_lock)
        {
            if (!_abortSource.IsCancellationRequested)
                return;
            _abortSource.Dispose();
            _abortSource = new CancellationTokenSource();
        }
    }

    public void Steer(AgentMessage message) => RemoteAgentLog.SteerUnsupported(_logger);

    public void Dispose()
    {
        lock (_lock)
        {
            _abortSource.Dispose();
        }
    }

    private async Task AbortRemoteAsync()
    {
        try
        {
            await _client.AbortAgentAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            RemoteAgentLog.AbortFailed(_logger, ex);
        }
    }

    private static TaskCompletionSource<bool> CompletedIdle()
    {
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        tcs.SetResult(true);
        return tcs;
    }
}
