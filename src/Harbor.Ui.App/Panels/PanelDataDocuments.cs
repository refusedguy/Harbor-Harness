using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using CSharpFunctionalExtensions;

namespace Harbor.Ui.App.Panels;

/// <summary>One diagnostic issue row from <c>PanelDataKind.Diagnostics</c>.</summary>
public sealed record DiagnosticPanelIssue(
    [property: JsonPropertyName("source")] string Source,
    [property: JsonPropertyName("severity")] string Severity,
    [property: JsonPropertyName("producer")] string Producer,
    [property: JsonPropertyName("filePath")] string? FilePath,
    [property: JsonPropertyName("line")] int Line,
    [property: JsonPropertyName("message")] string Message);

/// <summary>Diagnostics panel document.</summary>
public sealed record DiagnosticsPanelDocument(
    [property: JsonPropertyName("count")] int Count,
    [property: JsonPropertyName("issues")] DiagnosticPanelIssue[] Issues);

/// <summary>Session usage panel document.</summary>
public sealed record SessionUsageDocument(
    [property: JsonPropertyName("sessionId")] string SessionId,
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("directory")] string Directory,
    [property: JsonPropertyName("agent")] string Agent,
    [property: JsonPropertyName("providerId")] string ProviderId,
    [property: JsonPropertyName("model")] string Model,
    [property: JsonPropertyName("metadata")] SessionUsageMetadata Metadata,
    [property: JsonPropertyName("totalTokens")] long TotalTokens);

/// <summary>Session usage metadata block.</summary>
public sealed record SessionUsageMetadata(
    [property: JsonPropertyName("cost")] decimal Cost,
    [property: JsonPropertyName("tokensInput")] long TokensInput,
    [property: JsonPropertyName("tokensOutput")] long TokensOutput,
    [property: JsonPropertyName("tokensReasoning")] long TokensReasoning,
    [property: JsonPropertyName("tokensCacheRead")] long TokensCacheRead,
    [property: JsonPropertyName("tokensCacheWrite")] long TokensCacheWrite,
    [property: JsonPropertyName("messageCount")] int MessageCount,
    [property: JsonPropertyName("timeCompactingMs")] double? TimeCompactingMs,
    [property: JsonPropertyName("isCostKnown")] bool IsCostKnown);

/// <summary>One subagent row from <c>PanelDataKind.Subagents</c>.</summary>
public sealed record SubagentPanelEntry(
    [property: JsonPropertyName("sessionId")] string SessionId,
    [property: JsonPropertyName("parentSessionId")] string? ParentSessionId,
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("agent")] string Agent,
    [property: JsonPropertyName("providerId")] string ProviderId,
    [property: JsonPropertyName("model")] string Model,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("updatedAt")] string UpdatedAt);

/// <summary>Subagents panel document.</summary>
public sealed record SubagentsPanelDocument(
    [property: JsonPropertyName("count")] int Count,
    [property: JsonPropertyName("subagents")] SubagentPanelEntry[] Subagents);

/// <summary>One log entry from <c>PanelDataKind.LogsTail</c>.</summary>
public sealed record LogTailEntry(
    [property: JsonPropertyName("timestamp")] DateTimeOffset Timestamp,
    [property: JsonPropertyName("level")] string Level,
    [property: JsonPropertyName("category")] string Category,
    [property: JsonPropertyName("message")] string Message);

/// <summary>Logs tail panel document.</summary>
public sealed record LogsTailDocument(
    [property: JsonPropertyName("entries")] LogTailEntry[] Entries);

/// <summary>One file-tree node from <c>PanelDataKind.FileTree</c>.</summary>
public sealed record FileTreePanelNode(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("icon")] string? Icon,
    [property: JsonPropertyName("children")] FileTreePanelNode[]? Children);

/// <summary>File-tree panel document.</summary>
public sealed record FileTreeDocument(
    [property: JsonPropertyName("root")] string Root,
    [property: JsonPropertyName("entries")] FileTreePanelNode[] Entries,
    [property: JsonPropertyName("truncated")] bool Truncated);

/// <summary>One directory entry from <c>PanelDataKind.DirectoryListing</c>.</summary>
public sealed record DirectoryListingEntry(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("isDirectory")] bool IsDirectory,
    [property: JsonPropertyName("isHidden")] bool IsHidden);

/// <summary>Directory listing panel document.</summary>
public sealed record DirectoryListingDocument(
    [property: JsonPropertyName("directory")] string Directory,
    [property: JsonPropertyName("truncated")] bool Truncated,
    [property: JsonPropertyName("totalCount")] int TotalCount,
    [property: JsonPropertyName("entries")] DirectoryListingEntry[] Entries);

/// <summary>Git status panel document.</summary>
public sealed record GitStatusDocument(
    [property: JsonPropertyName("directory")] string Directory,
    [property: JsonPropertyName("branch")] string? Branch,
    [property: JsonPropertyName("isDirty")] bool IsDirty,
    [property: JsonPropertyName("dirtyFileCount")] int DirtyFileCount,
    [property: JsonPropertyName("lastCommitRelative")] string? LastCommitRelative);

/// <summary>One worktree from <c>PanelDataKind.WorktreeList</c>.</summary>
public sealed record WorktreePanelEntry(
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("branch")] string? Branch,
    [property: JsonPropertyName("isBare")] bool IsBare);

