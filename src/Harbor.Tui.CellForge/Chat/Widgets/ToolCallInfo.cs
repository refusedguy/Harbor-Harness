namespace Harbor.Tui.CellForge.Widgets;

/// <summary>
/// Identity of the call: stable id + display name + truncated args.
/// CF-E-011: optional diff-preview surface filled from
/// <see cref="Harbor.Ui.Framework.State.DiffPreview"/> — <c>FilePath</c> extracted from the
/// args payload, <c>DiffPreview</c> the 6-line inline preview, <c>DiffFull</c>
/// the full (≤80-line) diff backing the expand path. All optional so existing
/// call sites stay source-compatible.
/// Tool cards: <c>ArgsFull</c> carries the complete single-line args payload
/// for the expanded view; <c>ArgsSummary</c> stays the ≤48-char header slice.
/// </summary>
public readonly record struct ToolCallInfo(
    string Id,
    string ToolName,
    string ArgsSummary,
    string? FilePath = null,
    string? DiffPreview = null,
    string? DiffFull = null,
    string? ArgsFull = null);
