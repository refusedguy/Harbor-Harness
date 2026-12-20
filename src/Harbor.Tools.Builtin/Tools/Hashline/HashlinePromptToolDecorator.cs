using System.Text.Json;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Tools;
using Result = CSharpFunctionalExtensions.Result;

namespace Harbor.Tools.Builtin;

/// <summary>
///     Prompt-only decorator for hashline mode: replaces the model-facing
///     description, snippet and guidelines while forwarding the schema and the
///     execution contract from the wrapped tool unchanged.
/// </summary>
public sealed class HashlinePromptToolDecorator : ITool
{
    private static readonly string[] ReadGuidelines =
    [
        "Use `read` before editing",
        "For large files always pass offset + limit",
        "offset is 1-indexed line number",
        "Binary non-image files are rejected",
        "Hashline mode is on: text lines look like [0001#3fa2] text, and the hash covers line text including indentation",
        "Copy @NNNN#hhhh anchors into the edit tool oldString instead of retyping line text",
    ];

    private static readonly string[] EditGuidelines =
    [
        "Prefer `edit` over `write` for existing files",
        "Make oldString unique (include surrounding context)",
        "Use edits[] for several replacements in one file",
        "Set replaceAll=true only when every occurrence should change",
        "Pass expectedVersion (the [file-version: …] token from your last read/write/edit) so an external change is rejected instead of overwritten",
        "Hashline mode is on: @0007#3fa2 replaces line 7 and @0007#3fa2..@0009#b1c4 replaces lines 7-9 inclusive",
        "Empty newString deletes anchored lines; @0007#3fa2+ inserts newString after line 7 and @0007#3fa2- inserts before line 7",
        "Anchors must match the current line hash; hashes include indentation, and line numbers shift after inserts or deletes so re-read before reusing anchors",
        "Non-anchor oldString keeps exact ordinal matching; replaceAll applies only to exact text",
    ];

    private readonly ITool _inner;
    private readonly string _description;
    private readonly string _promptSnippet;
    private readonly IReadOnlyList<string> _promptGuidelines;

    /// <summary>Wrap <paramref name="inner" /> with hashline prompt text.</summary>
    public HashlinePromptToolDecorator(
        ITool inner,
        string description,
        string promptSnippet,
        IReadOnlyList<string> promptGuidelines)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _description = description;
        _promptSnippet = promptSnippet;
        _promptGuidelines = promptGuidelines;
    }

    internal static ITool ForRead(ITool inner) => new HashlinePromptToolDecorator(
        inner,
        "Read a file. Text: returns lines as [0001#3fa2] text (line number + 4-hex line hash; use offset/limit for large files). Images: returns path/mime/size (vision payload depends on host wiring).",
        "read: Read file contents with line-hash anchors",
        ReadGuidelines);

    internal static ITool ForEdit(ITool inner) => new HashlinePromptToolDecorator(
        inner,
        "Replace text in a file. Single: oldString→newString. Multi: edits[]. Hashline anchors: oldString may be @0007#3fa2 (single line), @0007#3fa2..@0009#b1c4 (inclusive range), @0007#3fa2+ (insert after), or @0007#3fa2- (insert before); empty newString deletes. Otherwise oldString is exact text and must be unique unless replaceAll=true.",
        "edit: Hashline anchor or exact string replacement in a file",
        EditGuidelines);

    /// <inheritdoc />
    public ToolName Name => _inner.Name;

    /// <inheritdoc />
    public string DisplayName => _inner.DisplayName;

    /// <inheritdoc />
    public string Glyph => _inner.Glyph;

    /// <inheritdoc />
    public string Description => _description;

    /// <inheritdoc />
    public JsonDocument ParameterSchema => _inner.ParameterSchema;

    /// <inheritdoc />
    public ExecutionMode ExecutionMode => _inner.ExecutionMode;

    /// <inheritdoc />
    public ToolSafetyProfile SafetyProfile => _inner.SafetyProfile;

    /// <inheritdoc />
    public int? TimeoutMs => _inner.TimeoutMs;

    /// <inheritdoc />
    public string? PromptSnippet => _promptSnippet;

    /// <inheritdoc />
    public IReadOnlyList<string> PromptGuidelines => _promptGuidelines;

    /// <inheritdoc />
    public Result ValidateArguments(JsonElement args) => _inner.ValidateArguments(args);

    /// <inheritdoc />
    public Task<ToolResult> ExecuteAsync(
        JsonElement args,
        ToolContext context,
        CancellationToken cancellationToken = default) =>
        _inner.ExecuteAsync(args, context, cancellationToken);
}