/// <summary>Worktree list panel document.</summary>
public sealed record WorktreeListDocument(
    [property: JsonPropertyName("worktrees")] WorktreePanelEntry[] Worktrees);

/// <summary>One changed file in a turn-change report.</summary>
public sealed record TurnChangeFile(
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("toolName")] string ToolName);

/// <summary>One turn-change report.</summary>
public sealed record TurnChangePanelReport(
    [property: JsonPropertyName("sequence")] long Sequence,
    [property: JsonPropertyName("turnIndex")] int TurnIndex,
    [property: JsonPropertyName("sessionId")] string? SessionId,
    [property: JsonPropertyName("isComplete")] bool IsComplete,
    [property: JsonPropertyName("files")] TurnChangeFile[] Files,
    [property: JsonPropertyName("unobservedTools")] string[] UnobservedTools);

/// <summary>Turn-changes panel document.</summary>
public sealed record TurnChangesDocument(
    [property: JsonPropertyName("count")] int Count,
    [property: JsonPropertyName("reports")] TurnChangePanelReport[] Reports);

/// <summary>One skill freshness entry from <c>PanelDataKind.SkillFreshnessReport</c>.</summary>
public sealed record SkillFreshnessPanelEntry(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("installedHash")] string? InstalledHash,
    [property: JsonPropertyName("lockedHash")] string? LockedHash,
    [property: JsonPropertyName("status")] string Status);

/// <summary>Skill freshness panel document.</summary>
public sealed record SkillFreshnessDocument(
    [property: JsonPropertyName("directory")] string Directory,
    [property: JsonPropertyName("entries")] SkillFreshnessPanelEntry[] Entries);

/// <summary>
///     Parsers for the JSON documents the daemon panel-data role returns. Every
///     parser fails closed on malformed or empty JSON instead of throwing into
///     the render path.
/// </summary>
public static class PanelDataDocuments
{
    /// <summary>Parse a diagnostics document.</summary>
    public static Result<DiagnosticsPanelDocument> ParseDiagnostics(string json) =>
        Deserialize(json, PanelDataJsonContext.Default.DiagnosticsPanelDocument);

    /// <summary>Parse a session usage document.</summary>
    public static Result<SessionUsageDocument> ParseSessionUsage(string json) =>
        Deserialize(json, PanelDataJsonContext.Default.SessionUsageDocument);

    /// <summary>Parse a subagents document.</summary>
    public static Result<SubagentsPanelDocument> ParseSubagents(string json) =>
        Deserialize(json, PanelDataJsonContext.Default.SubagentsPanelDocument);

    /// <summary>Parse a logs tail document.</summary>
    public static Result<LogsTailDocument> ParseLogsTail(string json) =>
        Deserialize(json, PanelDataJsonContext.Default.LogsTailDocument);

    /// <summary>Parse a file-tree document.</summary>
    public static Result<FileTreeDocument> ParseFileTree(string json) =>
        Deserialize(json, PanelDataJsonContext.Default.FileTreeDocument);

    /// <summary>Parse a directory listing document.</summary>
    public static Result<DirectoryListingDocument> ParseDirectoryListing(string json) =>
        Deserialize(json, PanelDataJsonContext.Default.DirectoryListingDocument);

    /// <summary>Parse a git status document.</summary>
    public static Result<GitStatusDocument> ParseGitStatus(string json) =>
        Deserialize(json, PanelDataJsonContext.Default.GitStatusDocument);

    /// <summary>Parse a worktree list document.</summary>
    public static Result<WorktreeListDocument> ParseWorktreeList(string json) =>
        Deserialize(json, PanelDataJsonContext.Default.WorktreeListDocument);

    /// <summary>Parse a turn-changes document.</summary>
    public static Result<TurnChangesDocument> ParseTurnChanges(string json) =>
        Deserialize(json, PanelDataJsonContext.Default.TurnChangesDocument);

    /// <summary>Parse a skill freshness document.</summary>
    public static Result<SkillFreshnessDocument> ParseSkillFreshness(string json) =>
        Deserialize(json, PanelDataJsonContext.Default.SkillFreshnessDocument);

    private static Result<T> Deserialize<T>(string? json, JsonTypeInfo<T> info)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return Result.Failure<T>("panel data document is empty");
        }

        try
        {
            T? value = JsonSerializer.Deserialize(json, info);
            return value is null
                ? Result.Failure<T>("panel data document decoded to null")
                : Result.Success(value);
        }
        catch (JsonException ex)
        {
            return Result.Failure<T>($"panel data document is not valid {typeof(T).Name} JSON: {ex.Message}");
        }
    }
}

/// <summary>AOT-safe serializer context for panel-data documents.</summary>
[JsonSerializable(typeof(DiagnosticsPanelDocument))]
[JsonSerializable(typeof(SessionUsageDocument))]
[JsonSerializable(typeof(SubagentsPanelDocument))]
[JsonSerializable(typeof(LogsTailDocument))]
[JsonSerializable(typeof(FileTreeDocument))]
[JsonSerializable(typeof(DirectoryListingDocument))]
[JsonSerializable(typeof(GitStatusDocument))]
[JsonSerializable(typeof(WorktreeListDocument))]
[JsonSerializable(typeof(TurnChangesDocument))]
[JsonSerializable(typeof(SkillFreshnessDocument))]
internal sealed partial class PanelDataJsonContext : JsonSerializerContext
{
}
