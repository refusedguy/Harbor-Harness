using System.Text.Json.Serialization;
using MemoryPack;
namespace Harbor.Abstractions.Models;
/// <summary>
///     Base type for all messages in a session.
/// </summary>
/// <remarks>
///     <para>
///         All messages belong to a session (<see cref="SessionId" />) and carry a stable
///         <see cref="Id" /> (guid) plus a <see cref="CreatedAt" /> timestamp. Messages form an
///         optional tree via <see cref="ParentId" /> — used for compaction summaries and
///         branch-style edits.
///     </para>
///     <para>
///         MemoryPack uses <see cref="MemoryPackUnionAttribute" /> to serialize the polymorphic
///         hierarchy as tagged unions: <c>0</c> = <see cref="UserMessage" />, <c>1</c> =
///         <see cref="AssistantMessage" />, <c>2</c> = <see cref="ToolResultMessage" />.
///         System.Text.Json carries the same cases via the <c>$type</c> discriminator
///         (<c>user</c>/<c>assistant</c>/<c>tool_result</c>), so a base-typed
///         round-trip preserves the runtime case (#87).
///     </para>
/// </remarks>
/// <param name="Id">Stable unique identifier (typically a guid as N-string).</param>
/// <param name="SessionId">The owning session id.</param>
/// <param name="CreatedAt">UTC timestamp when the message was created.</param>
/// <param name="ParentId">Optional parent message id (for compaction summaries and branches).</param>
[MemoryPackable]
[MemoryPackUnion(0, typeof(UserMessage))]
[MemoryPackUnion(1, typeof(AssistantMessage))]
[MemoryPackUnion(2, typeof(ToolResultMessage))]
[JsonPolymorphic(TypeDiscriminatorPropertyName = "$type")]
[JsonDerivedType(typeof(UserMessage), "user")]
[JsonDerivedType(typeof(AssistantMessage), "assistant")]
[JsonDerivedType(typeof(ToolResultMessage), "tool_result")]
public abstract partial record AgentMessage(
    string Id,
    string SessionId,
    DateTimeOffset CreatedAt,
    string? ParentId = null)
{
    /// <summary>
    ///     The role string used in JSONL persistence and LLM conversion
    ///     (e.g. <c>"user"</c>, <c>"assistant"</c>, <c>"tool_result"</c>).
    /// </summary>
    public abstract string Role { get; }

    /// <summary>
    ///     Prototype clone of this message for one other session: a fresh record
    ///     of the same runtime case with only the owning session id re-stamped.
    /// </summary>
    /// <remarks>
    ///     The one cloning point for fork-style history copies (#1571): a
    ///     with-expression on the abstract base record invokes the derived
    ///     case's copy constructor, so <c>user</c>/<c>assistant</c>/
    ///     <c>tool_result</c> keep their runtime type. Fork-like paths call
    ///     this instead of re-deriving a <c>with</c>-chain at each site.
    /// </remarks>
    /// <param name="sessionId">The owning session id for the copy.</param>
    /// <returns>A clone of this message re-stamped to <paramref name="sessionId" />.</returns>
    public AgentMessage CloneForSession(string sessionId) => this with { SessionId = sessionId };
}

/// <summary>
///     User input message.
/// </summary>
/// <param name="Id">Stable unique identifier.</param>
/// <param name="SessionId">The owning session id.</param>
/// <param name="CreatedAt">UTC timestamp.</param>
/// <param name="Content">The user's prompt text.</param>
/// <param name="Agent">The agent name that received the prompt.</param>
/// <param name="Model">The model id targeted at the time of submission.</param>
/// <param name="ParentId">Optional parent message id.</param>
/// <param name="Attachments">
///     Images the user attached to this turn (issue #386). Empty / <see langword="null" /> for
///     the common text-only case, so every existing construction site is unaffected;
///     <see cref="MessageConverter"/> turns each entry into an
///     <c>LlmImageBlock</c> that provider builders serialise per their own wire format.
/// </param>
[MemoryPackable]
public sealed partial record UserMessage(
    string Id,
    string SessionId,
    DateTimeOffset CreatedAt,
    string Content,
    string Agent,
    string Model,
    string? ParentId = null,
    IReadOnlyList<ImageAttachment>? Attachments = null) : AgentMessage(Id, SessionId, CreatedAt, ParentId)
{
    /// <inheritdoc />
    public override string Role => "user";

    /// <summary>True when at least one image rides along with this turn.</summary>
    public bool HasAttachments => Attachments is { Count: > 0 };
}

