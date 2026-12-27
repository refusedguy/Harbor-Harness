using System.Collections.Immutable;
using CSharpFunctionalExtensions;

namespace Harbor.Ui.App.Overlays;

/// <summary>
///     One file entry of the file picker: display path plus optional detail,
///     directory flag, and inline preview lines supplied by the host.
/// </summary>
public sealed record FilePickerItem(
    string Path,
    string Detail = "",
    bool IsDirectory = false,
    IReadOnlyList<string>? PreviewLines = null);

/// <summary>
///     Rule-based file-picker catalog and filter helpers (ADR-088 S10). The
///     CellForge adapter supplies the exact engine matcher; this default keeps
///     renderer-neutral controllers and tests independent of the TUI engine.
/// </summary>
public static class FilePickerCatalog
{
    /// <summary>Parses one-path-per-line output, relativizing paths under <paramref name="rootDirectory" />.</summary>
    public static IReadOnlyList<FilePickerItem> ParseRgFiles(string? output, string? rootDirectory = null)
    {
        if (string.IsNullOrWhiteSpace(output))
        {
            return [];
        }

        string root = (rootDirectory ?? string.Empty).Replace('\\', '/').TrimEnd('/');
        var items = ImmutableArray.CreateBuilder<FilePickerItem>();
        ReadOnlySpan<char> rest = output.AsSpan();
        while (!rest.IsEmpty)
        {
            int nl = rest.IndexOf('\n');
            ReadOnlySpan<char> raw = nl < 0 ? rest : rest[..nl];
            rest = nl < 0 ? default : rest[(nl + 1)..];
            if (!raw.IsEmpty && raw[^1] == '\r')
            {
                raw = raw[..^1];
            }

            string line = raw.ToString().Trim();
            if (line.Length == 0)
            {
                continue;
            }

            line = line.Replace('\\', '/');
            if (root.Length > 0)
            {
                if (line.StartsWith(root + "/", StringComparison.Ordinal))
                {
                    line = line[(root.Length + 1)..];
                }
                else if (string.Equals(line, root, StringComparison.Ordinal))
                {
                    continue;
                }
            }

            items.Add(new FilePickerItem(line));
        }

        return items.ToImmutable();
    }

    /// <summary>
    ///     Default fuzzy filter over path and detail in the shared generic
    ///     <see cref="Harbor.Ui.Framework.Overlays.PanelFuzzy" /> vocabulary.
    /// </summary>
    public static IReadOnlyList<FilePickerItem> Filter(string query, IReadOnlyList<FilePickerItem> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        if (files.Count == 0)
        {
            return [];
        }

        if (string.IsNullOrEmpty(query))
        {
            return [.. files];
        }

        var ranked = new List<(FilePickerItem Item, int Score)>();
        for (int i = 0; i < files.Count; i++)
        {
            FilePickerItem item = files[i];
            string text = item.Detail.Length == 0 ? item.Path : item.Path + " " + item.Detail;
            int score = Harbor.Ui.Framework.Overlays.PanelFuzzy.Score(text, query);
            if (score >= 0)
            {
                ranked.Add((item, score - i));
            }
        }

        ranked.Sort(static (x, y) => y.Score.CompareTo(x.Score));
        return [.. ranked.Select(static pair => pair.Item)];
    }
}

/// <summary>
///     Immutable file-picker slice state (ADR-088 S10): visibility, source
///     files, filtered results, query and selection/scroll. Navigation and
///     preview clipping live in <see cref="FilePickerReducer" /> and
///     <see cref="FilePickerController" />.
/// </summary>
public sealed record FilePickerUiState(
    bool Visible,
    ImmutableArray<FilePickerItem> Files,
    ImmutableArray<FilePickerItem> Results,
    string Query,
    int SelectedIndex,
    int ScrollOffset)
{
    /// <summary>Page step for PageUp/PageDown.</summary>
    public const int PageRows = 5;

    /// <summary>Max preview body lines kept per item.</summary>
    public const int MaxPreviewLines = 32;

    /// <summary>Closed picker.</summary>
    public static readonly FilePickerUiState Empty = new(false, [], [], string.Empty, 0, 0);

    /// <summary>
    ///     Currently selected entry, or <see cref="Maybe{T}.None" /> when the result set is
    ///     empty. An empty set is not a missing value, it is a state the picker is in.
    /// </summary>
    public Maybe<FilePickerItem> SelectedItem =>
        Results.Length == 0
            ? Maybe<FilePickerItem>.None
            : Maybe.From(Results[Math.Min(SelectedIndex, Results.Length - 1)]);
}

/// <summary>Messages folded into <see cref="FilePickerUiState" />.</summary>
public abstract record FilePickerMsg
{
    /// <summary>Open the picker over a file list.</summary>
    public sealed record Show(ImmutableArray<FilePickerItem> Files) : FilePickerMsg;

    /// <summary>Close the picker and clear transient results.</summary>
    public sealed record Hide : FilePickerMsg;

    /// <summary>Move selection by a delta, clamped to the result range.</summary>
    public sealed record Move(int Delta) : FilePickerMsg;

