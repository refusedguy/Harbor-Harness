using System.Text;
using Harbor.Tui.CellForge.Generic.Widgets;

namespace Harbor.Tui.CellForge.Widgets;

/// <summary>Visible window of flat rows produced for one paint.</summary>
internal readonly record struct CommandPaletteWindow(
    bool UseExternal,
    int SelectedVisualRow,
    int FirstVisibleRow);

/// <summary>
///     Owns the command palette's content and navigation state: frame stack,
///     query, fuzzy filtering and ranking policies, aliases, recent launcher
///     items, flattened rows, selectable indices, pending continuations and
///     viewport/nav state. <see cref="CommandPaletteView" /> paints from this
///     state and routes key input into its transitions.
/// </summary>
public sealed class CommandPaletteModel
{
    private const int PageRows = 5;

    // #3629: the same BCL-only policies the desktop palette uses. They live
    // across Show/Hide so usage ranking and query history survive reopening.
    private readonly global::Harbor.Ui.Framework.ViewModels.CommandPalettePolicies _policies = new();

    private readonly Stack<PaletteFrame> _frames = new();
    private IReadOnlyList<CommandItem> _commands = [];
    private List<CommandItem> _results = [];
    private List<(bool IsHeader, string Text, string Detail, string Shortcut)> _flatView = new();
    private List<int> _selectableIndices = new();
    private readonly List<CommandItem> _recent = new();
    private bool _launcherMode;
    private string _query = string.Empty;
    private int _selected;
    private readonly ScrollableViewport _viewport = new();
    private readonly GenericNavState _navState = new();

    // Async continuations: the frame carries its own handler, so hosts need
    // no parallel stacks. Esc/Hide drops the pending continuation with the frame.
    private (CommandItem Item, Func<CommandItem, CancellationToken, Task> Handler)? _pendingCommit;
    private (string Value, Func<string, CancellationToken, Task> Handler)? _pendingInput;

    /// <summary>
    /// External navigation state (selection + scroll over the selectable
    /// subset), count-synced with the selectable count on every
    /// <see cref="Refilter" />/<see cref="Hide" />. Mutating it directly (e.g.
    /// <see cref="GenericNavState.SelectNext" />) drives the stateful
    /// <c>Paint(buffer, rect, navState)</c> overload on
    /// <see cref="CommandPaletteView" />.
    /// </summary>
    public GenericNavState NavState => _navState;

    /// <summary>Invoked with the chosen item on Enter; the palette hides itself first.</summary>
    public Action<CommandItem>? OnCommit { get; set; }

    /// <summary>True while the palette is shown.</summary>
    public bool Visible { get; private set; }

    /// <summary>Current query text.</summary>
    public string Query => _query;

    /// <summary>Current breadcrumb from the active frame (empty for root).</summary>
    public string CurrentBreadcrumb => _frames.Count > 0 ? _frames.Peek().Breadcrumb : string.Empty;

    /// <summary>Last submitted input value (consumed by the host after an input frame submit).</summary>
    public string LastInputValue { get; set; } = string.Empty;

    /// <summary>Raised after a drill-down frame is popped (Escape / Backspace on empty).</summary>
    public event EventHandler? FramePopped;

    /// <summary>Current filtered+ranked result set (all suggestions when the query is empty).</summary>
    public IReadOnlyList<CommandItem> Results => _results;

    /// <summary>Recently committed launcher items, most recent first.</summary>
    public IReadOnlyList<CommandItem> RecentItems => _recent;

    /// <summary>True when the palette is acting as the fast action launcher.</summary>
    public bool IsLauncher => _launcherMode;

    /// <summary>True when the active frame asks for the compact anchored picker.</summary>
    public bool IsCompact => _frames.Count > 0 && _frames.Peek().Compact;

    /// <summary>Queries committed through this palette, oldest first (#2682 Z01).</summary>
    public IReadOnlyList<string> RecentQueries => _policies.RecentQueries;

    /// <summary>Exact-query aliases, case-insensitive (#2682 Z03). Alias values are canonical query text, not item ids.</summary>
    public IReadOnlyDictionary<string, string> Aliases => _policies.Aliases;

    /// <summary>Index into the selectable subset of the flat rows.</summary>
    public int SelectedIndex => _selected;

    /// <summary>Scroll viewport over the flat (headers + items) row space.</summary>
    public ScrollableViewport Viewport => _viewport;