/// <summary>
///     Assistant response message.
/// </summary>
/// <param name="Id">Stable unique identifier.</param>
/// <param name="SessionId">The owning session id.</param>
/// <param name="CreatedAt">UTC timestamp.</param>
/// <param name="Parts">Ordered content parts (text, thinking, tool calls).</param>
/// <param name="StopReason">Why the model stopped generating.</param>
/// <param name="Usage">Token usage reported by the provider.</param>
/// <param name="Model">The model id that produced this message.</param>
/// <param name="ParentId">Optional parent message id.</param>
/// <param name="IsSummary">Whether this message is a compaction summary.</param>
/// <param name="SummaryFirstKeptId">For summary messages: id of the first tail message kept after compaction.</param>
[MemoryPackable]
public sealed partial record AssistantMessage(
    string Id,
    string SessionId,
    DateTimeOffset CreatedAt,
    IReadOnlyList<ContentPart> Parts,
    StopReason StopReason,
    Usage Usage,
    string Model,
    string? ParentId = null,
    bool IsSummary = false,
    string? SummaryFirstKeptId = null) : AgentMessage(Id, SessionId, CreatedAt, ParentId)
{
    /// <inheritdoc />
    public override string Role => "assistant";

    /// <summary>
    ///     Returns an empty assistant message with a fresh id and zero usage. Used to seed
    ///     the streaming accumulator in <c>AgentLoop</c>.
    /// </summary>
    /// <param name="sessionId">The owning session id.</param>
    /// <param name="model">The model id producing the message.</param>
    /// <returns>An empty <see cref="AssistantMessage" /> ready to accumulate streamed parts.</returns>
    public static AssistantMessage Empty(string sessionId, string model) => new(
        Guid.NewGuid().ToString("N"),
        sessionId,
        DateTimeOffset.UtcNow,
        Array.Empty<ContentPart>(),
        StopReason.Stop,
        new Usage(0, 0),
        model);

    /// <summary>
    ///     Returns a copy of this message with an additional <see cref="TextPart" /> appended.
    /// </summary>
    /// <param name="text">The text to append.</param>
    /// <returns>A new <see cref="AssistantMessage" /> with the appended part.</returns>
    public AssistantMessage AppendText(string text)
        => Append(new TextPart(text));

    /// <summary>
    ///     Returns a copy of this message with an additional <see cref="ThinkingPart" /> appended.
    /// </summary>
    /// <param name="text">The thinking text to append.</param>
    /// <returns>A new <see cref="AssistantMessage" /> with the appended part.</returns>
    public AssistantMessage AppendThinking(string text)
        => Append(new ThinkingPart(text));

    /// <summary>
    ///     Returns a copy of this message with an additional <see cref="ToolCallPart" /> appended.
    /// </summary>
    /// <param name="toolCall">The tool call part to append.</param>
    /// <returns>A new <see cref="AssistantMessage" /> with the appended part.</returns>
    public AssistantMessage AppendToolCall(ToolCallPart toolCall)
        => Append(toolCall);

    /// <summary>
    ///     The one append implementation: copies <see cref="Parts" /> into a new
    ///     array with <paramref name="part" /> at the end and returns a copy of
    ///     this message carrying it.
    /// </summary>
    /// <remarks>
    ///     Manual array copy avoids the LINQ <c>Append(...).ToArray()</c> pipeline,
    ///     which allocates a struct iterator + final array. We allocate exactly
    ///     one array (the new <see cref="Parts" />) and copy the existing items
    ///     by index. A change to the copy strategy (e.g. <c>ImmutableArray</c> or
    ///     spare capacity) lands here once, not in each <c>Append*</c> wrapper.
    /// </remarks>
    /// <param name="part">The content part to append.</param>
    /// <returns>A new <see cref="AssistantMessage" /> with the appended part.</returns>
    private AssistantMessage Append(ContentPart part)
    {
        var newArray = new ContentPart[Parts.Count + 1];
        for (int i = 0; i < Parts.Count; i++)
        {
            newArray[i] = Parts[i];
        }
        newArray[Parts.Count] = part;
        return this with { Parts = newArray };
    }

    /// <summary>
    ///     Returns a copy of this message with the finish metadata set.
    /// </summary>
    /// <param name="reason">Why generation stopped.</param>
    /// <param name="usage">Final token usage from the provider.</param>
    /// <returns>A new <see cref="AssistantMessage" /> with finish metadata.</returns>
    public AssistantMessage WithFinish(StopReason reason, Usage usage) =>
        this with { StopReason = reason, Usage = usage };
}

