using Harbor.Abstractions.Models;
using MessagePack;

namespace Harbor.Ipc;

/// <summary>Query options for one page of sessions.</summary>
public sealed record SessionListQuery(
    int Limit = 50,
    string? Cursor = null,
    string? ProjectId = null);

/// <summary>One page of sessions plus the cursor for the next page.</summary>
public sealed record SessionPage(
    IReadOnlyList<Session> Sessions,
    bool HasMore,
    string? NextCursor);

/// <summary>Binding/lease descriptor returned after binding a session for a run.</summary>
[MessagePackObject]
public sealed record SessionBinding(
    [property: Key(0)] string SessionId,
    [property: Key(1)] string AgentName,
    [property: Key(2)] string Model,
    [property: Key(3)] string ProviderId,
    [property: Key(4)] string? LeaseId = null,
    [property: Key(5)] int Generation = 1)
{
    /// <summary>Parameterless ctor for MessagePack deserialization.</summary>
    public SessionBinding() : this(string.Empty, string.Empty, string.Empty, string.Empty) { }
}

/// <summary>Aggregated usage/cost metadata for one session.</summary>
public sealed record SessionStatsInfo(string SessionId, SessionMetadata Metadata);

/// <summary>One node in a session lineage tree.</summary>
public sealed record SessionTreeEntry(
    string SessionId,
    string? ParentSessionId,
    string Title,
    int Depth);

/// <summary>A session lineage tree rooted at <c>RootSessionId</c>.</summary>
public sealed record SessionTreeResult(string RootSessionId, IReadOnlyList<SessionTreeEntry> Entries);

/// <summary>
///     A transcript read: the messages delivered plus the integrity report for
///     unreadable records and unclosed tool calls.
/// </summary>
public sealed record SessionTranscriptResult(
    IReadOnlyList<AgentMessage> Messages,
    int UnreadableRecordCount,
    bool IsTailTruncated,
    IReadOnlyList<string> UnclosedToolCallIds);