    /// <summary>Flattened header/item rows painted by the view.</summary>
    internal IReadOnlyList<(bool IsHeader, string Text, string Detail, string Shortcut)> Rows => _flatView;

    /// <summary>Number of selectable rows (group headers excluded).</summary>
    internal int SelectableCount => _selectableIndices.Count;

    /// <summary>Current frame stack depth.</summary>
    internal int FrameDepth => _frames.Count;

    /// <summary>True when the active frame is an input frame.</summary>
    internal bool IsInputFrame => _frames.Count > 0 && _frames.Peek().IsInput;

    /// <summary>Placeholder painted by the active input frame.</summary>
    internal string InputPlaceholder => _frames.Count > 0 ? _frames.Peek().InputPlaceholder : string.Empty;

    /// <summary>Map an alias such as "quit" to the query text of its canonical row (#2682 Z03).</summary>
    public void AddAlias(string alias, string canonicalQuery) => _policies.Aliases[alias] = canonicalQuery;

    /// <summary>Remove an alias. Returns false when it was not present.</summary>
    public bool RemoveAlias(string alias) => _policies.Aliases.Remove(alias);

    /// <summary>Clear all aliases, e.g. when a host swaps in a different command catalog.</summary>
    public void ClearAliases() => _policies.Aliases.Clear();

    /// <summary>Take the staged commit continuation (cleared on read).</summary>
    public (CommandItem Item, Func<CommandItem, CancellationToken, Task> Handler)? TakePendingCommit()
    {
        var p = _pendingCommit;
        _pendingCommit = null;
        return p;
    }

    /// <summary>Take the staged input continuation (cleared on read).</summary>
    public (string Value, Func<string, CancellationToken, Task> Handler)? TakePendingInput()
    {
        var p = _pendingInput;
        _pendingInput = null;
        return p;
    }

    /// <summary>
    /// Replaces the active frame's items, keeps the typed query and tries to
    /// keep the selected item id (used by live panel-row status updates).
    /// </summary>
    public void RefreshItems(IReadOnlyList<CommandItem> items)
    {
        Harbor.Abstractions.Extensions.Ensure.NotNull(items);
        if (_frames.Count == 0)
        {
            Show(items);
            return;
        }

        string? selectedId = _selected >= 0 && _selected < _results.Count
            ? _results[_selected].Id
            : null;
        PaletteFrame top = _frames.Pop();
        _frames.Push(top with { Items = items });
        _commands = items;
        Refilter();
        if (selectedId is not null)
        {
            int index = -1;
            for (int i = 0; i < _results.Count; i++)
            {
                if (string.Equals(_results[i].Id, selectedId, StringComparison.Ordinal))
                {
                    index = i;
                    break;
                }
            }

            if (index >= 0)
            {
                _selected = index;
                _navState.MoveTo(index);
                EnsureVisible();
            }
        }

        Visible = true;
    }

    public void Show(IReadOnlyList<CommandItem> commands)
    {
        Harbor.Abstractions.Extensions.Ensure.NotNull(commands);
        _launcherMode = false;
        _frames.Clear();
        PushFrame(new PaletteFrame("Commands", "", commands, null));
    }

    /// <summary>
    /// Shows the fast action launcher: live fuzzy search, a Recent section
    /// when the query is empty, and shortcut hints painted at the right edge.
    /// </summary>
    public void ShowLauncher(IReadOnlyList<CommandItem> actions)
    {
        Harbor.Abstractions.Extensions.Ensure.NotNull(actions);
        _launcherMode = true;
        _frames.Clear();
        PushFrame(new PaletteFrame("Actions", "", actions, null));
    }

    /// <summary>Shows the default action launcher catalog.</summary>
    public void ShowLauncherDefault(bool useNerdFont = false) =>
        ShowLauncher(CommandPaletteCatalog.GetLauncherCatalog(useNerdFont));

    /// <summary>
    /// Shows the CF-E-017 default catalog (slash + builtin) without the host
    /// assembling item lists by hand. Behavior of <see cref="Show" />,
    /// filtering, groups, navigation and <see cref="OnCommit" /> is unchanged.
    /// </summary>
    /// <param name="useNerdFont">When true, builtin titles use Nerd Font glyphs; otherwise ASCII fallbacks.</param>
    public void ShowDefaultCatalog(bool useNerdFont = false)
    {
        Show(CommandPaletteCatalog.GetDefaultCatalog(useNerdFont));
    }