/// <summary>
///     Message containing results of tool executions.
/// </summary>
/// <param name="Id">Stable unique identifier.</param>
/// <param name="SessionId">The owning session id.</param>
/// <param name="CreatedAt">UTC timestamp.</param>
/// <param name="Results">The tool execution results for this turn.</param>
/// <param name="ParentId">Optional parent message id.</param>
[MemoryPackable]
public sealed partial record ToolResultMessage(
    string Id,
    string SessionId,
    DateTimeOffset CreatedAt,
    IReadOnlyList<ToolResultEntry> Results,
    string? ParentId = null) : AgentMessage(Id, SessionId, CreatedAt, ParentId)
{
    /// <inheritdoc />
    public override string Role => "tool_result";
}

/// <summary>
///     Base type for content parts within a message.
/// </summary>
/// <remarks>
///     A message's <c>Parts</c> array is an ordered sequence of <see cref="ContentPart" />
///     subclasses. MemoryPack serializes them as tagged unions: <c>0</c> = <see cref="TextPart" />,
///     <c>1</c> = <see cref="ThinkingPart" />, <c>2</c> = <see cref="ToolCallPart" />, <c>3</c> = <see cref="FilePart" />.
/// </remarks>
[MemoryPackable]
[MemoryPackUnion(0, typeof(TextPart))]
[MemoryPackUnion(1, typeof(ThinkingPart))]
[MemoryPackUnion(2, typeof(ToolCallPart))]
[MemoryPackUnion(3, typeof(FilePart))]
[JsonPolymorphic(TypeDiscriminatorPropertyName = "$type")]
[JsonDerivedType(typeof(TextPart), "text")]
[JsonDerivedType(typeof(ThinkingPart), "thinking")]
[JsonDerivedType(typeof(ToolCallPart), "tool_call")]
[JsonDerivedType(typeof(FilePart), "file")]
public abstract partial record ContentPart
{
    /// <summary>
    ///     Type discriminator string (e.g. <c>"text"</c>, <c>"thinking"</c>, <c>"tool_call"</c>, <c>"file"</c>).
    /// </summary>
    public abstract string Type { get; }
}

/// <summary>
///     A text content part.
/// </summary>
/// <param name="Text">The text content.</param>
[MemoryPackable]
public sealed partial record TextPart(string Text) : ContentPart
{
    /// <inheritdoc />
    public override string Type => "text";
}

/// <summary>
///     A reasoning/thinking content part (extended thinking, o1 reasoning summaries).
/// </summary>
/// <param name="Text">The reasoning text.</param>
[MemoryPackable]
public sealed partial record ThinkingPart(string Text) : ContentPart
{
    /// <inheritdoc />
    public override string Type => "thinking";
}

