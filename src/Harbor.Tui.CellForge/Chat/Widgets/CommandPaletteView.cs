using System.Text;
using Harbor.Tui.CellForge.Generic.Widgets;
using Harbor.Tui.CellForge.Input;
using Harbor.Tui.CellForge.Rendering;
// The global KeyEvent/KeyCode/KeyModifiers aliases point at the legacy Rendering
// input vocabulary, while KeyContext/KeyGesture live in the engine vocabulary.
// Name the engine namespace so the two never get mixed up at a call site (#3628).
using EngineInput = Harbor.Tui.CellForge.Input;
using KeyContext = Harbor.Tui.CellForge.Input.KeyContext;
using KeyGesture = Harbor.Tui.CellForge.Input.KeyGesture;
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

/// <summary>
/// Command palette overlay (ctrl+p pattern): fuzzy-filtered command list
/// with keyboard navigation and suggested defaults. The view is UI-only —
/// hosts subscribe via <see cref="OnCommit" /> and keep command semantics
/// out of the widget. Paint draws a bordered box; the host decides overlay
/// placement by passing a <see cref="Rect" />.
/// </summary>
/// <remarks>
///     Items sharing a non-empty <see cref="CommandItem.Group" /> are
///     rendered under a non-selectable section header in the empty-query
///     overview and in filtered results; the category is never repeated in a
///     row's detail. Group headers do not participate in keyboard selection —
///     <see cref="SelectedIndex" /> and <see cref="Move" /> skip them. List
///     scrolling is owned by
///     <see cref="ScrollableViewport" /> with a <see cref="Scrollbar" />
///     overlay painted over the list rows' border column.
///
///     Selection + scroll live outside the widget (#1158, ratatui
///     <c>StatefulWidget</c> analog, same recipe as <c>FilePickerView</c>
///     #1391): <see cref="State"/> survives frames and owns the selectable
///     axis, while this type owns content (frames, query, filter) and
///     geometry. <see cref="Paint(ScreenBuffer, Rect, GenericNavState)"/>
///     renders with any count-compatible state, so two palettes can share
///     one. The legacy selection API + <see cref="Paint(ScreenBuffer,
///     Rect)"/> path is unchanged.
/// </remarks>
public sealed class CommandPaletteView : IStatefulGenericWidget<GenericNavState>
{
    private const int PageRows = 5;
    private const int MinimumWidth = 24;
    private const int ShortcutGap = 2;
    private const int MinimumContentBeforeShortcut = 8;
    private const int MaxTitleColumn = 28;
    private const int CompactMinHeight = 6;
    private const int CompactMaxHeight = 9;
    private const int CompactMarkerWidth = 2;

    // #3628: the palette is a MODAL key context. Gestures resolve to opaque
    // action ids owned here, never to ChatKeyMap's global vocabulary. PageUp
    // and PageDown share one action; direction comes from the key. Arbitrary
    // runes are the one gesture a KeyGesture cannot express (it matches one
    // exact rune), so they resolve to TypeAction by fallback in HandleKey.
    private const string PageAction = "page";
    private const string TypeAction = "type";

    private static readonly EngineInput.KeyContext PaletteContext = CreatePaletteContext();

    private static EngineInput.KeyContext CreatePaletteContext()
    {
        var context = new EngineInput.KeyContext("palette");
        context.Bind(EngineInput.KeyGesture.ForKey(EngineInput.KeyCode.Escape), "back");
        context.Bind(EngineInput.KeyGesture.ForKey(EngineInput.KeyCode.Enter), "commit");
        context.Bind(EngineInput.KeyGesture.ForKey(EngineInput.KeyCode.Up), "move-up");
        context.Bind(EngineInput.KeyGesture.ForKey(EngineInput.KeyCode.Down), "move-down");
        context.Bind(EngineInput.KeyGesture.ForKey(EngineInput.KeyCode.PageUp), PageAction);
        context.Bind(EngineInput.KeyGesture.ForKey(EngineInput.KeyCode.PageDown), PageAction);
        context.Bind(EngineInput.KeyGesture.ForKey(EngineInput.KeyCode.Backspace), "backspace");
        return context;
    }

