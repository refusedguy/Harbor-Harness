using System.Collections.Immutable;
using Harbor.Ui.Framework.State;

namespace Harbor.Tui.CellForge.Generic.Widgets;

/// <summary>
/// Host-side adapter from the store's <see cref="FileTreeSnapshot"/> to the
/// neutral <see cref="GenericTreeView"/> forest. Kept in the Harbor chat shell
/// so the primitive layer stays free of State references.
/// </summary>
public static class GenericTreeSnapshotAdapter
{
    /// <summary>Project one loaded <see cref="FileTreeEntry"/> into a neutral node.</summary>
    public static GenericTreeNode FromFileTreeEntry(FileTreeEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ImmutableArray<FileTreeEntry> loaded = entry.ChildEntries;
        var children = new GenericTreeNode[loaded.Length];
        for (int i = 0; i < loaded.Length; i++)
        {
            children[i] = FromFileTreeEntry(loaded[i]);
        }

        return new GenericTreeNode(entry.Name, entry.FullPath, entry.IsDirectory, children, entry.IsHidden);
    }

    /// <summary>Replace the view's forest with the entries of a settled snapshot.</summary>
    public static void SetSnapshot(this GenericTreeView view, FileTreeSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(snapshot);
        ImmutableArray<FileTreeEntry> entries = snapshot.Entries;
        var roots = new GenericTreeNode[entries.Length];
        for (int i = 0; i < entries.Length; i++)
        {
            roots[i] = FromFileTreeEntry(entries[i]);
        }

        view.SetRoots(roots);
    }

    /// <summary>Build a view over a settled file-tree snapshot.</summary>
    public static GenericTreeView FromSnapshot(FileTreeSnapshot snapshot)
    {
        var view = new GenericTreeView();
        view.SetSnapshot(snapshot);
        return view;
    }
}
