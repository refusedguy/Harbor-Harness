namespace Harbor.Tui.CellForge.Widgets;

/// <summary>One actionable entry of the command palette.</summary>
public sealed record CommandItem(string Id, string Title, string Detail = "", string Shortcut = "", string Group = "");

/// <summary>Navigation frame for hierarchical drill-down palettes.
/// When <c>PreserveOrder</c> is true, the empty-query list keeps seed
/// order (tree hierarchies) instead of the default Group/Title sort.
/// When <c>Compact</c> is true, the frame uses the bounded anchored picker
/// presentation (no shortcut column, focus marker, 6-9 total rows) instead of
/// the centered modal box.</summary>
public sealed record PaletteFrame(
    string Title,
    string Breadcrumb,
    IReadOnlyList<CommandItem> Items,
    Action<CommandItem>? OnCommit = null,
    bool IsInput = false,
    string InputPlaceholder = "",
    Action<string>? OnInputSubmit = null,
    Func<CommandItem, CancellationToken, Task>? OnCommitAsync = null,
    Func<string, CancellationToken, Task>? OnInputSubmitAsync = null,
    bool PreserveOrder = false,
    bool Compact = false);