    // The widget's public key type is the legacy Rendering KeyEvent; KeyContext
    // matches the engine's verbatim-identical port. Map by ordinal so the two
    // vocabularies stay decoupled (no cast between unrelated types at call sites).
    private static EngineInput.KeyEvent ToEngineKey(in KeyEvent key) => new(
        (EngineInput.KeyCode)(int)key.Key,
        key.Character,
        (EngineInput.KeyModifiers)(int)key.Modifiers,
        (EngineInput.KeyEventType)(int)key.EventType,
        key.IsKittyEncoded,
        key.Codepoint);

    // Local translation of the opaque action ids to a closed set. The gate on
    // string-dispatched switch STATEMENTS (#1575) keeps those ladders out of
    // src/; an enum dispatch keeps this one out while the KeyContext stays the
    // single owner of the gesture -> action vocabulary.
    private enum PaletteAction : byte
    {
        None,
        Back,
        Commit,
        MoveUp,
        MoveDown,
        Page,
        Backspace,
        Type,
    }

    private static PaletteAction ResolveAction(string? action) => action switch
    {
        "back" => PaletteAction.Back,
        "commit" => PaletteAction.Commit,
        "move-up" => PaletteAction.MoveUp,
        "move-down" => PaletteAction.MoveDown,
        PageAction => PaletteAction.Page,
        "backspace" => PaletteAction.Backspace,
        TypeAction => PaletteAction.Type,
        _ => PaletteAction.None,
    };

    private readonly Stack<PaletteFrame> _frames = new();

    // #3629: the same BCL-only policies the desktop palette uses. They live
    // across Show/Hide so usage ranking and query history survive reopening.
    private readonly global::Harbor.Ui.Framework.ViewModels.CommandPalettePolicies _policies = new();

    private IReadOnlyList<CommandItem> _commands = [];
    private List<CommandItem> _results = [];
    private List<(bool IsHeader, string Text, string Detail, string Shortcut)> _flatView = new();
    private List<int> _selectableIndices = new();
    private readonly List<CommandItem> _recent = new();
    private bool _launcherMode;
    private string _query = string.Empty;
    private int _selected;

    /// <summary>
    /// List scroll state ([PRIM3c], part of #288): content rows are the flat
    /// view (headers + items), the viewport height is the last Paint's list
    /// height. Replaces the hand-rolled offset/rows pair.
    /// </summary>
    private readonly ScrollableViewport _viewport = new();
    private readonly GenericNavState _navState = new();

    /// <summary>
    /// External navigation state (selection + scroll over the selectable
    /// subset), count-synced with the selectable count on every <see
    /// cref="Refilter"/>/<see cref="Hide"/>. Mutating it directly (e.g. <see
    /// cref="GenericNavState.SelectNext"/>) drives the <see
    /// cref="Paint(ScreenBuffer, Rect, GenericNavState)"/> overload.
    /// </summary>
    public GenericNavState State => _navState;

    /// <summary>Invoked with the chosen item on Enter; the palette hides itself first.</summary>
    public Action<CommandItem>? OnCommit { get; set; }

    public bool Visible { get; private set; }

    /// <summary>Whether the footer keyboard hints are painted.</summary>
    public bool ShowHints { get; set; } = true;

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

    public string Query => _query;

    /// <summary>Current breadcrumb from the active frame (empty for root).</summary>
    public string CurrentBreadcrumb => _frames.Count > 0 ? _frames.Peek().Breadcrumb : string.Empty;

    /// <summary>Last submitted input value (consumed by the host after an input frame submit).</summary>
    public string LastInputValue { get; set; } = string.Empty;

    // Async continuations: the frame carries its own handler, so hosts need
    // no parallel stacks. Esc/Hide drops the pending continuation with the frame.
    private (CommandItem Item, Func<CommandItem, CancellationToken, Task> Handler)? _pendingCommit;
    private (string Value, Func<string, CancellationToken, Task> Handler)? _pendingInput;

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

    /// <summary>Raised after a drill-down frame is popped (Escape / Backspace on empty).</summary>
    public event EventHandler? FramePopped;

    /// <summary>Current filtered+ranked result set (all suggestions when the query is empty).</summary>
    public IReadOnlyList<CommandItem> Results => _results;