/// <summary>
///     A tool call content part.
/// </summary>
/// <param name="Id">The tool call id (matches <see cref="ToolResultEntry.ToolCallId" />).</param>
/// <param name="ToolName">The name of the tool to invoke.</param>
/// <param name="Args">The raw JSON arguments.</param>
[MemoryPackable]
public sealed partial record ToolCallPart(
    string Id,
    string ToolName,
    [property: MemoryPackAllowSerialize] JsonElement Args) : ContentPart
{
    /// <inheritdoc />
    public override string Type => "tool_call";

    /// <summary>
    ///     Create a <see cref="ToolCallPart" /> from a possibly short-lived
    ///     <see cref="JsonElement" />. The args are cloned so the part owns
    ///     them beyond the source <see cref="JsonDocument" /> lifetime (the
    ///     OpenAiWire eager-materialization rule, #86/#87) — the document may
    ///     be disposed right after this call.
    /// </summary>
    /// <param name="id">The tool call id (matches <see cref="ToolResultEntry.ToolCallId" />).</param>
    /// <param name="toolName">The name of the tool to invoke.</param>
    /// <param name="args">The raw JSON arguments (view or owned — cloned).</param>
    public static ToolCallPart Create(string id, string toolName, JsonElement args) =>
        new(id, toolName, OwnedJson.CloneOwned(args));

    // MemoryPack source-gen hook: register the JsonElement formatter before any
    // (de)serialization of ToolCallPart occurs. This ensures the Args member can
    // be round-tripped even though JsonElement is not natively MemoryPackable.
    static partial void StaticConstructor() => JsonElementMemoryPackFormatter.EnsureRegistered();
}

/// <summary>
///     A file content part (image, audio, etc.).
/// </summary>
/// <param name="Path">Logical path of the file.</param>
/// <param name="MimeType">MIME type (e.g. <c>image/png</c>).</param>
/// <param name="SizeBytes">File size in bytes.</param>
/// <param name="Data">Optional in-memory file bytes. May be <see langword="null" /> for lazy loading.</param>
[MemoryPackable]
public sealed partial record FilePart(
    string Path,
    string MimeType,
    long SizeBytes,
    byte[]? Data = null) : ContentPart
{
    /// <inheritdoc />
    public override string Type => "file";
}

/// <summary>
///     The file-level effect a tool result declares (#1100).
/// </summary>
/// <remarks>
///     A result that changed a file carries <see cref="FileChange" />. Every
///     other result carries <see cref="None" />. Consumers branch on this
///     value instead of scanning the output text for "Wrote " or "Edited ".
///     It is a byte-backed enum so it survives a MemoryPack round-trip the
///     same way <see cref="ToolErrorInfo" /> does.
/// </remarks>
public enum ToolResultEffect : byte
{
    /// <summary>No file-level effect declared. The default for every result.</summary>
    None,

    /// <summary>The tool changed a file, so the TUI diff preview records it.</summary>
    FileChange,
}

/// <summary>
///     Result of a single tool execution (returned by ITool.ExecuteAsync).
///     Does not include tool call ID/name — those are added by the agent loop when persisting.
/// </summary>
[MemoryPackable]
public sealed partial record ToolResult
{

    /// <summary>
    ///     Private constructor used by MemoryPack (excludes <see cref="Metadata" /> to
    ///     keep the binary payload type-safe). <see cref="ErrorInfo" /> IS part of the
    ///     binary payload (#1760): it holds primitives only, so the structured code
    ///     survives a round-trip the way <see cref="Metadata" /> never could.
    /// </summary>
    [MemoryPackConstructor]
    private ToolResult(string Output, bool IsError, IReadOnlyList<FileAttachment>? Attachments, IReadOnlyList<DeferredToolContext>? DeferredContexts, ToolErrorInfo? ErrorInfo, ToolResultEffect Effect)
    {
        this.Output = Output;
        this.IsError = IsError;
        this.Attachments = Attachments;
        this.DeferredContexts = DeferredContexts;
        this.ErrorInfo = ErrorInfo;
        this.Effect = Effect;
    }

