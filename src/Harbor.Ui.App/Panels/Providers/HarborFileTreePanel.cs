using System.Collections.Immutable;
using System.IO;
using Harbor.Ui.App.Projection;
using Harbor.Ui.App.State;
using Harbor.Ui.Framework.State;
using Harbor.Ui.Framework.Panels;
namespace Harbor.Ui.App.Panels;

/// <summary>
///     Cell-native file-tree panel: tree of the working directory, directories
///     first. j/k/PgUp/PgDn move through visible rows, Enter expands/collapses a
///     directory in place or attaches a file to the composer, h goes to the
///     parent, r refreshes. Build only asks the injected loader; all I/O stays
///     off the render thread.
/// </summary>
public sealed class HarborFileTreePanel : PanelProviderBase
{
    private readonly PanelCursorState _cursor = new("file-tree");

    /// <inheritdoc />
    public override string Id => "file-tree";

    /// <inheritdoc />
    public override string Title => "File Tree";

    /// <inheritdoc />
    public override TuiPanelPlacement DefaultPlacement => TuiPanelPlacement.Left;

    /// <inheritdoc />
    public override int DefaultSize => 32;

    private protected override IReadOnlyList<PanelLine> Render(PanelContext ctx)
    {
        Harbor.Abstractions.Extensions.Ensure.NotNull(ctx);
        string dir = ctx.State.Workspace.ResolvePanelDirectory(Id);
        IPanelDataGateway? loader = ctx.Deps.PanelData;
        if (loader is not null)
        {
            loader.RequestFileTree(Id, dir, ctx.Deps.Store);
        }

        FileTreeSnapshot snapshot = ctx.State.Workspace.FileTreeFor(Id, dir);
        var rows = new List<PanelLine>(16)
        {
            PanelView.Section("File Tree"),
            PanelView.Label(PanelText.ShortenTail(dir, Math.Max(0, ctx.Width - 2))),
            PanelView.Rule(ctx.Width),
        };

        if (snapshot.Status == AsyncStatus.Error)
        {
            rows.Add(PanelView.Error("(cannot read)"));
            if (!string.IsNullOrEmpty(snapshot.Error))
            {
                rows.Add(PanelView.Error(PanelText.Truncate(snapshot.Error, Math.Max(1, ctx.Width - 2))));
            }

            rows.Add(PanelView.Hint("r retry"));
            return rows;
        }

        List<VisibleNode> nodes = Flatten(ctx, Id, snapshot.Entries);
        if (nodes.Count == 0)
        {
            if (loader is null)
            {
                rows.Add(PanelView.Error("Directory loader unavailable."));
                rows.Add(PanelView.Label("This host did not wire a panel-data gateway."));
                return rows;
            }

            rows.Add(snapshot.IsPending || snapshot.Status == AsyncStatus.Idle
                ? PanelView.Hint("(loading…)")
                : PanelView.Hint("(empty directory)"));
            rows.Add(PanelView.Hint("h parent · r refresh"));
            return rows;
        }

        int cursor = _cursor.Clamped(ctx, nodes.Count);
        int footerRows = 1 + (snapshot.Truncated ? 1 : 0);
        int maxVisible = Math.Max(1, ctx.Height - 3 - footerRows);
        if (nodes.Count > maxVisible)
        {
            maxVisible = Math.Max(1, maxVisible - 2);
        }

        int start = Math.Max(0, Math.Min(cursor - maxVisible + 1, Math.Max(0, nodes.Count - maxVisible)));
        int end = Math.Min(nodes.Count, start + maxVisible);
        if (start > 0)
        {
            rows.Add(PanelView.Hint($"↑ {start} more above"));
        }

        for (int i = start; i < end; i++)
        {
            VisibleNode node = nodes[i];
            bool hidden = node.Entry.IsHidden
                || (node.Entry.Name.Length > 0 && node.Entry.Name[0] == '.');
            string icon = node.Expanded ? "▾" : node.Entry.IsDirectory ? "▸" : hidden ? "·" : " ";
            string guide = node.Guide;
            int nameBudget = Math.Max(1, ctx.Width - 4 - guide.Length);
            PanelLine line = PanelView.Row(
                $"{icon} {guide}{PanelText.Truncate(node.Entry.Name, nameBudget)}",
                i == cursor);
            if (i != cursor)
            {
                line = line with
                {
                    Kind = node.Entry.IsDirectory ? PanelLineKind.Accent
                        : hidden ? PanelLineKind.Muted
                        : PanelLineKind.Value,
                };
            }

            rows.Add(line);
        }

        if (end < nodes.Count)
        {
            rows.Add(PanelView.Hint($"↓ {nodes.Count - end} more below"));
        }

        rows.Add(PanelView.Hint("j/k PgUp/PgDn move · Enter expand/attach · h parent · r refresh"));
        if (snapshot.Truncated)
        {
            rows.Add(PanelView.Label(snapshot.TotalCount > 0
                ? $"⋯ first entries of at least {snapshot.TotalCount}"
                : "⋯ listing truncated"));
        }

        return rows;
    }