    /// <summary>
    /// Content-fitted outer width in cells, borders included. Covers the query
    /// row, every group header and item row (detail plus the reserved shortcut
    /// column), the empty-result note and the hint footer so hosts can size the
    /// modal from its content instead of a fixed 56-column box.
    /// </summary>
    public int PreferredWidth
    {
        get
        {
            int titleColumn = TitleColumnWidth();
            int rowWidth = 0;
            int shortcutWidth = 0;
            int markerWidth = IsCompact ? CompactMarkerWidth : 0;
            foreach (var row in _flatView)
            {
                if (row.IsHeader)
                {
                    rowWidth = Math.Max(rowWidth, UnicodeWidth.Width(row.Text));
                    continue;
                }

                int lineWidth = IsCompact
                    ? UnicodeWidth.Width(row.Text)
                    : titleColumn;
                if (!string.IsNullOrEmpty(row.Detail))
                {
                    lineWidth += 2 + UnicodeWidth.Width(row.Detail);
                }

                int shortcut = IsCompact || string.IsNullOrEmpty(row.Shortcut)
                    ? 0
                    : UnicodeWidth.Width(row.Shortcut);
                shortcutWidth = Math.Max(shortcutWidth, shortcut);
                rowWidth = Math.Max(rowWidth, markerWidth + lineWidth);
            }

            string queryText = BuildQueryText(out _);
            int queryWidth = UnicodeWidth.Width(queryText);
            int footerWidth = _flatView.Count == 0
                ? UnicodeWidth.Width("(no matches)")
                : UnicodeWidth.Width(BuildHints());
            int withShortcut = shortcutWidth > 0
                ? rowWidth + ShortcutGap + shortcutWidth
                : rowWidth;
            int contentWidth = Math.Max(withShortcut, Math.Max(queryWidth, footerWidth));
            return Math.Max(MinimumWidth, contentWidth + 2);
        }
    }

    /// <summary>
    /// Compact outer height that shows every row without scrolling. The
    /// anchored picker bounds this to 6-9 total rows so it never becomes a
    /// centered modal; the modal presentation keeps the full list height.
    /// </summary>
    public int PreferredHeight => IsCompact
        ? Math.Clamp(_flatView.Count + 4, CompactMinHeight, CompactMaxHeight)
        : _flatView.Count + 5;

    /// <summary>
    /// Returns the content-fitted width capped by the host's available columns.
    /// Never exceeds <paramref name="availableWidth" /> when it is positive.
    /// </summary>
    public int FitWidth(int availableWidth)
    {
        if (availableWidth <= 0)
        {
            return 0;
        }

        return Math.Min(PreferredWidth, availableWidth);
    }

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

    /// <summary>Map an alias such as "quit" to the query text of its canonical row (#2682 Z03).</summary>
    public void AddAlias(string alias, string canonicalQuery) => _policies.Aliases[alias] = canonicalQuery;

    /// <summary>Remove an alias. Returns false when it was not present.</summary>
    public bool RemoveAlias(string alias) => _policies.Aliases.Remove(alias);

    /// <summary>Clear all aliases, e.g. when a host swaps in a different command catalog.</summary>
    public void ClearAliases() => _policies.Aliases.Clear();

    /// <summary>Index into the selectable subset of <see cref="_flatView" />.</summary>
    public int SelectedIndex => _selected;

    /// <summary>Scroll viewport over the flat (headers + items) row space.</summary>
    public ScrollableViewport Viewport => _viewport;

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

    /// <summary>
    /// Handles a key while visible. Returns true when consumed — hosts must
    /// stop routing the event (notably Enter/Escape) to other handlers.
    /// </summary>
    public bool HandleKey(in KeyEvent key)
    {
        if (!Visible || key.EventType == KeyEventType.Release)
        {
            return false;
        }

        string? action = PaletteContext.TryMatch(ToEngineKey(key), out EngineInput.ContextBinding hit)
            ? hit.ActionId
            : key.Key == KeyCode.Char && key.Modifiers.AcceptsTypedChar() ? TypeAction : null;

        switch (ResolveAction(action))
        {
            case PaletteAction.Back:
                PopFrame();
                return true;

            case PaletteAction.Commit:
                Commit();
                return true;

            case PaletteAction.MoveUp when _selectableIndices.Count > 0 || _query.Length > 0:
                if (!IsCompact && TryNavigateHistory(up: true))
                {
                    return true;
                }

                if (_selectableIndices.Count > 0)
                {
                    Move(-1);
                }

                return true;

            case PaletteAction.MoveDown when _selectableIndices.Count > 0 || _query.Length > 0:
                if (!IsCompact && TryNavigateHistory(up: false))
                {
                    return true;
                }

                if (_selectableIndices.Count > 0)
                {
                    Move(1);
                }

                return true;

            case PaletteAction.Page when _selectableIndices.Count > 0:
                Move(key.Key == KeyCode.PageUp ? -PageRows : PageRows);
                return true;

            case PaletteAction.Backspace:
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

                return true;

            case PaletteAction.Type:
                _policies.ResetHistoryNavigation();
                _query += key.Character.ToString();
                Refilter();
                return true;

            case PaletteAction.None:
            default:
                return false; // not a palette key — let the host keep routing
        }
    }