    /// <summary>Select a result index, clamped to the result range.</summary>
    public sealed record MoveTo(int Index) : FilePickerMsg;

    /// <summary>Remove the last query character.</summary>
    public sealed record Backspace : FilePickerMsg;

    /// <summary>Append query text (one typed rune).</summary>
    public sealed record Append(string Text) : FilePickerMsg;

    /// <summary>Keep the selected row inside a viewport of the given row count.</summary>
    public sealed record EnsureVisible(int Rows) : FilePickerMsg;
}

/// <summary>
///     Pure file-picker transitions over <see cref="FilePickerUiState" />.
///     The optional filter delegate lets a renderer keep its engine matcher
///     without moving that matcher into the renderer-neutral app layer.
/// </summary>
public static class FilePickerReducer
{
    /// <summary>Fold one file-picker message into the immutable state.</summary>
    public static FilePickerUiState Reduce(
        FilePickerUiState state,
        FilePickerMsg message,
        Func<string, IReadOnlyList<FilePickerItem>, IReadOnlyList<FilePickerItem>>? filter = null)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(message);
        return message switch
        {
            FilePickerMsg.Show show => Show(state, show.Files, filter),
            FilePickerMsg.Hide => Hide(state),
            FilePickerMsg.Move move => Move(state, move.Delta),
            FilePickerMsg.MoveTo moveTo => MoveTo(state, moveTo.Index),
            FilePickerMsg.Backspace => Backspace(state, filter),
            FilePickerMsg.Append append => Append(state, append.Text, filter),
            FilePickerMsg.EnsureVisible visible => EnsureVisible(state, visible.Rows),
            _ => state,
        };
    }

    /// <summary>Open the picker over <paramref name="files" /> and refilter the empty query.</summary>
    public static FilePickerUiState Show(
        FilePickerUiState state,
        IReadOnlyList<FilePickerItem> files,
        Func<string, IReadOnlyList<FilePickerItem>, IReadOnlyList<FilePickerItem>>? filter = null)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(files);
        ImmutableArray<FilePickerItem> source = [.. files];
        return Refilter(state with { Files = source, Visible = true }, string.Empty, filter);
    }

    /// <summary>Close the picker and clear transient results/query/selection.</summary>
    public static FilePickerUiState Hide(FilePickerUiState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return state with
        {
            Visible = false,
            Results = [],
            Query = string.Empty,
            SelectedIndex = 0,
            ScrollOffset = 0,
        };
    }

    /// <summary>Move the selection by <paramref name="delta" /> with clamping.</summary>
    public static FilePickerUiState Move(FilePickerUiState state, int delta)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.Results.Length == 0)
        {
            return state;
        }

        return state with { SelectedIndex = Math.Clamp(state.SelectedIndex + delta, 0, state.Results.Length - 1) };
    }

    /// <summary>Select the result at <paramref name="index" /> with clamping.</summary>
    public static FilePickerUiState MoveTo(FilePickerUiState state, int index)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.Results.Length == 0)
        {
            return state;
        }

        return state with { SelectedIndex = Math.Clamp(index, 0, state.Results.Length - 1) };
    }

    /// <summary>Remove the last query character and refilter when there was one.</summary>
    public static FilePickerUiState Backspace(
        FilePickerUiState state,
        Func<string, IReadOnlyList<FilePickerItem>, IReadOnlyList<FilePickerItem>>? filter = null)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.Query.Length == 0)
        {
            return state;
        }

        return Refilter(state with { Query = state.Query[..^1] }, state.Query[..^1], filter);
    }

    /// <summary>Append query text and refilter.</summary>
    public static FilePickerUiState Append(
        FilePickerUiState state,
        string text,
        Func<string, IReadOnlyList<FilePickerItem>, IReadOnlyList<FilePickerItem>>? filter = null)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (string.IsNullOrEmpty(text))
        {
            return state;
        }

        string query = state.Query + text;
        return Refilter(state with { Query = query }, query, filter);
    }

    /// <summary>Keep the selected row inside a <paramref name="rows" />-row viewport.</summary>
    public static FilePickerUiState EnsureVisible(FilePickerUiState state, int rows)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.Results.Length == 0)
        {
            return state;
        }

        int selected = Math.Clamp(state.SelectedIndex, 0, state.Results.Length - 1);
        int viewport = Math.Max(1, rows);
        int offset = state.ScrollOffset;
        if (selected < offset)
        {
            offset = selected;
        }
        else if (selected >= offset + viewport)
        {
            offset = selected - viewport + 1;
        }

        offset = Math.Clamp(offset, 0, Math.Max(0, state.Results.Length - 1));
        return state.SelectedIndex == selected && state.ScrollOffset == offset
            ? state
            : state with { SelectedIndex = selected, ScrollOffset = offset };
    }

    /// <summary>Clips preview lines to <see cref="FilePickerUiState.MaxPreviewLines" />.</summary>
    public static IReadOnlyList<string> ClipPreview(IReadOnlyList<string>? lines)
    {
        if (lines is null || lines.Count == 0)
        {
            return [];
        }

        if (lines.Count <= FilePickerUiState.MaxPreviewLines)
        {
            return lines;
        }

        var clipped = new List<string>(FilePickerUiState.MaxPreviewLines);
        for (int i = 0; i < FilePickerUiState.MaxPreviewLines; i++)
        {
            clipped.Add(lines[i] ?? string.Empty);
        }

        return clipped;
    }

    private static FilePickerUiState Refilter(
        FilePickerUiState state,
        string query,
        Func<string, IReadOnlyList<FilePickerItem>, IReadOnlyList<FilePickerItem>>? filter)
    {
        IReadOnlyList<FilePickerItem> filtered = filter is null
            ? FilePickerCatalog.Filter(query, state.Files)
            : filter(query, state.Files);
        return state with
        {
            Results = [.. filtered],
            SelectedIndex = 0,
            ScrollOffset = 0,
        };
    }
}

