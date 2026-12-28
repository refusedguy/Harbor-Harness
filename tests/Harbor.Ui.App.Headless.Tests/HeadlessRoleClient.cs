using System.Runtime.CompilerServices;
using System.Threading.Channels;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Sessions;
using Harbor.Abstractions.Tools;
using Harbor.Ipc;
using Microsoft.Extensions.Logging;

namespace Harbor.Ui.App.Headless.Tests;

/// <summary>
///     Fake <see cref="IHarborClient" /> role facade for the headless proof:
///     scripted failures/replies, an in-memory session store and a channel-backed
///     event stream, with every role call recorded for assertions.
/// </summary>
internal sealed class HeadlessRoleClient : IHarborClient
{
    private readonly Channel<HarborEvent> _events = Channel.CreateUnbounded<HarborEvent>();
    private ConnectionStatus _connectionState = ConnectionStatus.Connected;

    public List<string> Calls { get; } = [];
    public List<string> Prompts { get; } = [];
    public List<string> Steers { get; } = [];
    public List<ApprovalReply> Approvals { get; } = [];
    public List<QuestionReply> Questions { get; } = [];
    public List<PanelDataQuery> PanelQueries { get; } = [];
    public List<string> RawKeysSeen { get; } = [];
    public Dictionary<string, Session> Sessions { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, List<AgentMessage>> Histories { get; } = new(StringComparer.Ordinal);
    public Dictionary<PanelDataKind, string> PanelResponses { get; } = new();
    public SessionBinding? LastBinding { get; set; }
    public string SettingsModel { get; set; } = "m1";
    public bool Connected { get; set; } = true;
    public ulong? LastSequence { get; set; }
    public InteractionReplyResult ApprovalOutcome { get; set; } = new(InteractionReplyOutcomes.Accepted);
    public InteractionReplyResult QuestionOutcome { get; set; } = new(InteractionReplyOutcomes.Accepted);

    public bool IsConnected => Connected;

    public ConnectionStatus ConnectionState => _connectionState;

    public event EventHandler<ConnectionStatusChangedEventArgs>? ConnectionStateChanged;

    public DaemonHandshakeInfo? Handshake => null;

    public void Emit(HarborEvent evt) => _events.Writer.TryWrite(evt);

    public void EmitStatus(ConnectionStatus status)
    {
        _connectionState = status;
        ConnectionStateChanged?.Invoke(this, new ConnectionStatusChangedEventArgs(status));
    }

    public Task ConnectAsync(CancellationToken ct = default)
    {
        Calls.Add("connect");
        Connected = true;
        EmitStatus(ConnectionStatus.Connected);
        return Task.CompletedTask;
    }

    public Task DisconnectAsync(CancellationToken ct = default)
    {
        Calls.Add("disconnect");
        Connected = false;
        EmitStatus(ConnectionStatus.Disconnected);
        return Task.CompletedTask;
    }

    public Task<Result> StartAgentAsync(string sessionId, string agentName, CancellationToken ct = default)
    {
        Calls.Add($"start:{sessionId}:{agentName}");
        return Task.FromResult(Result.Success());
    }

    public Task<Result> AbortAgentAsync(CancellationToken ct = default)
    {
        Calls.Add("abort-agent");
        return Task.FromResult(Result.Success());
    }

    public Task<Result> SendPromptAsync(string prompt, CancellationToken ct = default)
    {
        Prompts.Add(prompt);
        Calls.Add($"prompt:{prompt}");
        return Task.FromResult(Result.Success());
    }

    public Task<Result> SendPromptAsync(string sessionId, string prompt, CancellationToken ct = default)
    {
        Prompts.Add(prompt);
        Calls.Add($"scoped:{sessionId}:{prompt}");
        return Task.FromResult(Result.Success());
    }

    public Task<Result<SessionBinding>> BindSessionAsync(
        string sessionId, string? agentName = null, CancellationToken ct = default)
    {
        Calls.Add($"bind:{sessionId}:{agentName}");
        LastBinding = new SessionBinding(sessionId, agentName ?? "code", SettingsModel, "openai");
        return Task.FromResult(Result.Success(LastBinding));
    }

    public Task<Result> SteerAsync(string sessionId, string message, CancellationToken ct = default)
    {
        Steers.Add(message);
        Calls.Add($"steer:{sessionId}:{message}");
        return Task.FromResult(Result.Success());
    }

    public Task<Result> AbortAsync(string? sessionId = null, CancellationToken ct = default)
    {
        Calls.Add($"abort:{sessionId ?? "active"}");
        return Task.FromResult(Result.Success());
    }

    public Task<Result<Session>> CreateSessionAsync(
        string dir, string agent, string provider, string model, CancellationToken ct = default)
    {
        Session created = Session.Create(dir, agent, provider, model);
        Sessions[created.Id] = created;
        Calls.Add($"create:{created.Id}");
        return Task.FromResult(Result.Success(created));
    }

    public Task<Result<IReadOnlyList<Session>>> ListSessionsAsync(CancellationToken ct = default)
    {
        Calls.Add("list-sessions");
        return Task.FromResult(Result.Success<IReadOnlyList<Session>>([.. Sessions.Values]));
    }

    public Task<Result<Session>> GetSessionAsync(string sessionId, CancellationToken ct = default)
    {
        Calls.Add($"get-session:{sessionId}");
        return Task.FromResult(Sessions.TryGetValue(sessionId, out Session? session)
            ? Result.Success(session)
            : Result.Failure<Session>($"Session '{sessionId}' not found."));
    }

    public Task<Result> DeleteSessionAsync(string sessionId, CancellationToken ct = default)
    {
        Sessions.Remove(sessionId);
        return Task.FromResult(Result.Success());
    }

    public Task<Result> UpdateSessionAsync(Session session, CancellationToken ct = default)
    {
        Sessions[session.Id] = session;
        return Task.FromResult(Result.Success());
    }

    public Task<Result<IReadOnlyList<AgentMessage>>> GetMessagesAsync(
        string sessionId, CancellationToken ct = default)
    {
        Calls.Add($"messages:{sessionId}");
        return Task.FromResult(Result.Success<IReadOnlyList<AgentMessage>>(
            Histories.TryGetValue(sessionId, out List<AgentMessage>? history) ? history : []));
    }

    public Task<Result<SessionMessagePage>> GetMessagesPageAsync(
        string sessionId, int limit, string? beforeMessageId = null, CancellationToken ct = default)
    {
        Calls.Add($"page:{sessionId}:{limit}:{beforeMessageId ?? "tail"}");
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
        Approvals.Add(reply);
        Calls.Add($"approval:{reply.ApprovalId}:{reply.Approved}");
        return Task.FromResult(Result.Success(ApprovalOutcome));
    }

    public Task<Result<InteractionReplyResult>> RespondQuestionAsync(
        QuestionReply reply, CancellationToken ct = default)
    {
        Questions.Add(reply);
        Calls.Add($"question:{reply.RequestId}:{reply.Aborted}");
        return Task.FromResult(Result.Success(QuestionOutcome));
    }

    public Task<Result<HarborSettings>> GetSettingsAsync(CancellationToken ct = default)
    {
        Calls.Add("settings");
        return Task.FromResult(Result.Success(
            new HarborSettings("openai", SettingsModel, "code", true, "memory")));
    }

    public Task<Result<AuthStatusSnapshot>> GetAuthStatusAsync(CancellationToken ct = default)
    {
        Calls.Add("auth");
        return Task.FromResult(Result.Success(new AuthStatusSnapshot(
        [
            new ProviderAuthStatusInfo("openai", true, "sk-****masked", 11, "config"),
        ])));
    }

    public Task<Result<ProviderAuthStatusInfo>> SetProviderApiKeyAsync(
        string providerId, string apiKey, CancellationToken ct = default)
    {
        RawKeysSeen.Add(apiKey);
        Calls.Add($"set-key:{providerId}");
        return Task.FromResult(Result.Success(new ProviderAuthStatusInfo(
            providerId, true, "sk-****masked", apiKey.Length, "config")));
    }

    public Task<Result<PanelDataResult>> QueryPanelDataAsync(
        PanelDataQuery query, CancellationToken ct = default)
    {
        PanelQueries.Add(query);
        Calls.Add($"panel:{query.Kind}");
        string json = PanelResponses.TryGetValue(query.Kind, out string? response)
            ? response
            : "{}";
        return Task.FromResult(Result.Success(new PanelDataResult((int)query.Kind, json)));
    }

    public async IAsyncEnumerable<HarborEvent> SubscribeToEventsAsync(
        [EnumeratorCancellation] CancellationToken ct = default,
        ulong? sinceSequence = null)
    {
        Calls.Add($"subscribe:{sinceSequence?.ToString() ?? "null"}");
        await foreach (HarborEvent evt in _events.Reader.ReadAllAsync(ct).ConfigureAwait(false))
        {
            yield return evt;
        }
    }

    public ValueTask DisposeAsync()
    {
        _events.Writer.TryComplete();
        return ValueTask.CompletedTask;
    }
}