    /// <inheritdoc />
    public override bool OnKey(UiKey key, PanelContext ctx)
    {
        if (PanelKeys.IsEnter(key))
        {
            string dir = ctx.State.Workspace.ResolvePanelDirectory(Id);
            FileTreeSnapshot snapshot = ctx.State.Workspace.FileTreeFor(Id, dir);
            List<VisibleNode> nodes = Flatten(ctx, Id, snapshot.Entries);
            int cursor = _cursor.Clamped(ctx, nodes.Count);
            VisibleNode? current = cursor >= 0 && cursor < nodes.Count ? nodes[cursor] : null;
            if (current is not null && ctx.Deps.Store is { } enterStore)
            {
                if (current.Entry.IsDirectory)
                {
                    bool wasExpanded = ctx.State.Workspace.IsFileTreeNodeExpanded(Id, current.Entry.FullPath);
                    _ = enterStore.Dispatch(new HarborAppMsg.ToggleFileTreeExpansion(Id, current.Entry.FullPath));
                    if (!wasExpanded
                        && current.Entry.ChildEntries.IsEmpty
                        && ctx.Deps.PanelData is not null)
                    {
                        // The loader walks expanded directories on demand; drop
                        // the settled snapshot so the next frame reloads with
                        // the new expansion set and fills this node's children.
                        _ = enterStore.Dispatch(new HarborAppMsg.InvalidateFileTree(Id));
                    }
                }
                else
                {
                    string existing = ctx.State.Workspace.Input.Text;
                    string separator = existing.Length > 0 && !char.IsWhiteSpace(existing[^1]) ? " " : string.Empty;
                    _ = enterStore.Dispatch(new HarborAppMsg.InputText(existing + separator + "@" + current.Entry.FullPath + " "));
                }
            }

            return true;
        }

        if (key.Mods.IsCommandModifier())
        {
            return false;
        }

        if (key.Code == UiKeyCode.Char && key.Character is 'h' or 'H')
        {
            string currentDir = ctx.State.Workspace.ResolvePanelDirectory(Id);
            if (Path.GetDirectoryName(currentDir) is { Length: > 0 } parent && ctx.Deps.Store is { } parentStore)
            {
                _ = parentStore.Dispatch(new HarborAppMsg.SetPanelDirectory(Id, parent));
            }

            return true;
        }

        if (key.Code == UiKeyCode.Char && key.Character is 'r' or 'R')
        {
            if (ctx.Deps.Store is { } refreshStore)
            {
                _ = refreshStore.Dispatch(new HarborAppMsg.InvalidateFileTree(Id));
            }

            _cursor.Write(ctx, 0);
            return true;
        }

        string directory = ctx.State.Workspace.ResolvePanelDirectory(Id);
        FileTreeSnapshot currentSnapshot = ctx.State.Workspace.FileTreeFor(Id, directory);
        int count = Flatten(ctx, Id, currentSnapshot.Entries).Count;
        int page = Math.Max(1, ctx.Height - 6);
        if (PanelKeys.TryMove(key, _cursor.Clamped(ctx, count), count, page, out int next))
        {
            _cursor.Write(ctx, next);
            return true;
        }

        return false;
    }

    /// <summary>One expanded/collapsed node in display order, with its guide prefix (#1487).</summary>
    private sealed record VisibleNode(FileTreeEntry Entry, string Guide, bool Expanded);

    /// <summary>
    ///     Flatten the loaded tree into the rows currently visible. Pure: reads the
    ///     snapshot and the store's expansion set, does no I/O. Children are shown
    ///     only when their parent directory is expanded, so collapsing hides a whole
    ///     subtree without touching the loaded data or the current directory.
    /// </summary>
    private static List<VisibleNode> Flatten(PanelContext ctx, string id, ImmutableArray<FileTreeEntry> entries)
    {
        var nodes = new List<VisibleNode>();
        for (int i = 0; i < entries.Length; i++)
        {
            AddNode(
                nodes,
                entries[i],
                i == entries.Length - 1,
                prefix: string.Empty,
                depth: 0,
                path => ctx.State.Workspace.IsFileTreeNodeExpanded(id, path));
        }

        return nodes;
    }

    /// <summary>Append one node and, when expanded, its loaded descendants.</summary>
    private static void AddNode(
        List<VisibleNode> nodes,
        FileTreeEntry entry,
        bool isLast,
        string prefix,
        int depth,
        Func<string, bool> isExpanded)
    {
        bool expanded = entry.IsDirectory && isExpanded(entry.FullPath);
        // Depth 0 keeps the old flat look; deeper levels get box-drawing guides.
        string guide = depth == 0 ? string.Empty : prefix + (isLast ? "└── " : "├── ");
        nodes.Add(new VisibleNode(entry, guide, expanded));

        if (!expanded)
        {
            return;
        }

        string childPrefix = depth == 0 ? string.Empty : prefix + (isLast ? "    " : "│   ");
        ImmutableArray<FileTreeEntry> children = entry.ChildEntries;
        for (int i = 0; i < children.Length; i++)
        {
            AddNode(nodes, children[i], i == children.Length - 1, childPrefix, depth + 1, isExpanded);
        }
    }
}
