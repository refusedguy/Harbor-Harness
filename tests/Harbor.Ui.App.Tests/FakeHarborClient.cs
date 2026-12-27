using System.Runtime.CompilerServices;
using System.Threading.Channels;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Providers;
using Harbor.Abstractions.Sessions;
using Harbor.Abstractions.Tools;
using Harbor.Ipc;
using Harbor.Ipc.Protocol;
using Microsoft.Extensions.Logging;

namespace Harbor.Ui.App.Tests;

internal sealed class FakeHarborClient : IHarborClient
{
    private readonly Channel<HarborEvent> _events = Channel.CreateUnbounded<HarborEvent>();
    private ConnectionStatus _connectionState = ConnectionStatus.Connected;
    private int _abortAgentCalls;

    public List<string> Operations { get; } = [];
    public List<(string SessionId, string Prompt)> ScopedPrompts { get; } = [];
    public List<string> Prompts { get; } = [];
    public List<(string SessionId, string Text)> Steers { get; } = [];
    public List<ApprovalReply> ApprovalReplies { get; } = [];
    public List<QuestionReply> QuestionReplies { get; } = [];
    public List<string> SavedApiKeys { get; } = [];
    public List<PanelDataQuery> PanelQueries { get; } = [];
    public PanelDataResult? PanelDataResponse { get; set; }
    public List<string> SubscribedSince { get; } = [];
    public Dictionary<string, List<AgentMessage>> Histories { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, Session> Sessions { get; } = new(StringComparer.Ordinal);
    public Exception? HistoryFailure { get; set; }
    public bool BindSessionUnsupported { get; set; }
    public bool Connected { get; set; } = true;
    public ulong? LastSequence { get; set; }
    public int Queries { get; private set; }
    public TaskCompletionSource<bool>? PromptGate { get; set; }
    public InteractionReplyResult NextApprovalOutcome { get; set; } =
        new(InteractionReplyOutcomes.Accepted);
    public InteractionReplyResult NextQuestionOutcome { get; set; } =
        new(InteractionReplyOutcomes.Accepted);

    public bool IsConnected => Connected;

    public ConnectionStatus ConnectionState
    {
        get => _connectionState;
        private set => _connectionState = value;
    }

    public event EventHandler<ConnectionStatusChangedEventArgs>? ConnectionStateChanged;

    public DaemonHandshakeInfo? Handshake => null;

    public void PublishStatus(ConnectionStatus status)
    {
        ConnectionState = status;
        ConnectionStateChanged?.Invoke(this, new ConnectionStatusChangedEventArgs(status));
    }

    public void Publish(HarborEvent evt) => _events.Writer.TryWrite(evt);

    public Task ConnectAsync(CancellationToken ct = default)
    {
        Operations.Add("connect");
        Connected = true;
        PublishStatus(ConnectionStatus.Connected);
        return Task.CompletedTask;
    }

    public Task ConnectWithRetryAsync(CancellationToken ct = default) => ConnectAsync(ct);

    public Task DisconnectAsync(CancellationToken ct = default)
    {
        Operations.Add("disconnect");
        Connected = false;
        PublishStatus(ConnectionStatus.Disconnected);
        return Task.CompletedTask;
    }

    public Task<Result> StartAgentAsync(string sessionId, string agentName, CancellationToken ct = default)
    {
        Operations.Add($"start:{sessionId}:{agentName}");
        return Task.FromResult(Result.Success());
    }

    public Task<Result> AbortAgentAsync(CancellationToken ct = default)
    {
        Interlocked.Increment(ref _abortAgentCalls);
        Operations.Add("abort-agent");
        return Task.FromResult(Result.Success());
    }

    public int AbortAgentCalls => Volatile.Read(ref _abortAgentCalls);

    public Task<Result> SendPromptAsync(string prompt, CancellationToken ct = default)
    {
        Prompts.Add(prompt);
        Operations.Add($"prompt:{prompt}");
        return ResultTask(prompt);
    }

    public async Task<Result> SendPromptAsync(string sessionId, string prompt, CancellationToken ct = default)
    {
        ScopedPrompts.Add((sessionId, prompt));
        Operations.Add($"scoped-prompt:{sessionId}:{prompt}");
        return await ResultTask(prompt).ConfigureAwait(false);
    }

    public Task<Result<SessionBinding>> BindSessionAsync(
        string sessionId, string? agentName = null, CancellationToken ct = default)
    {
        if (BindSessionUnsupported)
        {
            return HarborClientErrors.UnsupportedAsync<SessionBinding>(nameof(BindSessionAsync));
        }

        Operations.Add($"bind:{sessionId}:{agentName}");
        return Task.FromResult(Result.Success(new SessionBinding(sessionId, agentName ?? "code", "m1", "openai")));
    }

    public Task<Result> SteerAsync(string sessionId, string message, CancellationToken ct = default)
    {
        Steers.Add((sessionId, message));
        Operations.Add($"steer:{sessionId}:{message}");
        return Task.FromResult(Result.Success());
    }

    public Task<Result> AbortAsync(string? sessionId = null, CancellationToken ct = default)
    {
        Operations.Add($"abort:{sessionId ?? "active"}");
        return Task.FromResult(Result.Success());
    }

    public Task<Result<Session>> CreateSessionAsync(
        string dir, string agent, string provider, string model, CancellationToken ct = default)
    {
        Session session = Session.Create(dir, agent, provider, model);
        Sessions[session.Id] = session;
        Operations.Add($"create:{session.Id}");
        return Task.FromResult(Result.Success(session));
    }

    public Task<Result<IReadOnlyList<Session>>> ListSessionsAsync(CancellationToken ct = default)
    {
        Queries++;
        return Task.FromResult(Result.Success<IReadOnlyList<Session>>([.. Sessions.Values]));
    }

    public Task<Result<Session>> GetSessionAsync(string sessionId, CancellationToken ct = default)
    {
        Queries++;
        return Task.FromResult(Sessions.TryGetValue(sessionId, out Session? session)
            ? Result.Success(session)
            : Result.Failure<Session>($"Session '{sessionId}' not found."));
    }

    public Task<Result> DeleteSessionAsync(string sessionId, CancellationToken ct = default) =>
        Task.FromResult(Result.Success());

    public Task<Result> UpdateSessionAsync(Session session, CancellationToken ct = default)
    {
        Sessions[session.Id] = session;
        return Task.FromResult(Result.Success());
    }

    public Task<Result<IReadOnlyList<AgentMessage>>> GetMessagesAsync(
        string sessionId, CancellationToken ct = default)
    {
        Operations.Add($"messages:{sessionId}");
        if (HistoryFailure is not null)
        {
            return Task.FromResult(Result.Failure<IReadOnlyList<AgentMessage>>(HistoryFailure.Message));
        }

        return Task.FromResult(Result.Success<IReadOnlyList<AgentMessage>>(
            Histories.TryGetValue(sessionId, out List<AgentMessage>? history) ? history : []));
    }

    public Task<Result<SessionMessagePage>> GetMessagesPageAsync(
        string sessionId, int limit, string? beforeMessageId = null, CancellationToken ct = default)
    {
        Operations.Add($"page:{sessionId}:{limit}:{beforeMessageId ?? "tail"}");
        IReadOnlyList<AgentMessage> history = Histories.TryGetValue(sessionId, out List<AgentMessage>? found)
            ? found
            : [];
        return Task.FromResult(MessagePageSlicer.Slice(history, limit, beforeMessageId));
    }

    public Task<Result<IReadOnlyList<AgentDefinition>>> ListAgentsAsync(CancellationToken ct = default) =>
        Task.FromResult(Result.Success<IReadOnlyList<AgentDefinition>>([]));

    public Task<Result<IReadOnlyList<ProviderId>>> ListProvidersAsync(CancellationToken ct = default) =>
        Task.FromResult(Result.Success<IReadOnlyList<ProviderId>>([ProviderId.Create("openai")]));

    public Task<Result<IReadOnlyList<ModelInfo>>> ListModelsAsync(
        string? providerId = null, CancellationToken ct = default) =>
        Task.FromResult(Result.Success<IReadOnlyList<ModelInfo>>([]));

    public Task<Result<IReadOnlyList<ToolDescriptor>>> ListToolsAsync(CancellationToken ct = default) =>
        Task.FromResult(Result.Success<IReadOnlyList<ToolDescriptor>>([]));

    public Task<Result<InteractionReplyResult>> RespondApprovalAsync(
        ApprovalReply reply, CancellationToken ct = default)
    {
        ApprovalReplies.Add(reply);
        Operations.Add($"approval:{reply.ApprovalId}:{reply.Approved}");
        return Task.FromResult(Result.Success(NextApprovalOutcome));
    }

    public Task<Result<InteractionReplyResult>> RespondQuestionAsync(
        QuestionReply reply, CancellationToken ct = default)
    {
        QuestionReplies.Add(reply);
        Operations.Add($"question:{reply.RequestId}:{reply.Aborted}");
        return Task.FromResult(Result.Success(NextQuestionOutcome));
    }

    public Task<Result<HarborSettings>> GetSettingsAsync(CancellationToken ct = default)
    {
        Operations.Add("settings");
        return Task.FromResult(Result.Success(new HarborSettings("openai", "m1", "code", true, "memory")));
    }

    public Task<Result<AuthStatusSnapshot>> GetAuthStatusAsync(CancellationToken ct = default)
    {
        Operations.Add("auth-status");
        return Task.FromResult(Result.Success(new AuthStatusSnapshot(
        [
            new ProviderAuthStatusInfo("openai", true, "sk-••••masked", 11, "config"),
        ])));
    }

    public Task<Result<ProviderAuthStatusInfo>> SetProviderApiKeyAsync(
        string providerId, string apiKey, CancellationToken ct = default)
    {
        SavedApiKeys.Add(apiKey);
        Operations.Add($"set-key:{providerId}");
        return Task.FromResult(Result.Success(new ProviderAuthStatusInfo(
            providerId, true, "sk-••••masked", apiKey.Length, "config")));
    }

    public Task<Result<PanelDataResult>> QueryPanelDataAsync(
        PanelDataQuery query, CancellationToken ct = default)
    {
        PanelQueries.Add(query);
        Operations.Add($"panel:{query.Kind}");
        return Task.FromResult(Result.Success(PanelDataResponse ?? new PanelDataResult((int)query.Kind, "{}")));
    }

    public async IAsyncEnumerable<HarborEvent> SubscribeToEventsAsync(
        [EnumeratorCancellation] CancellationToken ct = default,
        ulong? sinceSequence = null)
    {
        SubscribedSince.Add(sinceSequence?.ToString() ?? "null");
        await foreach (HarborEvent evt in _events.Reader.ReadAllAsync(ct).ConfigureAwait(false))
        {
            yield return evt;
        }
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private async Task<Result> ResultTask(string prompt)
    {
        if (PromptGate is { } gate)
        {
            await gate.Task.ConfigureAwait(false);
        }

        return Result.Success();
    }
}

internal sealed class RecordingLoggerFactory : ILoggerFactory
{
    public List<string> Entries { get; } = [];

    public ILogger CreateLogger(string categoryName) => new RecordingLogger(Entries);

    public void AddProvider(ILoggerProvider provider)
    {
    }

    public void Dispose()
    {
    }

    private sealed class RecordingLogger(List<string> entries) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            entries.Add(formatter(state, exception));
        }
    }
}
