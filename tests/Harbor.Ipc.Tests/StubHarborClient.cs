using System.Threading.Channels;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Sessions;
using Harbor.Abstractions.Tools;
using Harbor.Ipc.Protocol;

namespace Harbor.Ipc.Tests;

/// <summary>
///     Scriptable <see cref="IHarborClient" /> stub for the IDE bridge tests:
///     records prompts, gates methods for timeout/concurrency scenarios, and
///     lets tests publish <see cref="HarborEvent" />s into the event stream.
/// </summary>
internal sealed class StubHarborClient : IHarborClient
{
    private readonly Lock _eventsLock = new();
    private readonly List<Channel<HarborEvent>> _eventSubscriptions = [];
    private readonly List<(int Count, TaskCompletionSource Waiter)> _subscriptionWaiters = [];
    private readonly TaskCompletionSource _promptSignal = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _listStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _subscriptionCount;
    private TaskCompletionSource? _promptGate;
    private TaskCompletionSource? _listGate;
    private CancellationTokenSource? _runCts;

    public List<Session> Sessions { get; set; } = [];

    public List<string> Prompts { get; } = [];

    public bool Aborted { get; private set; }

    public bool LastPromptAborted { get; private set; }

    public bool IsConnected { get; private set; }

    public DaemonHandshakeInfo? Handshake { get; set; }

    public ulong? LastSequence { get; set; }

    public int BindCalls { get; private set; }

    public int SteerCalls { get; private set; }

    public int SettingsCalls { get; private set; }

    public int PanelCalls { get; private set; }

    public List<string> Steers { get; } = [];

    public List<string> SetProviderKeys { get; } = [];

    public List<ApprovalReply> ApprovalReplies { get; } = [];

    public List<QuestionReply> QuestionReplies { get; } = [];

    /// <summary>Last <c>sinceSequence</c> cursor passed to <see cref="SubscribeToEventsAsync" />.</summary>
    public ulong? LastSinceSequence { get; private set; }

    public Session? BoundSession { get; set; }

    /// <summary>Blocks subsequent <see cref="SendPromptAsync" /> calls until released.</summary>
    public void GatePrompt() => _promptGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

    public void ReleasePrompt() => _promptGate?.TrySetResult();

    /// <summary>Blocks subsequent <see cref="ListSessionsAsync" /> calls until released.</summary>
    public void GateListSessions() => _listGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

    public void ReleaseListSessions() => _listGate?.TrySetResult();

    public Task WaitPromptAsync(TimeSpan timeout) => _promptSignal.Task.WaitAsync(timeout);

    public Task WaitListSessionsStartedAsync(TimeSpan timeout) => _listStarted.Task.WaitAsync(timeout);

    /// <summary>
    ///     Completes once <paramref name="count" /> event subscriptions have
    ///     registered (including the current one). A pump is only listening
    ///     after its subscription is registered; publishing before that loses
    ///     the event.
    /// </summary>
    public Task WaitForSubscriptionAsync(int count, TimeSpan timeout)
    {
        TaskCompletionSource waiter;
        lock (_eventsLock)
        {
            if (_subscriptionCount >= count)
            {
                return Task.CompletedTask;
            }

            waiter = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _subscriptionWaiters.Add((count, waiter));
        }

        return waiter.Task.WaitAsync(timeout);
    }

    public async ValueTask PublishEventAsync(HarborEvent evt)
    {
        Channel<HarborEvent>[] snapshot;
        lock (_eventsLock)
        {
            snapshot = [.. _eventSubscriptions];
        }

        foreach (Channel<HarborEvent> channel in snapshot)
        {
            await channel.Writer.WriteAsync(evt).ConfigureAwait(false);
        }
    }

    /// <summary>Ends the active event stream with an error, simulating pump death.</summary>
    public void FailEventStream(Exception error)
    {
        Channel<HarborEvent>[] snapshot;
        lock (_eventsLock)
        {
            snapshot = [.. _eventSubscriptions];
            _eventSubscriptions.Clear();
        }

        foreach (Channel<HarborEvent> channel in snapshot)
        {
            channel.Writer.TryComplete(error);
        }
    }

    public Task<Result> StartAgentAsync(string sessionId, string agentName, CancellationToken ct = default)
        => Task.FromResult(Result.Success());