    public void Hide()
    {
        _frames.Clear();
        _policies.ResetHistoryNavigation();
        _pendingCommit = null;
        _pendingInput = null;
        Visible = false;
        _results = [];
        _flatView = new();
        _selectableIndices = new();
        _query = string.Empty;
        _selected = 0;
        _viewport.SetTotal(0);
        _navState.SetContent(0);
    }

    public void PushFrame(PaletteFrame frame)
    {
        Harbor.Abstractions.Extensions.Ensure.NotNull(frame);
        _frames.Push(frame);
        _pendingCommit = null;
        _pendingInput = null;
        _commands = frame.Items;
        _query = string.Empty;
        _policies.ResetHistoryNavigation();
        _selected = 0;
        LastInputValue = string.Empty;
        Visible = true;
        Refilter();
    }

    public bool PopFrame()
    {
        if (_frames.Count > 1)
        {
            _frames.Pop();
            _pendingCommit = null;
            _pendingInput = null;
            var prev = _frames.Peek();
            _commands = prev.Items;
            _query = string.Empty;
            _policies.ResetHistoryNavigation();
            _selected = 0;
            Refilter();
            FramePopped?.Invoke(this, EventArgs.Empty);
            return true;
        }

        Hide();
        return false;
    }

    /// <summary>Escape: pops a drill-down frame or hides the palette.</summary>
    internal void Back() => PopFrame();

    /// <summary>Backspace: edits the query, or pops a drill-down frame when empty.</summary>
    internal void Backspace()
    {
        if (_query.Length > 0)
        {
            _policies.ResetHistoryNavigation();
            _query = _query[..^1];
            Refilter();
        }
        else if (_frames.Count > 1)
        {
            PopFrame();
        }
    }

    /// <summary>Appends one typed rune to the query.</summary>
    internal void AppendTyped(Rune rune)
    {
        _policies.ResetHistoryNavigation();
        _query += rune.ToString();
        Refilter();
    }

    /// <summary>Up/Down: query history first, then selection movement.</summary>
    internal bool MoveSelection(bool up)
    {
        if (_selectableIndices.Count == 0 && _query.Length == 0)
        {
            return false;
        }

        if (!IsCompact && TryNavigateHistory(up))
        {
            return true;
        }

        if (_selectableIndices.Count > 0)
        {
            Move(up ? -1 : 1);
        }

        return true;
    }

    /// <summary>PageUp/PageDown: moves by a page when selectable rows exist.</summary>
    internal bool MovePage(bool up)
    {
        if (_selectableIndices.Count == 0)
        {
            return false;
        }

        Move(up ? -PageRows : PageRows);
        return true;
    }

    /// <summary>Enter: stage async continuations on the frame, never on a host-side stack.</summary>
    internal void Commit()
    {
        if (_frames.Count > 0 && _frames.Peek() is { IsInput: true } inputFrame)
        {
            var val = _query.Trim();
            LastInputValue = val;
            if (inputFrame.OnInputSubmitAsync is { } submitAsync)
            {
                _pendingInput = (val, submitAsync);
                return;
            }

            var submit = inputFrame.OnInputSubmit;
            Hide();
            submit?.Invoke(val);
            return;
        }

        if (_selectableIndices.Count == 0)
        {
            return;
        }

        InvokeSelected();
    }

    /// <summary>
    /// Resolves the visible row window for one paint: the active frame's
    /// selectable selection and first visual row, from a count-compatible
    /// external nav state when supplied, otherwise from the widget viewport.
    /// </summary>
    internal CommandPaletteWindow ResolveWindow(int availableRows, GenericNavState? navState)
    {
        if (navState is not null && _selectableIndices.Count > 0 && navState.Count == _selectableIndices.Count)
        {
            navState.Sync(Math.Max(1, availableRows));
            int selIdx = navState.Selected;
            int pickedVis = selIdx >= 0 && selIdx < _selectableIndices.Count
                ? _selectableIndices[selIdx]
                : -1;
            int firstVis = _selectableIndices[Math.Clamp(navState.Offset, 0, _selectableIndices.Count - 1)];
            if (firstVis > 0 && _flatView[firstVis - 1].IsHeader)
            {
                firstVis--;
            }

            return new CommandPaletteWindow(true, pickedVis, firstVis);
        }

        _viewport.Configure(_flatView.Count, Math.Max(1, availableRows));
        EnsureVisible();
        int selected = _selectableIndices.Count > 0 ? Math.Min(_selected, _selectableIndices.Count - 1) : -1;
        int picked = selected >= 0 ? _selectableIndices[selected] : -1;
        int first = (int)_viewport.Offset;
        return new CommandPaletteWindow(false, picked, first);
    }