    /// <summary>Enter: stage async continuations on the frame, never on a host-side stack.</summary>
    private void Commit()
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

    private int TitleColumnWidth()
    {
        int max = 0;
        foreach (var row in _flatView)
        {
            if (!row.IsHeader)
            {
                max = Math.Max(max, UnicodeWidth.Width(row.Text));
            }
        }

        return Math.Min(max, MaxTitleColumn);
    }

    private static List<CommandItem> GroupInCatalogOrder(
        IReadOnlyList<CommandItem> items,
        IReadOnlyDictionary<string, int> groupRank)
    {
        var buckets = new Dictionary<string, List<CommandItem>>(StringComparer.Ordinal);
        var groups = new List<string>();
        foreach (CommandItem item in items)
        {
            if (!buckets.TryGetValue(item.Group, out var bucket))
            {
                bucket = new List<CommandItem>();
                buckets.Add(item.Group, bucket);
                groups.Add(item.Group);
            }

            bucket.Add(item);
        }

        groups.Sort((a, b) =>
        {
            int rankA = groupRank.TryGetValue(a, out int va) ? va : int.MaxValue;
            int rankB = groupRank.TryGetValue(b, out int vb) ? vb : int.MaxValue;
            int rank = rankA.CompareTo(rankB);
            return rank != 0 ? rank : string.CompareOrdinal(a, b);
        });

        var ordered = new List<CommandItem>(items.Count);
        foreach (string group in groups)
        {
            ordered.AddRange(buckets[group]);
        }

        return ordered;
    }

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

            var groupRank = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (CommandItem command in _commands)
            {
                if (!groupRank.ContainsKey(command.Group))
                {
                    groupRank.Add(command.Group, groupRank.Count);
                }
            }

            List<CommandItem> ordered = ranked
                .OrderByDescending(e => _policies.InvocationCount(e.Item.Group, e.Item.Title))
                .ThenByDescending(e => e.Score)
                .ThenBy(e => e.Index)
                .Select(e => e.Item)
                .ToList();

            _results = GroupInCatalogOrder(ordered, groupRank);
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

    /// <summary>
    /// Paints the palette inside <paramref name="rect" /> (host-computed,
    /// typically a centered box for the modal surface or an anchored box for
    /// a compact frame): border, query prompt, the rows that fit,
    /// a scrollbar overlay when the list overflows, and a hint footer.
    /// Syncs <see cref="Viewport" /> to the list geometry first, so the
    /// selection is always in view.
    /// </summary>
    /// <remarks>Legacy path: highlights the widget-local selection, scrolled by the widget-local viewport.</remarks>
    public void Paint(ScreenBuffer buffer, Rect rect) => PaintCore(buffer, rect, null);

    /// <summary>
    /// Paints with an external navigation state (#1158): when <paramref
    /// name="navState"/> is count-compatible (<c>Count == selectable count</c>)
    /// the highlight and scroll come from it, so one state object can drive
    /// two palettes; otherwise falls back to the widget-local selection. The
    /// frame/query/filter axis stays widget-local. Group headers never take
    /// the selection — the state counts selectable entries only.
    /// </summary>
    public void Paint(ScreenBuffer buffer, Rect rect, GenericNavState navState)
    {
        Harbor.Abstractions.Extensions.Ensure.NotNull(navState);
        PaintCore(buffer, rect, navState);
    }