    /// <summary>
    ///     Public constructor preserving the original positional API.
    /// </summary>
    public ToolResult(string Output, bool IsError, object? Metadata = null, IReadOnlyList<FileAttachment>? Attachments = null)
    {
        this.Output = Output;
        this.IsError = IsError;
        this.Metadata = Metadata;
        this.Attachments = Attachments;
    }
    /// <summary>Tool output text.</summary>
    public string Output { get; init; }

    /// <summary>Whether the result represents an error.</summary>
    public bool IsError { get; init; }

    /// <summary>Optional file attachments.</summary>
    public IReadOnlyList<FileAttachment>? Attachments { get; init; }

    /// <summary>
    ///     The deferred contexts this call produced (#1763) — the tool's second
    ///     exit, next to the ordinary result.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         Three states, and the difference between them is the whole
    ///         point of the exit:
    ///     </para>
    ///     <list type="bullet">
    ///         <item>
    ///             <term><see langword="null" /></term>
    ///             <description>
    ///                 The tool had no deferred context to give. The ordinary
    ///                 result is the whole story, and the loop injects nothing.
    ///             </description>
    ///         </item>
    ///         <item>
    ///             <term>an EMPTY list</term>
    ///             <description>
    ///                 The tool PROMISED a deferred context and it did not
    ///                 arrive — its producer failed, timed out, or was
    ///                 cancelled. The loop reports the miss and keeps the
    ///                 result; the run continues either way.
    ///             </description>
    ///         </item>
    ///         <item>
    ///             <term>a non-empty list</term>
    ///             <description>
    ///                 The context arrived. The loop injects it into the
    ///                 history after the result it belongs to.
    ///             </description>
    ///         </item>
    ///     </list>
    /// </remarks>
    public IReadOnlyList<DeferredToolContext>? DeferredContexts { get; init; }

    /// <summary>
    ///     Optional metadata. Excluded from MemoryPack serialization because
    ///     <see cref="object" /> is not safely serializable across assembly boundaries.
    /// </summary>
    [MemoryPackIgnore]
    public object? Metadata { get; init; }

    /// <summary>
    ///     The structured error of a failed call (#1760): a stable code, a
    ///     class-like name and an optional reason. Null on a success.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         This is a SIBLING of <see cref="Output" />, not a replacement for
    ///         it: <see cref="Output" /> is the message the model reads, this is
    ///         the fact a policy branches on. A failure that carries no code is
    ///         a failure nobody classified — the tool reported it without saying
    ///         why, and inventing a code here would be a guess dressed as a fact.
    ///     </para>
    ///     <para>
    ///         It is a separate typed field rather than a slot in
    ///         <see cref="Metadata" /> because <see cref="Metadata" /> is
    ///         <c>object?</c>-typed, is excluded from MemoryPack, and is dropped
    ///         by both storage backends (#51) — a code parked there would not
    ///         survive a restart.
    ///     </para>
    /// </remarks>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ToolErrorInfo? ErrorInfo { get; init; }

    /// <summary>
    ///     The file-level effect this call declared, #1100.
    ///     <see cref="ToolResultEffect.None" /> unless the tool changed a file.
    /// </summary>
    /// <remarks>
    ///     This is a typed sibling of <see cref="Output" />, not a pattern in
    ///     the text. The TUI diff preview used to scan every tool result for
    ///     "Wrote " and "Edited ", which ran on every completion and broke
    ///     the moment a tool reworded its message. A tool that writes or edits
    ///     a file sets <see cref="ToolResultEffect.FileChange" /> once, here.
    /// </remarks>
    public ToolResultEffect Effect { get; init; }

    /// <summary>
    ///     Returns a successful tool result with optional metadata.
    /// </summary>
    /// <param name="output">The tool output text.</param>
    /// <param name="metadata">Optional metadata (not serialized).</param>
    /// <returns>A <see cref="ToolResult" /> with <see cref="IsError" /> = <see langword="false" />.</returns>
    public static ToolResult Success(string output, object? metadata = null) =>
        new(output, false, metadata);

