using MessagePack;

namespace Harbor.Ipc.Protocol;

// ── Interactions ───────────────────────────────────────────────────────────

/// <summary>Reply to a pending approval request with its 4-tuple identity.</summary>
[MessagePackObject]
public sealed record RespondApprovalRequest(
    [property: Key(1)] string SessionId,
    [property: Key(2)] string ApprovalId,
    [property: Key(3)] string InvocationId,
    [property: Key(4)] int Generation,
    [property: Key(5)] bool Approved,
    [property: Key(6)] bool PersistDecision) : HarborRequest
{
    /// <summary>Parameterless ctor for MessagePack deserialization.</summary>
    public RespondApprovalRequest() : this(string.Empty, string.Empty, string.Empty, 1, false, false) { }
}

/// <summary>Reply to a pending user-question request. <c>ReplyBytes</c> is a <see cref="QuestionReplyCodec" /> payload.</summary>
[MessagePackObject]
public sealed record RespondQuestionRequest(
    [property: Key(1)] string SessionId,
    [property: Key(2)] string QuestionRequestId,
    [property: Key(3)] byte[] ReplyBytes) : HarborRequest
{
    /// <summary>Parameterless ctor for MessagePack deserialization.</summary>
    public RespondQuestionRequest() : this(string.Empty, string.Empty, Array.Empty<byte>()) { }
}

// ── Run ────────────────────────────────────────────────────────────────────

/// <summary>Steer the running turn with an additional user message.</summary>
[MessagePackObject]
public sealed record SteerAgentRequest(
    [property: Key(1)] string SessionId,
    [property: Key(2)] string Message) : HarborRequest
{
    /// <summary>Parameterless ctor for MessagePack deserialization.</summary>
    public SteerAgentRequest() : this(string.Empty, string.Empty) { }
}

/// <summary>Bind a session for a run and return the binding/lease descriptor.</summary>
[MessagePackObject]
public sealed record BindSessionRequest(
    [property: Key(1)] string SessionId,
    [property: Key(2)] string? AgentName) : HarborRequest
{
    /// <summary>Parameterless ctor for MessagePack deserialization.</summary>
    public BindSessionRequest() : this(string.Empty, null) { }
}

// ── Sessions ───────────────────────────────────────────────────────────────

/// <summary>Read one page of sessions.</summary>
[MessagePackObject]
public sealed record ListSessionsPageRequest(
    [property: Key(1)] int Limit,
    [property: Key(2)] string? Cursor,
    [property: Key(3)] string? ProjectId) : HarborRequest
{
    /// <summary>Parameterless ctor for MessagePack deserialization.</summary>
    public ListSessionsPageRequest() : this(50, null, null) { }
}

/// <summary>Read aggregated stats for a session.</summary>
[MessagePackObject]
public sealed record GetSessionStatsRequest(
    [property: Key(1)] string SessionId) : HarborRequest
{
    /// <summary>Parameterless ctor for MessagePack deserialization.</summary>
    public GetSessionStatsRequest() : this(string.Empty) { }
}

/// <summary>Read the lineage tree rooted at a session.</summary>
[MessagePackObject]
public sealed record GetSessionTreeRequest(
    [property: Key(1)] string SessionId) : HarborRequest
{
    /// <summary>Parameterless ctor for MessagePack deserialization.</summary>
    public GetSessionTreeRequest() : this(string.Empty) { }
}

/// <summary>Fork a session at a message boundary (or the tail when null).</summary>
[MessagePackObject]
public sealed record ForkSessionRequest(
    [property: Key(1)] string SessionId,
    [property: Key(2)] string? MessageId) : HarborRequest
{
    /// <summary>Parameterless ctor for MessagePack deserialization.</summary>
    public ForkSessionRequest() : this(string.Empty, null) { }
}

/// <summary>Rewind a session's surface to a message id.</summary>
[MessagePackObject]
public sealed record RewindSessionRequest(
    [property: Key(1)] string SessionId,
    [property: Key(2)] string MessageId) : HarborRequest
{
    /// <summary>Parameterless ctor for MessagePack deserialization.</summary>
    public RewindSessionRequest() : this(string.Empty, string.Empty) { }
}