    private string BuildQueryText(out CellStyle queryStyle)
    {
        queryStyle = new CellStyle(ChatPalette.Accent, attrs: StyleAttr.Bold);
        if (_frames.Count > 0 && _frames.Peek().IsInput)
        {
            var frame = _frames.Peek();
            if (_query.Length > 0)
            {
                return "> " + _query;
            }

            if (!string.IsNullOrEmpty(frame.InputPlaceholder))
            {
                queryStyle = ChatPalette.Dim;
                return "> " + frame.InputPlaceholder;
            }

            return "> ";
        }

        if (IsCompact && CurrentBreadcrumb == "slash")
        {
            return "> /" + _query;
        }

        if (!string.IsNullOrEmpty(CurrentBreadcrumb))
        {
            return "> [" + CurrentBreadcrumb + "] " + _query;
        }

        return "> " + _query;
    }

    private string BuildHints()
    {
        if (!ShowHints)
        {
            return string.Empty;
        }

        if (_frames.Count > 0 && _frames.Peek().IsInput)
        {
            return "enter submit · esc back";
        }

        if (IsCompact)
        {
            return _frames.Count > 1
                ? "↑↓ move · Enter run · Esc back"
                : "↑↓ move · Enter run · Esc close";
        }

        return _frames.Count > 1
            ? "↑↓ move · enter run · esc back · ⌫ back"
            : "↑↓ move · enter run · esc close";
    }