    private void Move(int delta)
    {
        _selected = Math.Clamp(_selected + delta, 0, _selectableIndices.Count - 1);
        _navState.MoveTo(_selected); // #3628: keyboard nav drives external state too
        EnsureVisible();
    }

    /// <summary>
    /// #2682 Z01: Up/Down first walk typed query history. The typed text is
    /// adopted as the new query and refiltered; the result selection stays put.
    /// </summary>
    private bool TryNavigateHistory(bool up)
    {
        if (!_policies.TryNavigateHistory(up, _query, out string next))
        {
            return false;
        }

        _query = next;
        Refilter();
        return true;
    }

    /// <summary>
    /// Commit the highlighted row. The shared policies record the typed query
    /// and the row's usage only when a command actually ran, not when the
    /// frame pushed a drill-down or the host handler threw (#2682 Z01/Z02).
    /// </summary>
    private void InvokeSelected()
    {
        int resultIndex = Math.Min(_selected, _selectableIndices.Count - 1);
        var chosen = _results[resultIndex];

        if (_frames.Count > 0 && _frames.Peek().OnCommitAsync is { } commitAsync)
        {
            _pendingCommit = (chosen, commitAsync);
            NoteSelection(chosen);
            return;
        }

        int frameDepthBefore = _frames.Count;
        if (_frames.Count > 0 && _frames.Peek().OnCommit is { } frameCommit)
        {
            frameCommit.Invoke(chosen);
        }
        else if (OnCommit is not null)
        {
            OnCommit.Invoke(chosen);
        }

        if (_frames.Count <= frameDepthBefore)
        {
            NoteSelection(chosen);
            Hide();
        }
    }

    /// <summary>#2682 Z01/Z02: commit the typed query and the chosen row's usage count.</summary>
    private void NoteSelection(CommandItem item)
    {
        _policies.NoteQuery(_query);
        _policies.NoteInvocation(item.Group, item.Title);
        if (_launcherMode)
        {
            CommandItem original = item;
            for (int i = 0; i < _commands.Count; i++)
            {
                if (string.Equals(_commands[i].Id, item.Id, StringComparison.Ordinal))
                {
                    original = _commands[i];
                    break;
                }
            }

            for (int i = _recent.Count - 1; i >= 0; i--)
            {
                if (string.Equals(_recent[i].Id, original.Id, StringComparison.Ordinal))
                {
                    _recent.RemoveAt(i);
                }
            }

            _recent.Insert(0, original);
            if (_recent.Count > 5)
            {
                _recent.RemoveRange(5, _recent.Count - 5);
            }
        }
    }

    /// <summary>Adapts the engine-local scorer to the shared policy's (text, query) shape.</summary>
    private static int Score(string text, string query) => FuzzyMatcher.Score(query, text) ?? -1;

