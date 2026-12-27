using MessagePack;

namespace Harbor.Ipc;

/// <summary>Typed panel-data query kinds.</summary>
public enum PanelDataKind
{
    /// <summary>Diagnostics snapshot.</summary>
    Diagnostics = 0,

    /// <summary>Session usage/context breakdown.</summary>
    SessionUsage = 1,

    /// <summary>Subagent/child-run tree.</summary>
    Subagents = 2,

    /// <summary>Tail of the daemon logs.</summary>
    LogsTail = 3,

    /// <summary>Workspace file tree.</summary>
    FileTree = 4,

    /// <summary>Single directory listing.</summary>
    DirectoryListing = 5,

    /// <summary>Git status/branch summary.</summary>
    GitStatus = 6,

    /// <summary>Worktree list.</summary>
    WorktreeList = 7,

    /// <summary>Turn-change summary.</summary>
    TurnChanges = 8,

    /// <summary>Skill freshness report.</summary>
    SkillFreshnessReport = 9,
}

/// <summary>Typed panel-data query. <c>ArgsJson</c> carries kind-specific args as raw JSON text.</summary>
public sealed record PanelDataQuery(
    PanelDataKind Kind,
    string? SessionId = null,
    string? Path = null,
    string? Cursor = null,
    int Limit = 100,
    string? ArgsJson = null);

/// <summary>Typed panel-data result. <c>DataJson</c> is a JSON document string for the panel shape.</summary>
[MessagePackObject]
public sealed record PanelDataResult(
    [property: Key(0)] int KindCode,
    [property: Key(1)] string DataJson,
    [property: Key(2)] string? Cursor = null,
    [property: Key(3)] bool Truncated = false)
{
    /// <summary>Parameterless ctor for MessagePack deserialization.</summary>
    public PanelDataResult() : this(0, string.Empty, null, false) { }

    /// <summary>The typed query kind.</summary>
    [IgnoreMember]
    public PanelDataKind Kind => (PanelDataKind)KindCode;
}