    /// <summary>
    ///     Returns an error tool result with optional metadata.
    /// </summary>
    /// <param name="output">The error message text.</param>
    /// <param name="metadata">Optional metadata (not serialized).</param>
    /// <returns>A <see cref="ToolResult" /> with <see cref="IsError" /> = <see langword="true" />.</returns>
    public static ToolResult Error(string output, object? metadata = null) =>
        new(output, true, metadata);

    /// <summary>
    ///     Returns an error tool result that carries a structured error code
    ///     (#1760).
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         A tool that knows WHY it failed says so here, and the code travels
    ///         with the result into the transcript and into the model's context.
    ///     </para>
    ///     <para>
    ///         The text LEADS with the code (see
    ///         <see cref="ToolErrorCodes.Format" />), so the model reads a code
    ///         rather than a prose puzzle — and the transcript says the same
    ///         thing to whoever reads it later. The detail is the raw message:
    ///         the code is prepended here, once, so no caller has to remember
    ///         to do it and no output can end up with two codes in front of it.
    ///     </para>
    /// </remarks>
    /// <param name="detail">The raw error detail, without the code.</param>
    /// <param name="error">The structured error (code, name, optional reason).</param>
    /// <param name="metadata">Optional metadata (not serialized).</param>
    /// <returns>A <see cref="ToolResult" /> with <see cref="IsError" /> = <see langword="true" />.</returns>
    public static ToolResult Failed(string detail, ToolErrorInfo error, object? metadata = null) =>
        new(ToolErrorCodes.Format(error.Code, detail), true, metadata) { ErrorInfo = error };
}

/// <summary>
///     Tool execution result with call ID and tool name attached (used in messages).
/// </summary>
[MemoryPackable]
public sealed partial record ToolResultEntry
{

    /// <summary>
    ///     Private constructor used by MemoryPack (excludes <see cref="Metadata" /> to
    ///     keep the binary payload type-safe). <see cref="ErrorInfo" /> IS part of the
    ///     binary payload (#1760) — the structured code has to survive the round-trip
    ///     the same way the message does.
    /// </summary>
    [MemoryPackConstructor]
    private ToolResultEntry(string ToolCallId, string ToolName, string Output, bool IsError, IReadOnlyList<DeferredToolContext>? DeferredContexts, ToolErrorInfo? ErrorInfo)
    {
        this.ToolCallId = ToolCallId;
        this.ToolName = ToolName;
        this.Output = Output;
        this.IsError = IsError;
        this.DeferredContexts = DeferredContexts;
        this.ErrorInfo = ErrorInfo;
    }

    /// <summary>
    ///     Public constructor preserving the original positional API.
    /// </summary>
    public ToolResultEntry(string ToolCallId, string ToolName, string Output, bool IsError, object? Metadata = null)
    {
        this.ToolCallId = ToolCallId;
        this.ToolName = ToolName;
        this.Output = Output;
        this.IsError = IsError;
        this.Metadata = Metadata;
    }
    /// <summary>Tool call ID this result corresponds to.</summary>
    public string ToolCallId { get; init; }

    /// <summary>Name of the tool that produced this result.</summary>
    public string ToolName { get; init; }

    /// <summary>Tool output text.</summary>
    public string Output { get; init; }

    /// <summary>Whether the result represents an error.</summary>
    public bool IsError { get; init; }

    /// <summary>
    ///     The deferred contexts this call produced (#1763), carried with the
    ///     result so the loop can inject them into the history right after it.
    /// </summary>
    /// <remarks>
    ///     The three states are the ones
    ///     <see cref="ToolResult.DeferredContexts" /> documents: <see langword="null" />
    ///     (the tool had none), an empty list (the tool promised one and it did
    ///     not arrive), a non-empty list (it arrived).
    ///     <para>
    ///         The property is omitted from the persisted JSON when it is
    ///         <see langword="null" />, so a session written before #1763 keeps
    ///         the byte-identical shape it had.
    ///     </para>
    /// </remarks>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<DeferredToolContext>? DeferredContexts { get; init; }

