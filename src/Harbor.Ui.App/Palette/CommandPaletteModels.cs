namespace Harbor.Ui.App.Palette;

/// <summary>One actionable entry of the command palette.</summary>
public sealed record CommandItem(string Id, string Title, string Detail = "", string Shortcut = "", string Group = "");

/// <summary>
///     Input frame pushed into the command palette. Commit/input continuations are
///     routed by <see cref="CommandPaletteController" /> through action ids, never
///     through callbacks carried in state.
/// </summary>
/// <param name="Title">Frame title.</param>
/// <param name="Breadcrumb">Breadcrumb shown in the query row (empty at root).</param>
/// <param name="Items">Selectable rows of this frame.</param>
/// <param name="IsInput">True when the frame accepts a text value instead of selecting a row.</param>
/// <param name="InputPlaceholder">Placeholder painted when the input frame is empty.</param>
/// <param name="PreserveOrder">Keep seed order for empty-query lists.</param>
/// <param name="Compact">Use the bounded anchored compact presentation.</param>
/// <param name="ActionId">Semantic action id resolved on commit; empty hides on commit.</param>
/// <param name="InputActionId">Semantic action id resolved on input submit; empty hides on submit.</param>
public sealed record PaletteFrame(
    string Title,
    string Breadcrumb,
    IReadOnlyList<CommandItem> Items,
    bool IsInput = false,
    string InputPlaceholder = "",
    bool PreserveOrder = false,
    bool Compact = false,
    string ActionId = "",
    string InputActionId = "");

/// <summary>Immutable state-side frame stored in <see cref="CommandPaletteUiState" />.</summary>
/// <param name="Title">Frame title.</param>
/// <param name="Breadcrumb">Frame breadcrumb.</param>
/// <param name="Items">Immutable selectable rows.</param>
/// <param name="IsInput">True for an input frame.</param>
/// <param name="InputPlaceholder">Input placeholder.</param>
/// <param name="PreserveOrder">Keep seed order for empty-query lists.</param>
/// <param name="Compact">Use the bounded anchored compact presentation.</param>
/// <param name="ActionId">Semantic commit action id.</param>
/// <param name="InputActionId">Semantic input-submit action id.</param>
public sealed record CommandPaletteFrame(
    string Title,
    string Breadcrumb,
    System.Collections.Immutable.ImmutableArray<CommandItem> Items,
    bool IsInput,
    string InputPlaceholder,
    bool PreserveOrder,
    bool Compact,
    string ActionId,
    string InputActionId)
{
    /// <summary>Project a public input frame into immutable state.</summary>
    public static CommandPaletteFrame From(PaletteFrame frame, string? actionId = null, string? inputActionId = null)
    {
        System.Collections.Immutable.ImmutableArray<CommandItem> items;
        if (frame.Items is null)
        {
            items = System.Collections.Immutable.ImmutableArray<CommandItem>.Empty;
        }
        else
        {
            items = [.. frame.Items];
        }

        return new CommandPaletteFrame(
            frame.Title,
            frame.Breadcrumb,
            items,
            frame.IsInput,
            frame.InputPlaceholder,
            frame.PreserveOrder,
            frame.Compact,
            actionId ?? frame.ActionId,
            inputActionId ?? frame.InputActionId);
    }
}

/// <summary>One painted flat row (group header or selectable item).</summary>
public readonly record struct CommandPaletteRow(bool IsHeader, string Text, string Detail, string Shortcut);

/// <summary>Pending item commit staged for the controller/effect adapter.</summary>
public sealed record CommandPaletteCommitRequest(string ActionId, CommandItem Item)
{
    /// <summary>Query active when the commit was staged (recorded on success).</summary>
    public string Query { get; init; } = string.Empty;

    /// <summary>Original frame item matching <see cref="Item" />, when known.</summary>
    public CommandItem? OriginalItem { get; init; }

    /// <summary>True when the palette was in launcher mode at commit time.</summary>
    public bool IsLauncher { get; init; }
}

/// <summary>Pending input-frame submit staged for the controller/effect adapter.</summary>
public sealed record CommandPaletteInputRequest(string ActionId, string Value);

/// <summary>Renderer-neutral semantic action produced by the palette.</summary>
public abstract record CommandPaletteAction
{
    /// <summary>Commit one palette item.</summary>
    public sealed record Commit(
        string ActionId,
        CommandItem Item,
        CommandPaletteCommitRequest? Request = null) : CommandPaletteAction;

    /// <summary>Submit one input frame value.</summary>
    public sealed record Input(string ActionId, string Value) : CommandPaletteAction;
}

/// <summary>Semantic action ids emitted by the built-in palette surfaces.</summary>
public static class CommandPaletteActions
{
    /// <summary>Execute the committed item through the host command/panel adapter.</summary>
    public const string ExecuteItem = "palette.execute-item";
}

/// <summary>Host adapter invoked for palette actions without a frame-local handler.</summary>
public interface ICommandPaletteActionPort
{
    /// <summary>Execute a semantic item commit.</summary>
    Task ExecuteCommitAsync(string actionId, CommandItem item, CancellationToken ct);

    /// <summary>Execute a semantic input submit.</summary>
    Task ExecuteInputAsync(string actionId, string value, CancellationToken ct);
}