    public async Task<Result> SendPromptAsync(string prompt, CancellationToken ct = default)
    {
        Prompts.Add(prompt);
        var runCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _runCts = runCts;
        _promptSignal.TrySetResult();
        try
        {
            TaskCompletionSource? gate = _promptGate;
            if (gate is not null)
            {
                await gate.Task.WaitAsync(runCts.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            LastPromptAborted = true;
            return Result.Failure("run aborted");
        }
        finally
        {
            if (ReferenceEquals(_runCts, runCts)) _runCts = null;
            runCts.Dispose();
        }

        return Result.Success();
    }

    public Task<Result> AbortAgentAsync(CancellationToken ct = default)
    {
        Aborted = true;
        _runCts?.Cancel();
        return Task.FromResult(Result.Success());
    }

    public Task<Result<SessionBinding>> BindSessionAsync(
        string sessionId,
        string? agentName = null,
        CancellationToken ct = default)
    {
        BindCalls++;
        return Task.FromResult(Result.Success(new SessionBinding(
            sessionId, agentName ?? "code", "test-model", "ollama")));
    }

    public Task<Result> SendPromptAsync(string sessionId, string prompt, CancellationToken ct = default)
        => SendPromptAsync(prompt, ct);

    public Task<Result> SteerAsync(string sessionId, string message, CancellationToken ct = default)
    {
        SteerCalls++;
        Steers.Add($"{sessionId}:{message}");
        return Task.FromResult(Result.Success());
    }

    public Task<Result> AbortAsync(string? sessionId = null, CancellationToken ct = default) =>
        sessionId is null ? AbortAgentAsync(ct) : Task.FromResult(Result.Success());

    public Task<Result<SessionPage>> ListSessionsPageAsync(
        SessionListQuery query,
        CancellationToken ct = default) =>
        Task.FromResult(Result.Success(new SessionPage([], false, null)));

    public Task<Result<SessionStatsInfo>> GetSessionStatsAsync(
        string sessionId,
        CancellationToken ct = default) =>
        Task.FromResult(Result.Success(new SessionStatsInfo(sessionId, SessionMetadata.Empty)));

    public Task<Result<SessionTreeResult>> GetSessionTreeAsync(
        string sessionId,
        CancellationToken ct = default) =>
        Task.FromResult(Result.Success(new SessionTreeResult(sessionId, [])));

    public Task<Result<Session>> ForkSessionAsync(
        string sessionId,
        string? messageId = null,
        CancellationToken ct = default) =>
        Task.FromResult(Result.Success(Session.Create("/tmp", "code", "ollama", "test-model")));

    public Task<Result<int>> RewindSessionAsync(
        string sessionId,
        string messageId,
        CancellationToken ct = default) =>
        Task.FromResult(Result.Success(0));

    public Task<Result<Session>> RetitleSessionAsync(
        string sessionId,
        string title,
        CancellationToken ct = default) =>
        Task.FromResult(Result.Success(Session.Create("/tmp", "code", "ollama", "test-model", title)));

    public Task<Result<IReadOnlyList<Session>>> SearchSessionsAsync(
        string query,
        int limit = 50,
        string? projectId = null,
        CancellationToken ct = default) =>
        Task.FromResult(Result.Success<IReadOnlyList<Session>>([]));

    public Task<Result<SessionTranscriptResult>> GetTranscriptAsync(
        string sessionId,
        CancellationToken ct = default) =>
        Task.FromResult(Result.Success(new SessionTranscriptResult([], 0, false, [])));

    public Task<Result<HarborSettings>> GetSettingsAsync(CancellationToken ct = default)
    {
        SettingsCalls++;
        return Task.FromResult(Result.Success(new HarborSettings(
            "kilocode", "kilocode/tencent/hy3:free", "code", true, "jsonl")));
    }

    public Task<Result<HarborSettings>> UpdateSettingsAsync(
        HarborSettingsPatch patch,
        CancellationToken ct = default) =>
        GetSettingsAsync(ct);

    public Task<Result<AuthStatusSnapshot>> GetAuthStatusAsync(CancellationToken ct = default) =>
        Task.FromResult(Result.Success(new AuthStatusSnapshot([])));

    public Task<Result<ProviderAuthStatusInfo>> SetProviderApiKeyAsync(
        string providerId,
        string apiKey,
        CancellationToken ct = default)
    {
        SetProviderKeys.Add(providerId);
        return Task.FromResult(Result.Success(new ProviderAuthStatusInfo(
            providerId, true, "sk-...", apiKey.Length, "config")));
    }

    public Task<Result<ProviderAuthStatusInfo>> ClearProviderApiKeyAsync(
        string providerId,
        CancellationToken ct = default) =>
        Task.FromResult(Result.Success(new ProviderAuthStatusInfo(providerId, false)));

    public Task<Result<ProviderTestResult>> TestProviderAsync(
        string providerId,
        CancellationToken ct = default) =>
        Task.FromResult(Result.Success(new ProviderTestResult(providerId, true, "test-model", 1, null)));

    public Task<Result<PanelDataResult>> QueryPanelDataAsync(
        PanelDataQuery query,
        CancellationToken ct = default)
    {
        PanelCalls++;
        return Task.FromResult(Result.Success(new PanelDataResult((int)query.Kind, "{}")));
    }

    public Task<Result<InteractionReplyResult>> RespondApprovalAsync(
        ApprovalReply reply,
        CancellationToken ct = default)
    {
        ApprovalReplies.Add(reply);
        return Task.FromResult(Result.Success(new InteractionReplyResult(InteractionReplyOutcomes.Accepted)));
    }

    public Task<Result<InteractionReplyResult>> RespondQuestionAsync(
        QuestionReply reply,
        CancellationToken ct = default)
    {
        QuestionReplies.Add(reply);
        return Task.FromResult(Result.Success(new InteractionReplyResult(InteractionReplyOutcomes.Accepted)));
    }

    public Task<Result<Session>> CreateSessionAsync(string dir, string agent, string provider, string model, CancellationToken ct = default)
    {
        Session session = Session.Create(dir, agent, provider, model);
        Sessions.Add(session);
        return Task.FromResult(Result.Success(session));
    }

    public Task<Result<IReadOnlyList<Session>>> ListSessionsAsync(CancellationToken ct = default)
    {
        _listStarted.TrySetResult();
        if (_listGate is not null)
        {
            return WaitGateAsync(_listGate, Sessions);
        }

        IReadOnlyList<Session> snapshot = [.. Sessions];
        return Task.FromResult(Result.Success(snapshot));
    }

    private static async Task<Result<IReadOnlyList<Session>>> WaitGateAsync(
        TaskCompletionSource gate, List<Session> sessions)
    {
        await gate.Task.ConfigureAwait(false);
        IReadOnlyList<Session> snapshot = [.. sessions];
        return Result.Success(snapshot);
    }

    public Task<Result<Session>> GetSessionAsync(string sessionId, CancellationToken ct = default)
    {
        Session? match = Sessions.FirstOrDefault(s => s.Id == sessionId) ?? BoundSession;
        return Task.FromResult(
            match is not null ? Result.Success(match) : Result.Failure<Session>($"Session '{sessionId}' not found."));
    }

    public Task<Result> DeleteSessionAsync(string sessionId, CancellationToken ct = default)
        => Task.FromResult(Result.Success());

    public Task<Result> UpdateSessionAsync(Session session, CancellationToken ct = default)
    {
        int index = Sessions.FindIndex(s => s.Id == session.Id);
        if (index >= 0) Sessions[index] = session;
        return Task.FromResult(Result.Success());
    }

    public Task<Result<IReadOnlyList<AgentMessage>>> GetMessagesAsync(string sessionId, CancellationToken ct = default)
        => Task.FromResult(Result.Success<IReadOnlyList<AgentMessage>>([]));

    public Task<Result<IReadOnlyList<Harbor.Abstractions.Agents.AgentDefinition>>> ListAgentsAsync(CancellationToken ct = default)
        => Task.FromResult(Result.Success<IReadOnlyList<Harbor.Abstractions.Agents.AgentDefinition>>([]));

    public Task<Result<IReadOnlyList<ProviderId>>> ListProvidersAsync(CancellationToken ct = default)
        => Task.FromResult(Result.Success<IReadOnlyList<ProviderId>>([]));

    public Task<Result<IReadOnlyList<ModelInfo>>> ListModelsAsync(string? providerId = null, CancellationToken ct = default)
        => Task.FromResult(Result.Success<IReadOnlyList<ModelInfo>>([]));

    public Task<Result<IReadOnlyList<ToolDescriptor>>> ListToolsAsync(CancellationToken ct = default)
        => Task.FromResult(Result.Success<IReadOnlyList<ToolDescriptor>>([]));

    public async IAsyncEnumerable<HarborEvent> SubscribeToEventsAsync(
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default, ulong? sinceSequence = null)
    {
        LastSinceSequence = sinceSequence;
        var channel = Channel.CreateUnbounded<HarborEvent>(
            new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });
        List<TaskCompletionSource>? ready = null;
        lock (_eventsLock)
        {
            _eventSubscriptions.Add(channel);
            _subscriptionCount++;
            for (int index = _subscriptionWaiters.Count - 1; index >= 0; index--)
            {
                if (_subscriptionCount < _subscriptionWaiters[index].Count)
                {
                    continue;
                }

                ready ??= [];
                ready.Add(_subscriptionWaiters[index].Waiter);
                _subscriptionWaiters.RemoveAt(index);
            }
        }

        if (ready is not null)
        {
            foreach (TaskCompletionSource waiter in ready)
            {
                waiter.TrySetResult();
            }
        }

        try
        {
            await foreach (HarborEvent evt in channel.Reader.ReadAllAsync(ct).ConfigureAwait(false))
            {
                yield return evt;
            }
        }
        finally
        {
            lock (_eventsLock)
            {
                _eventSubscriptions.Remove(channel);
            }
        }
    }

    public Task ConnectAsync(CancellationToken ct = default)
    {
        IsConnected = true;
        return Task.CompletedTask;
    }

    public Task DisconnectAsync(CancellationToken ct = default)
    {
        IsConnected = false;
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        Channel<HarborEvent>[] snapshot;
        lock (_eventsLock)
        {
            snapshot = [.. _eventSubscriptions];
            _eventSubscriptions.Clear();
        }

        foreach (Channel<HarborEvent> channel in snapshot)
        {
            channel.Writer.TryComplete();
        }

        return ValueTask.CompletedTask;
    }
}