    /// <summary>
    ///     Optional path of the spill file holding the full output when the
    ///     persisted JSONL output is a preview. Null for ordinary entries.
    /// </summary>
    /// <remarks>
    ///     JSONL persistence writes a preview plus this locator so a large
    ///     tool result is stored once in the spill file; the reader hydrates
    ///     the full output from the referenced file. Omitted from the JSON
    ///     when null so pre-existing session lines keep their byte shape.
    /// </remarks>
    [MemoryPackIgnore]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SpillPath { get; init; }

    /// <summary>
    ///     Optional metadata. Excluded from MemoryPack serialization because
    ///     <see cref="object" /> is not safely serializable across assembly boundaries.
    /// </summary>
    [MemoryPackIgnore]
    public object? Metadata { get; init; }

    /// <summary>
    ///     The structured error of a failed call (#1760): a stable code, a
    ///     class-like name and an optional reason. Null on a success, and null
    ///     on a failure nobody classified.
    /// </summary>
    /// <remarks>
    ///     This is what lets a policy read the outcome of a call without
    ///     parsing text: "did this time out?", "may this be retried?", "was
    ///     this ever sent?" are three comparisons against a constant. The
    ///     field survives both storage backends (it holds primitives), so the
    ///     code is still there when the session is reloaded.
    /// </remarks>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ToolErrorInfo? ErrorInfo { get; init; }

    /// <summary>
    ///     Build a <see cref="ToolResultEntry" /> from a <see cref="ToolResult" />, attaching the
    ///     call id and tool name from the originating <see cref="ToolCallPart" />.
    /// </summary>
    /// <param name="toolCallId">The originating tool call id.</param>
    /// <param name="toolName">The tool name that produced the result.</param>
    /// <param name="result">The raw tool result.</param>
    /// <returns>A <see cref="ToolResultEntry" /> ready to persist in a <see cref="ToolResultMessage" />.</returns>
    public static ToolResultEntry From(string toolCallId, string toolName, ToolResult result) =>
        new(toolCallId, toolName, result.Output, result.IsError, result.Metadata)
        {
            DeferredContexts = result.DeferredContexts,
            ErrorInfo = result.ErrorInfo,
        };
}

/// <summary>
///     File attachment returned by tools (e.g. read of image file).
/// </summary>
/// <param name="Path">The file path.</param>
/// <param name="MimeType">MIME type of the file (e.g. <c>image/png</c>).</param>
/// <param name="Data">The raw file bytes.</param>
[MemoryPackable]
public sealed partial record FileAttachment(
    string Path,
    string MimeType,
    byte[] Data);

/// <summary>
///     An image the user attached to a turn (issue #386). Carries the probed
///     MIME type and pixel dimensions next to the raw bytes so a reloaded
///     session can describe the attachment without touching the file system
///     again — the file may live on another machine after a session export.
/// </summary>
/// <param name="Path">The path the image was attached from (display + provenance only).</param>
/// <param name="MimeType">MIME type from the magic-byte probe, never the file extension.</param>
/// <param name="Width">Pixel width, or 0 when the container carries no dimension header.</param>
/// <param name="Height">Pixel height, or 0 when the container carries no dimension header.</param>
/// <param name="Data">The raw image bytes.</param>
[MemoryPackable]
public sealed partial record ImageAttachment(
    string Path,
    string MimeType,
    int Width,
    int Height,
    byte[] Data)
{
    /// <summary>True when the probe recovered usable pixel dimensions.</summary>
    public bool HasDimensions => Width > 0 && Height > 0;

    /// <summary>Human-readable <c>WIDTH×HEIGHT</c> label, or the MIME type when unknown.</summary>
    public string DimensionsLabel => HasDimensions ? $"{Width}×{Height}" : MimeType;
}