/// <summary>Set or regenerate a session title.</summary>
[MessagePackObject]
public sealed record RetitleSessionRequest(
    [property: Key(1)] string SessionId,
    [property: Key(2)] string Title) : HarborRequest
{
    /// <summary>Parameterless ctor for MessagePack deserialization.</summary>
    public RetitleSessionRequest() : this(string.Empty, string.Empty) { }
}

/// <summary>Search sessions by text.</summary>
[MessagePackObject]
public sealed record SearchSessionsRequest(
    [property: Key(1)] string Query,
    [property: Key(2)] int Limit,
    [property: Key(3)] string? ProjectId) : HarborRequest
{
    /// <summary>Parameterless ctor for MessagePack deserialization.</summary>
    public SearchSessionsRequest() : this(string.Empty, 50, null) { }
}

/// <summary>Read a session transcript plus its integrity report.</summary>
[MessagePackObject]
public sealed record GetTranscriptRequest(
    [property: Key(1)] string SessionId) : HarborRequest
{
    /// <summary>Parameterless ctor for MessagePack deserialization.</summary>
    public GetTranscriptRequest() : this(string.Empty) { }
}

// ── Settings / auth ────────────────────────────────────────────────────────

/// <summary>Read the daemon-owned settings snapshot.</summary>
[MessagePackObject]
public sealed record GetSettingsRequest : HarborRequest;

/// <summary>Partial update of daemon-owned settings.</summary>
[MessagePackObject]
public sealed record UpdateSettingsRequest(
    [property: Key(1)] string? DefaultProvider,
    [property: Key(2)] string? DefaultModel,
    [property: Key(3)] string? DefaultAgent,
    [property: Key(4)] bool? OnboardingCompleted,
    [property: Key(5)] string? StorageBackend,
    [property: Key(6)] string[]? EnabledPlugins,
    [property: Key(7)] string[]? EnabledSkills,
    [property: Key(8)] string? PermissionsJson) : HarborRequest
{
    /// <summary>Parameterless ctor for MessagePack deserialization.</summary>
    public UpdateSettingsRequest() : this(null, null, null, null, null, null, null, null) { }
}

/// <summary>Read masked provider auth status.</summary>
[MessagePackObject]
public sealed record GetAuthStatusRequest : HarborRequest;

/// <summary>Persist a provider API key. The raw key is never logged or returned.</summary>
[MessagePackObject]
public sealed record SetProviderApiKeyRequest(
    [property: Key(1)] string ProviderId,
    [property: Key(2)] string ApiKey) : HarborRequest
{
    /// <summary>Parameterless ctor for MessagePack deserialization.</summary>
    public SetProviderApiKeyRequest() : this(string.Empty, string.Empty) { }
}

/// <summary>Remove a stored provider API key.</summary>
[MessagePackObject]
public sealed record ClearProviderApiKeyRequest(
    [property: Key(1)] string ProviderId) : HarborRequest
{
    /// <summary>Parameterless ctor for MessagePack deserialization.</summary>
    public ClearProviderApiKeyRequest() : this(string.Empty) { }
}

/// <summary>Run a provider health probe.</summary>
[MessagePackObject]
public sealed record TestProviderRequest(
    [property: Key(1)] string ProviderId) : HarborRequest
{
    /// <summary>Parameterless ctor for MessagePack deserialization.</summary>
    public TestProviderRequest() : this(string.Empty) { }
}

// ── Panel data ─────────────────────────────────────────────────────────────

/// <summary>Run one typed panel-data query.</summary>
[MessagePackObject]
public sealed record GetPanelDataRequest(
    [property: Key(1)] int Kind,
    [property: Key(2)] string? SessionId,
    [property: Key(3)] string? Path,
    [property: Key(4)] string? Cursor,
    [property: Key(5)] int Limit,
    [property: Key(6)] string? ArgsJson) : HarborRequest
{
    /// <summary>Parameterless ctor for MessagePack deserialization.</summary>
    public GetPanelDataRequest() : this(0, null, null, null, 100, null) { }
}