/// <summary>
///     Renderer-neutral file-picker controller (ADR-088 S10): owns the
///     immutable picker state, host-supplied preview fallback/commit hook and
///     semantic selection/query operations. Key decoding and paint stay in the
///     CellForge adapter.
/// </summary>
public sealed class FilePickerController
{
    private readonly Action<FilePickerItem>? _commit;
    private readonly Func<FilePickerItem, IReadOnlyList<string>?>? _preview;
    private readonly Func<string, IReadOnlyList<FilePickerItem>, IReadOnlyList<FilePickerItem>>? _filter;

    /// <summary>Creates a picker controller with optional commit/preview/filter hooks.</summary>
    public FilePickerController(
        Action<FilePickerItem>? commit = null,
        Func<FilePickerItem, IReadOnlyList<string>?>? preview = null,
        Func<string, IReadOnlyList<FilePickerItem>, IReadOnlyList<FilePickerItem>>? filter = null)
    {
        _commit = commit;
        _preview = preview;
        _filter = filter;
    }

    /// <summary>Current immutable picker state.</summary>
    public FilePickerUiState State { get; private set; } = FilePickerUiState.Empty;

    /// <summary>True while the picker is open.</summary>
    public bool Visible => State.Visible;

    /// <summary>Current query text.</summary>
    public string Query => State.Query;

    /// <summary>Current filtered result set.</summary>
    public IReadOnlyList<FilePickerItem> Results => State.Results;

    /// <summary>Index into <see cref="Results" />.</summary>
    public int SelectedIndex => State.SelectedIndex;

    /// <summary>Currently selected entry, or None when no result matches.</summary>
    public Maybe<FilePickerItem> SelectedItem => State.SelectedItem;

    /// <summary>Preview lines for the selected entry (host fallback, clipped).</summary>
    public IReadOnlyList<string> SelectedPreview => ResolvePreview(State.SelectedItem);

    /// <summary>Open the picker over <paramref name="files" />.</summary>
    public void Show(IReadOnlyList<FilePickerItem> files) =>
        State = FilePickerReducer.Show(State, files, _filter);

    /// <summary>Hide the picker and clear transient result state.</summary>
    public void Hide() => State = FilePickerReducer.Hide(State);

    /// <summary>Apply one semantic file-picker message.</summary>
    public void Dispatch(FilePickerMsg message) =>
        State = FilePickerReducer.Reduce(State, message, _filter);

    /// <summary>Move the selection by <paramref name="delta" /> and keep it visible.</summary>
    public void Move(int delta, int rows)
    {
        State = FilePickerReducer.EnsureVisible(FilePickerReducer.Move(State, delta), rows);
    }

    /// <summary>Select <paramref name="index" /> and keep it visible.</summary>
    public void MoveTo(int index, int rows)
    {
        State = FilePickerReducer.EnsureVisible(FilePickerReducer.MoveTo(State, index), rows);
    }

    /// <summary>Remove the last query character and refilter.</summary>
    public void Backspace() => State = FilePickerReducer.Backspace(State, _filter);

    /// <summary>Append typed text to the query and refilter.</summary>
    public void Append(string text) => State = FilePickerReducer.Append(State, text, _filter);

    /// <summary>Clip the selection into a viewport of <paramref name="rows" /> rows.</summary>
    public void EnsureVisible(int rows) => State = FilePickerReducer.EnsureVisible(State, rows);

    /// <summary>Commit the selected item: hides first, then invokes the host hook.</summary>
    public bool CommitSelected()
    {
        Maybe<FilePickerItem> selected = State.SelectedItem;
        if (selected.HasNoValue)
        {
            return false;
        }

        FilePickerItem item = selected.Value;
        Hide();
        _commit?.Invoke(item);
        return true;
    }

    /// <summary>Resolve preview lines for an item through inline lines or the host fallback.</summary>
    public IReadOnlyList<string> ResolvePreview(Maybe<FilePickerItem> selected)
    {
        if (selected.HasNoValue)
        {
            return [];
        }

        FilePickerItem item = selected.Value;
        IReadOnlyList<string>? lines = item.PreviewLines ?? _preview?.Invoke(item);
        if (lines is null || lines.Count == 0)
        {
            return item.IsDirectory ? ["(directory)"] : [];
        }

        return FilePickerReducer.ClipPreview(lines);
    }
}