    private void Refilter()
    {
        // Filter returns a thread-local reusable buffer; copy it before the
        // group/title sort below so _commands (the frame's source) is never
        // reordered and this palette's results survive another palette's pass.
        // #3629: aliases resolve before the fuzzy pass, exactly as in the
        // desktop palette; FuzzyMatcher remains this engine's scorer.
        string query = _policies.ResolveQuery(_query);
        List<CommandItem> matches = new(
            FuzzyMatcher.Filter(query, _commands, static c => c.Title + " " + c.Detail + " " + c.Group));

        if (query.Length == 0 && !(_frames.TryPeek(out var top) && top.PreserveOrder))
        {
            matches.Sort((a, b) =>
            {
                int gc = string.Compare(a.Group, b.Group, StringComparison.Ordinal);
                if (gc != 0) return gc;
                return string.Compare(a.Title, b.Title, StringComparison.Ordinal);
            });
        }

        if (query.Length > 0)
        {
            var ranked = new List<(CommandItem Item, double Score, int Index)>(matches.Count);
            for (int i = 0; i < matches.Count; i++)
            {
                CommandItem item = matches[i];
                double score = global::Harbor.Ui.Framework.ViewModels.CommandPalettePolicies.WeightedScore(
                    Score, item.Title, item.Detail, item.Group, query);
                ranked.Add((item, score, i));
            }

            // Keep sections contiguous but order them by their best-ranked
            // match: an exact title hit must stay selectable above rows that
            // only match through a group name. Items within a section keep
            // their usage/score order.
            List<CommandItem> rankedItems = ranked
                .OrderByDescending(e => _policies.InvocationCount(e.Item.Group, e.Item.Title))
                .ThenByDescending(e => e.Score)
                .ThenBy(e => e.Index)
                .Select(e => e.Item)
                .ToList();
            var filteredBuckets = new Dictionary<string, List<CommandItem>>(StringComparer.Ordinal);
            var filteredGroups = new List<string>();
            foreach (CommandItem item in rankedItems)
            {
                if (!filteredBuckets.TryGetValue(item.Group, out var bucket))
                {
                    bucket = new List<CommandItem>();
                    filteredBuckets.Add(item.Group, bucket);
                    filteredGroups.Add(item.Group);
                }

                bucket.Add(item);
            }

            _results = new List<CommandItem>(rankedItems.Count);
            foreach (string group in filteredGroups)
            {
                _results.AddRange(filteredBuckets[group]);
            }
        }
        else
        {
            // #2682 Z02/Z03: usage leads within a group, the weighted score breaks
            // ties, and the original position keeps equal rows stable. Grouping
            // stays contiguous so the header pass below needs no second pass.
            var buckets = new Dictionary<string, List<(CommandItem Item, double Score, int Index)>>(StringComparer.Ordinal);
            var groupOrder = new List<string>(matches.Count);
            for (int i = 0; i < matches.Count; i++)
            {
                CommandItem item = matches[i];
                string group = item.Group;
                if (!buckets.TryGetValue(group, out var bucket))
                {
                    bucket = new List<(CommandItem, double, int)>();
                    buckets.Add(group, bucket);
                    groupOrder.Add(group);
                }

                bucket.Add((item, 0d, i));
            }

            _results = new List<CommandItem>(matches.Count);
            foreach (string group in groupOrder)
            {
                foreach (var entry in buckets[group]
                    .OrderByDescending(e => _policies.InvocationCount(e.Item.Group, e.Item.Title))
                    .ThenByDescending(e => e.Score)
                    .ThenBy(e => e.Index))
                {
                    _results.Add(entry.Item);
                }
            }
        }

        if (_launcherMode && _frames.Count <= 1 && query.Length == 0 && _recent.Count > 0)
        {
            var withRecent = new List<CommandItem>(_results.Count + _recent.Count);
            var recentIds = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < _recent.Count; i++)
            {
                CommandItem item = _recent[i];
                recentIds.Add(item.Id);
                withRecent.Add(item with { Group = "Recent" });
            }

            for (int i = 0; i < _results.Count; i++)
            {
                if (!recentIds.Contains(_results[i].Id))
                {
                    withRecent.Add(_results[i]);
                }
            }

            _results = withRecent;
        }

        _flatView = new List<(bool, string, string, string)>(_results.Count + 8);
        _selectableIndices = new List<int>(_results.Count);

        string? lastGroup = null;
        foreach (var item in _results)
        {
            string? group = string.IsNullOrEmpty(item.Group) ? null : item.Group;
            if (group is not null && group != lastGroup)
            {
                _flatView.Add((true, group, string.Empty, string.Empty));
            }

            lastGroup = group;
            _selectableIndices.Add(_flatView.Count);
            _flatView.Add((false, item.Title, item.Detail, item.Shortcut));
        }

        _selected = 0;
        _viewport.SetTotal(_flatView.Count);
        _viewport.SetOffset(0);
        _navState.SetContent(_selectableIndices.Count);
        EnsureVisible();
    }

    private void EnsureVisible()
    {
        if (_selectableIndices.Count == 0 || _viewport.ViewportH <= 0)
        {
            return;
        }

        long targetVisual = _selectableIndices[Math.Min(_selected, _selectableIndices.Count - 1)];
        if (targetVisual < _viewport.Offset)
        {
            _viewport.SetOffset(targetVisual);
        }
        else if (targetVisual >= _viewport.Offset + _viewport.ViewportH)
        {
            _viewport.SetOffset(targetVisual - _viewport.ViewportH + 1);
        }
    }
}