    private void PaintCore(ScreenBuffer buffer, Rect rect, GenericNavState? navState)
    {
        if (!Visible || rect.Width < 8 || rect.Height < 4 || rect.X >= buffer.Cols || rect.Y >= buffer.Rows)
        {
            return;
        }

        PanelChrome.PaintBorderBox(buffer, rect);
        int innerW = rect.Width - 2;

        string queryText = BuildQueryText(out CellStyle queryStyle);
        buffer.SetText(rect.X + 1, rect.Y + 1, PanelChrome.FitOverlayText(queryText, innerW), queryStyle);

        int listTop = rect.Y + 2;
        int availableRows = rect.Height - 3 - 1; // query row + hint footer
        int selIdx;
        int pickedVis;
        int firstVis;
        bool useExternal;
        if (navState is not null && _selectableIndices.Count > 0 && navState.Count == _selectableIndices.Count)
        {
            navState.Sync(Math.Max(1, availableRows));
            selIdx = navState.Selected;
            pickedVis = selIdx >= 0 && selIdx < _selectableIndices.Count
                ? _selectableIndices[selIdx]
                : -1;
            firstVis = _selectableIndices[Math.Clamp(navState.Offset, 0, _selectableIndices.Count - 1)];
            if (firstVis > 0 && _flatView[firstVis - 1].IsHeader)
            {
                firstVis--;
            }

            useExternal = true;
        }
        else
        {
            _viewport.Configure(_flatView.Count, Math.Max(1, availableRows));
            EnsureVisible();
            selIdx = _selectableIndices.Count > 0 ? Math.Min(_selected, _selectableIndices.Count - 1) : -1;
            pickedVis = selIdx >= 0 ? _selectableIndices[selIdx] : -1;
            firstVis = (int)_viewport.Offset;
            useExternal = false;
        }

        bool compact = IsCompact;
        int maxShortcutCells = 0;
        if (!compact)
        {
            foreach (var row in _flatView)
            {
                if (!row.IsHeader && !string.IsNullOrEmpty(row.Shortcut))
                {
                    maxShortcutCells = Math.Max(maxShortcutCells, UnicodeWidth.Width(row.Shortcut));
                }
            }
        }

        int shortcutColumn = maxShortcutCells > 0 && innerW >= maxShortcutCells + ShortcutGap + MinimumContentBeforeShortcut
            ? maxShortcutCells + ShortcutGap
            : 0;
        int markerColumn = compact ? CompactMarkerWidth : 0;
        int contentW = Math.Max(0, innerW - shortcutColumn - markerColumn);
        int contentX = rect.X + 1 + markerColumn;
        int titleColumn = compact ? 0 : Math.Min(TitleColumnWidth(), contentW);
        int detailWidth = contentW - titleColumn - 2;

        var selectedStyle = PanelChrome.FocusRingStyle;
        var titleStyle = ChatPalette.ToolArgs;
        var detailStyle = ChatPalette.Dim;
        var headerStyle = new CellStyle(ChatPalette.Muted, attrs: StyleAttr.Bold);
        // Item priority (ordinary title → picked) lives in StylePriority.
        var itemCatalog = new StyleCatalog(titleStyle, Selected: selectedStyle);
        int painted = 0;
        for (int i = firstVis; i < _flatView.Count && painted < availableRows; i++)
        {
            var (isHeader, text, detail, shortcut) = _flatView[i];
            int y = listTop + painted;
            if (isHeader)
            {
                int headerW = compact ? innerW : contentW;
                buffer.SetText(rect.X + 1, y, PanelChrome.FitOverlayText(text, headerW), headerStyle);
            }
            else
            {
                bool isPicked = i == pickedVis;
                if (compact && isPicked)
                {
                    buffer.SetText(rect.X + 1, y, "› ", selectedStyle);
                }

                string titleText = compact
                    ? PanelChrome.FitOverlayText(text, contentW)
                    : PanelChrome.FitOverlayText(text, titleColumn);
                bool titleCut = !string.Equals(titleText, text, StringComparison.Ordinal);
                buffer.SetText(contentX, y, titleText,
                    StylePriority.Resolve(itemCatalog, isPicked ? VisualState.Selected : VisualState.None, disabled: false));

                // Second plan: the item detail (short id, status, …) dimmed
                // after the title. Compact pickers keep the inline gap; modal
                // palettes align details in their own column. Both clip to the
                // content column so they never paint over the shortcut column.
                if (!string.IsNullOrEmpty(detail) && !titleCut)
                {
                    if (compact)
                    {
                        int titleCells = UnicodeWidth.Width(titleText);
                        if (contentW > titleCells)
                        {
                            string suffix = PanelChrome.FitOverlayText("  " + detail, contentW - titleCells);
                            buffer.SetText(contentX + titleCells, y, suffix, detailStyle);
                        }
                    }
                    else if (detailWidth > 0)
                    {
                        string suffix = PanelChrome.FitOverlayText(detail, detailWidth);
                        buffer.SetText(contentX + titleColumn + 2, y, suffix, detailStyle);
                    }
                }

                if (!compact && !string.IsNullOrEmpty(shortcut) && shortcutColumn > 0)
                {
                    int shortcutCells = UnicodeWidth.Width(shortcut);
                    if (shortcutCells > 0 && shortcutCells <= maxShortcutCells)
                    {
                        int shortcutX = (rect.X + 1 + innerW) - shortcutCells;
                        buffer.SetText(shortcutX, y, PanelChrome.FitOverlayText(shortcut, shortcutCells),
                            detailStyle);
                    }
                }
            }

            painted++;
        }

        if (availableRows > 0)
        {
            // Scrollbar overlay on the border column of the list rows only —
            // hidden (buffer untouched) when the content fits, so small
            // palettes paint byte-identical to before. The stateful path
            // reports the same visual triple without touching Viewport, so a
            // stateful paint leaves the legacy scroll alone.
            if (useExternal)
            {
                _ = Scrollbar.TryPaint(
                    buffer, new Rect(rect.Right - 1, listTop, 1, availableRows),
                    _flatView.Count, firstVis, availableRows);
            }
            else
            {
                _ = Scrollbar.TryPaint(buffer, new Rect(rect.Right - 1, listTop, 1, availableRows), _viewport);
            }
        }

        int selectableCount = _selectableIndices.Count;
        if (_flatView.Count == 0 && availableRows > 0)
        {
            // Empty filter result: say so instead of a dead blank box.
            const string empty = "(no matches)";
            buffer.SetText(rect.X + 1, listTop, PanelChrome.FitOverlayText(empty, innerW), ChatPalette.Dim);
        }
        else if (selectableCount > availableRows)
        {
            var more = $"… +{selectableCount - availableRows}";
            buffer.SetText(rect.X + 1, rect.Bottom - 2, PanelChrome.FitOverlayText(more, innerW), detailStyle);
        }

        string hints = BuildHints();
        int hintCells = UnicodeWidth.Width(hints);
        if (hintCells > 0 && innerW >= hintCells)
        {
            int hintX = (rect.X + 1 + innerW) - hintCells;
            buffer.SetText(hintX, rect.Bottom - 2, hints, ChatPalette.Dim);
        }
    }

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
}
