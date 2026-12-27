using System.Collections.Immutable;

namespace Harbor.Ui.App.Palette;

/// <summary>Renderer-neutral messages folded into <see cref="CommandPaletteUiState" />.</summary>
public abstract record CommandPaletteMsg
{
    /// <summary>Show the palette over a flat item list.</summary>
    public sealed record Show(ImmutableArray<CommandItem> Commands) : CommandPaletteMsg;

    /// <summary>Show the fast action launcher over a flat action list.</summary>
    public sealed record ShowLauncher(ImmutableArray<CommandItem> Actions) : CommandPaletteMsg;

    /// <summary>Push one frame onto the stack and show it.</summary>
    public sealed record PushFrame(CommandPaletteFrame Frame) : CommandPaletteMsg;

    /// <summary>Hide the palette and drop the frame stack and pending effects.</summary>
    public sealed record Hide : CommandPaletteMsg;

    /// <summary>Escape: pop a drill-down frame or hide at root.</summary>
    public sealed record Back : CommandPaletteMsg;

    /// <summary>Pop one drill-down frame; hides at root.</summary>
    public sealed record PopFrame : CommandPaletteMsg;

    /// <summary>Remove the last query character, or pop an empty drill-down frame.</summary>
    public sealed record Backspace : CommandPaletteMsg;

    /// <summary>Append one typed rune to the query.</summary>
    public sealed record AppendTyped(string Text) : CommandPaletteMsg;

    /// <summary>Move selection up or down (query history first outside compact frames).</summary>
    public sealed record MoveSelection(bool Up) : CommandPaletteMsg;

    /// <summary>Move selection by one page.</summary>
    public sealed record MovePage(bool Up) : CommandPaletteMsg;

    /// <summary>Commit the highlighted row or input frame.</summary>
    public sealed record Commit : CommandPaletteMsg;

    /// <summary>Record usage/history after the committed item's effect succeeded.</summary>
    public sealed record NoteCommit(CommandPaletteCommitRequest Request) : CommandPaletteMsg;

    /// <summary>Replace the active frame's items, keeping query and selected id.</summary>
    public sealed record RefreshItems(ImmutableArray<CommandItem> Items) : CommandPaletteMsg;

    /// <summary>Add or replace one exact-query alias.</summary>
    public sealed record AddAlias(string Alias, string CanonicalQuery) : CommandPaletteMsg;

    /// <summary>Remove one exact-query alias.</summary>
    public sealed record RemoveAlias(string Alias) : CommandPaletteMsg;

    /// <summary>Drop every alias.</summary>
    public sealed record ClearAliases : CommandPaletteMsg;

    /// <summary>Replace the whole alias table.</summary>
    public sealed record ReplaceAliases(ImmutableDictionary<string, string> Aliases) : CommandPaletteMsg;

    /// <summary>Record the renderer's visible row height and keep the selection visible.</summary>
    public sealed record SyncViewport(int VisibleRows) : CommandPaletteMsg;

    /// <summary>Clear the staged item commit after a host drains it.</summary>
    public sealed record ClearPendingCommit : CommandPaletteMsg;

    /// <summary>Clear the staged input submit after a host drains it.</summary>
    public sealed record ClearPendingInput : CommandPaletteMsg;
}
