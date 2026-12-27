using System.Collections.Immutable;
using Harbor.Ui.Framework.ViewModels;

namespace Harbor.Ui.App.Palette;

/// <summary>
///     Pure reducer for <see cref="CommandPaletteUiState" />. Every transition is
///     a function of the previous snapshot and a <see cref="CommandPaletteMsg" />;
///     host wiring and I/O live in <see cref="CommandPaletteController" />.
/// </summary>
public static class CommandPaletteReducer
{
    /// <summary>Fold one palette message into the palette state.</summary>
    public static CommandPaletteUiState Reduce(CommandPaletteUiState state, CommandPaletteMsg msg)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(msg);

        return msg switch
        {
            CommandPaletteMsg.Show show => Show(state, show.Commands),
            CommandPaletteMsg.ShowLauncher launcher => ShowLauncher(state, launcher.Actions),
            CommandPaletteMsg.PushFrame push => PushFrame(state, push.Frame),
            CommandPaletteMsg.Hide => Hide(state),
            CommandPaletteMsg.Back => PopFrame(state),
            CommandPaletteMsg.PopFrame => PopFrame(state),
            CommandPaletteMsg.Backspace => Backspace(state),
            CommandPaletteMsg.AppendTyped typed => AppendTyped(state, typed.Text),
            CommandPaletteMsg.MoveSelection move => MoveSelection(state, move.Up),
            CommandPaletteMsg.MovePage page => MovePage(state, page.Up),
            CommandPaletteMsg.Commit => Commit(state),
            CommandPaletteMsg.NoteCommit note => NoteSelection(
                state,
                note.Request.Item,
                note.Request.Query,
                note.Request.OriginalItem ?? note.Request.Item,
                note.Request.IsLauncher),
            CommandPaletteMsg.RefreshItems refresh => RefreshItems(state, refresh.Items),
            CommandPaletteMsg.AddAlias alias => AddAlias(state, alias.Alias, alias.CanonicalQuery),
            CommandPaletteMsg.RemoveAlias alias => RemoveAlias(state, alias.Alias),
            CommandPaletteMsg.ClearAliases => ClearAliases(state),
            CommandPaletteMsg.ReplaceAliases aliases => state with
            {
                Aliases = aliases.Aliases.WithComparers(StringComparer.OrdinalIgnoreCase),
            },
            CommandPaletteMsg.SyncViewport viewport => SyncViewport(state, viewport.VisibleRows),
            CommandPaletteMsg.ClearPendingCommit => state with { PendingCommit = null },
            CommandPaletteMsg.ClearPendingInput => state with { PendingInput = null },
            _ => state,
        };
    }

    private static CommandPaletteUiState Show(CommandPaletteUiState state, ImmutableArray<CommandItem> commands)
    {
        var frame = new CommandPaletteFrame(
            "Commands",
            string.Empty,
            commands,
            IsInput: false,
            InputPlaceholder: string.Empty,
            PreserveOrder: false,
            Compact: false,
            ActionId: string.Empty,
            InputActionId: string.Empty);
        var next = state with { IsLauncher = false, Frames = [] };
        return PushFrame(next, frame);
    }

    private static CommandPaletteUiState ShowLauncher(CommandPaletteUiState state, ImmutableArray<CommandItem> actions)
    {
        var frame = new CommandPaletteFrame(
            "Actions",
            string.Empty,
            actions,
            IsInput: false,
            InputPlaceholder: string.Empty,
            PreserveOrder: false,
            Compact: false,
            ActionId: string.Empty,
            InputActionId: string.Empty);
        var next = state with { IsLauncher = true, Frames = [] };
        return PushFrame(next, frame);
    }

    private static CommandPaletteUiState PushFrame(CommandPaletteUiState state, CommandPaletteFrame frame)
    {
        var next = state with
        {
            Frames = [.. state.Frames, frame],
            PendingCommit = null,
            PendingInput = null,
            Query = string.Empty,
            SelectedIndex = 0,
            LastInputValue = string.Empty,
            Visible = true,
        };
        next = ResetHistoryNavigation(next);
        return Refilter(next);
    }

    private static CommandPaletteUiState PopFrame(CommandPaletteUiState state)
    {
        if (state.Frames.Length <= 1)
        {
            return Hide(state);
        }

        var next = state with
        {
            Frames = state.Frames.RemoveAt(state.Frames.Length - 1),
            PendingCommit = null,
            PendingInput = null,
            Query = string.Empty,
            SelectedIndex = 0,
        };
        next = ResetHistoryNavigation(next);
        return Refilter(next);
    }

    private static CommandPaletteUiState Hide(CommandPaletteUiState state)
    {
        var next = state with
        {
            Frames = [],
            Visible = false,
            Results = [],
            Rows = [],
            SelectableIndices = [],
            Query = string.Empty,
            SelectedIndex = 0,
            ScrollOffset = 0,
            PendingCommit = null,
            PendingInput = null,
        };
        return ResetHistoryNavigation(next);
    }

    private static CommandPaletteUiState Backspace(CommandPaletteUiState state)
    {
        if (state.Query.Length > 0)
        {
            var next = ResetHistoryNavigation(state with { Query = state.Query[..^1] });
            return Refilter(next);
        }

        if (state.Frames.Length > 1)
        {
            return PopFrame(state);
        }

        return state;
    }

    private static CommandPaletteUiState AppendTyped(CommandPaletteUiState state, string text)
    {
        var next = ResetHistoryNavigation(state with { Query = state.Query + text });
        return Refilter(next);
    }

    private static CommandPaletteUiState MoveSelection(CommandPaletteUiState state, bool up)
    {
        if (state.SelectableIndices.Length == 0 && state.Query.Length == 0)
        {
            return state;
        }

        if (!state.IsCompact && TryNavigateHistory(state, up, out CommandPaletteUiState navigated))
        {
            return navigated;
        }

        if (state.SelectableIndices.Length > 0)
        {
            return Move(state, up ? -1 : 1);
        }

        return state;
    }

    private static CommandPaletteUiState MovePage(CommandPaletteUiState state, bool up)
    {
        if (state.SelectableIndices.Length == 0)
        {
            return state;
        }

        return Move(state, up ? -5 : 5);
    }

    private static CommandPaletteUiState Move(CommandPaletteUiState state, int delta)
    {
        int selected = Math.Clamp(state.SelectedIndex + delta, 0, state.SelectableIndices.Length - 1);
        return EnsureVisible(state with { SelectedIndex = selected });
    }

    private static bool TryNavigateHistory(CommandPaletteUiState state, bool up, out CommandPaletteUiState next)
    {
        if (up)
        {
            if (state.HistoryCursor < 0)
            {
                string scope = state.Query.Trim();
                if (scope.Length == 0)
                {
                    next = state;
                    return false;
                }

                var matches = ImmutableArray.CreateBuilder<string>();
                for (int i = state.RecentQueries.Length - 1; i >= 0; i--)
                {
                    string entry = state.RecentQueries[i];
                    if (entry.StartsWith(scope, StringComparison.OrdinalIgnoreCase))
                    {
                        matches.Add(entry);
                    }
                }

                if (matches.Count == 0)
                {
                    next = state;
                    return false;
                }

                state = state with
                {
                    HistoryTypedQuery = state.Query,
                    HistoryMatches = matches.ToImmutable(),
                };
            }

            int cursor = state.HistoryCursor < 0
                ? 0
                : state.HistoryCursor < state.HistoryMatches.Length - 1
                    ? state.HistoryCursor + 1
                    : state.HistoryCursor;
            string value = state.HistoryMatches[cursor];
            next = Refilter(state with { HistoryCursor = cursor, Query = value });
            return true;
        }

        if (state.HistoryCursor < 0 || state.HistoryMatches.Length == 0)
        {
            next = state;
            return false;
        }

        if (state.HistoryCursor > 0)
        {
            int cursor = state.HistoryCursor - 1;
            string value = state.HistoryMatches[cursor];
            next = Refilter(state with { HistoryCursor = cursor, Query = value });
            return true;
        }

        string typed = state.HistoryTypedQuery;
        next = ResetHistoryNavigation(state with { Query = typed });
        next = Refilter(next);
        return true;
    }

    private static CommandPaletteUiState Commit(CommandPaletteUiState state)
    {
        if (state.Frames.Length == 0)
        {
            return state;
        }

        CommandPaletteFrame frame = state.Frames[^1];
        if (frame.IsInput)
        {
            string value = state.Query.Trim();
            if (frame.InputActionId.Length > 0)
            {
                return state with
                {
                    LastInputValue = value,
                    PendingInput = new CommandPaletteInputRequest(frame.InputActionId, value),
                };
            }

            return Hide(state with { LastInputValue = value });
        }

        if (state.SelectableIndices.Length == 0)
        {
            return state;
        }

        int resultIndex = Math.Min(state.SelectedIndex, state.SelectableIndices.Length - 1);
        CommandItem chosen = state.Results[resultIndex];
        CommandItem original = FindOriginal(state, chosen);
        if (frame.ActionId.Length > 0)
        {
            return state with
            {
                PendingCommit = new CommandPaletteCommitRequest(frame.ActionId, chosen)
                {
                    Query = state.Query,
                    OriginalItem = original,
                    IsLauncher = state.IsLauncher,
                },
            };
        }

        var noted = NoteSelection(state, chosen, state.Query, original, state.IsLauncher);
        return Hide(noted);
    }

    private static CommandItem FindOriginal(CommandPaletteUiState state, CommandItem item)
    {
        if (state.Frames.Length == 0)
        {
            return item;
        }

        ImmutableArray<CommandItem> commands = state.Frames[^1].Items;
        for (int i = 0; i < commands.Length; i++)
        {
            if (string.Equals(commands[i].Id, item.Id, StringComparison.Ordinal))
            {
                return commands[i];
            }
        }

        return item;
    }

    private static CommandPaletteUiState NoteSelection(
        CommandPaletteUiState state,
        CommandItem item,
        string query,
        CommandItem original,
        bool isLauncher)
    {
        state = NoteQuery(state, query);
        string rankKey = CommandPalettePolicies.RankKey(item.Group, item.Title);
        state = state with
        {
            InvocationCounts = state.InvocationCounts.TryGetValue(rankKey, out int count)
                ? state.InvocationCounts.SetItem(rankKey, count + 1)
                : state.InvocationCounts.SetItem(rankKey, 1),
        };

        if (isLauncher)
        {
            var recent = ImmutableArray.CreateBuilder<CommandItem>();
            recent.Add(original);
            for (int i = 0; i < state.RecentItems.Length && recent.Count < 5; i++)
            {
                if (!string.Equals(state.RecentItems[i].Id, original.Id, StringComparison.Ordinal))
                {
                    recent.Add(state.RecentItems[i]);
                }
            }

            state = state with { RecentItems = recent.ToImmutable() };
        }

        return state;
    }

    private static CommandPaletteUiState NoteQuery(CommandPaletteUiState state, string query)
    {
        string q = query.Trim();
        if (q.Length == 0)
        {
            return state;
        }

        if (state.RecentQueries.Length > 0
            && string.Equals(state.RecentQueries[^1], q, StringComparison.Ordinal))
        {
            return ResetHistoryNavigation(state);
        }

        var entries = ImmutableArray.CreateBuilder<string>(state.RecentQueries.Length + 1);
        for (int i = 0; i < state.RecentQueries.Length; i++)
        {
            if (!string.Equals(state.RecentQueries[i], q, StringComparison.Ordinal))
            {
                entries.Add(state.RecentQueries[i]);
            }
        }

        entries.Add(q);
        return ResetHistoryNavigation(state with { RecentQueries = entries.ToImmutable() });
    }

    private static CommandPaletteUiState RefreshItems(CommandPaletteUiState state, ImmutableArray<CommandItem> items)
    {
        if (state.Frames.Length == 0)
        {
            return Show(state, items);
        }

        string? selectedId = state.SelectedIndex >= 0 && state.SelectedIndex < state.Results.Length
            ? state.Results[state.SelectedIndex].Id
            : null;
        int topIndex = state.Frames.Length - 1;
        var next = state with
        {
            Frames = state.Frames.SetItem(topIndex, state.Frames[topIndex] with { Items = items }),
        };
        next = Refilter(next);
        if (selectedId is not null)
        {
            int index = -1;
            for (int i = 0; i < next.Results.Length; i++)
            {
                if (string.Equals(next.Results[i].Id, selectedId, StringComparison.Ordinal))
                {
                    index = i;
                    break;
                }
            }

            if (index >= 0)
            {
                next = EnsureVisible(next with { SelectedIndex = index });
            }
        }

        return next with { Visible = true };
    }

    private static CommandPaletteUiState AddAlias(CommandPaletteUiState state, string alias, string canonicalQuery)
    {
        if (string.IsNullOrWhiteSpace(alias))
        {
            return state;
        }

        return state with { Aliases = state.Aliases.SetItem(alias, canonicalQuery) };
    }

    private static CommandPaletteUiState RemoveAlias(CommandPaletteUiState state, string alias) =>
        state.Aliases.ContainsKey(alias) ? state with { Aliases = state.Aliases.Remove(alias) } : state;

    private static CommandPaletteUiState ClearAliases(CommandPaletteUiState state) =>
        state.Aliases.IsEmpty ? state : state with { Aliases = state.Aliases.Clear() };

    private static CommandPaletteUiState SyncViewport(CommandPaletteUiState state, int visibleRows)
    {
        int viewportHeight = Math.Max(1, visibleRows);
        int maxOffset = Math.Max(0, state.Rows.Length - viewportHeight);
        int offset = Math.Clamp(state.ScrollOffset, 0, maxOffset);
        var next = state with { ViewportHeight = viewportHeight, ScrollOffset = offset };
        return EnsureVisible(next);
    }

    private static CommandPaletteUiState EnsureVisible(CommandPaletteUiState state)
    {
        if (state.SelectableIndices.Length == 0 || state.ViewportHeight <= 0)
        {
            return state;
        }

        int targetVisual = state.SelectableIndices[Math.Min(state.SelectedIndex, state.SelectableIndices.Length - 1)];
        int offset = state.ScrollOffset;
        if (targetVisual < offset)
        {
            offset = targetVisual;
        }
        else if (targetVisual >= offset + state.ViewportHeight)
        {
            offset = targetVisual - state.ViewportHeight + 1;
        }

        int maxOffset = Math.Max(0, state.Rows.Length - state.ViewportHeight);
        offset = Math.Clamp(offset, 0, maxOffset);
        return offset == state.ScrollOffset ? state : state with { ScrollOffset = offset };
    }

    private static CommandPaletteUiState ResetHistoryNavigation(CommandPaletteUiState state) =>
        state.HistoryCursor < 0 && state.HistoryMatches.Length == 0 && state.HistoryTypedQuery.Length == 0
            ? state
            : state with { HistoryMatches = [], HistoryTypedQuery = string.Empty, HistoryCursor = -1 };

    private static CommandPaletteUiState Refilter(CommandPaletteUiState state)
    {
        if (state.Frames.Length == 0)
        {
            return state with { Results = [], Rows = [], SelectableIndices = [], SelectedIndex = 0, ScrollOffset = 0 };
        }

        CommandPaletteFrame top = state.Frames[^1];
        string query = state.ResolveQuery();

        List<CommandItem> matches;
        if (query.Length == 0)
        {
            matches = new List<CommandItem>(top.Items.Length);
            matches.AddRange(top.Items);
            if (!top.PreserveOrder)
            {
                matches.Sort(static (a, b) =>
                {
                    int gc = string.Compare(a.Group, b.Group, StringComparison.Ordinal);
                    return gc != 0 ? gc : string.Compare(a.Title, b.Title, StringComparison.Ordinal);
                });
            }
        }
        else
        {
            IReadOnlyList<CommandItem> filtered = CommandPaletteScorer.Filter(
                query,
                top.Items,
                static c => c.Title + " " + c.Detail + " " + c.Group);
            matches = new List<CommandItem>(filtered);
        }

        List<CommandItem> results;
        if (query.Length > 0)
        {
            var ranked = new List<(CommandItem Item, double Score, int Index)>(matches.Count);
            for (int i = 0; i < matches.Count; i++)
            {
                CommandItem item = matches[i];
                double score = CommandPalettePolicies.WeightedScore(
                    ScoreField,
                    item.Title,
                    item.Detail,
                    item.Group,
                    query);
                ranked.Add((item, score, i));
            }

            List<CommandItem> rankedItems = ranked
                .OrderByDescending(e => state.InvocationCount(e.Item.Group, e.Item.Title))
                .ThenByDescending(e => e.Score)
                .ThenBy(e => e.Index)
                .Select(e => e.Item)
                .ToList();
            var filteredBuckets = new Dictionary<string, List<CommandItem>>(StringComparer.Ordinal);
            var filteredGroups = new List<string>();
            foreach (CommandItem item in rankedItems)
            {
                if (!filteredBuckets.TryGetValue(item.Group, out List<CommandItem>? bucket))
                {
                    bucket = [];
                    filteredBuckets.Add(item.Group, bucket);
                    filteredGroups.Add(item.Group);
                }

                bucket.Add(item);
            }

            results = new List<CommandItem>(rankedItems.Count);
            foreach (string group in filteredGroups)
            {
                results.AddRange(filteredBuckets[group]);
            }
        }
        else
        {
            var buckets = new Dictionary<string, List<(CommandItem Item, double Score, int Index)>>(StringComparer.Ordinal);
            var groupOrder = new List<string>(matches.Count);
            for (int i = 0; i < matches.Count; i++)
            {
                CommandItem item = matches[i];
                if (!buckets.TryGetValue(item.Group, out List<(CommandItem, double, int)>? bucket))
                {
                    bucket = [];
                    buckets.Add(item.Group, bucket);
                    groupOrder.Add(item.Group);
                }

                bucket.Add((item, 0d, i));
            }

            results = new List<CommandItem>(matches.Count);
            foreach (string group in groupOrder)
            {
                foreach (var entry in buckets[group]
                    .OrderByDescending(e => state.InvocationCount(e.Item.Group, e.Item.Title))
                    .ThenByDescending(e => e.Score)
                    .ThenBy(e => e.Index))
                {
                    results.Add(entry.Item);
                }
            }
        }

        if (state.IsLauncher && state.Frames.Length <= 1 && query.Length == 0 && state.RecentItems.Length > 0)
        {
            var withRecent = new List<CommandItem>(results.Count + state.RecentItems.Length);
            var recentIds = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < state.RecentItems.Length; i++)
            {
                CommandItem item = state.RecentItems[i];
                recentIds.Add(item.Id);
                withRecent.Add(item with { Group = "Recent" });
            }

            for (int i = 0; i < results.Count; i++)
            {
                if (!recentIds.Contains(results[i].Id))
                {
                    withRecent.Add(results[i]);
                }
            }

            results = withRecent;
        }

        var flatView = new List<CommandPaletteRow>(results.Count + 8);
        var selectableIndices = new List<int>(results.Count);
        string? lastGroup = null;
        foreach (CommandItem item in results)
        {
            string? group = string.IsNullOrEmpty(item.Group) ? null : item.Group;
            if (group is not null && group != lastGroup)
            {
                flatView.Add(new CommandPaletteRow(true, group, string.Empty, string.Empty));
            }

            lastGroup = group;
            selectableIndices.Add(flatView.Count);
            flatView.Add(new CommandPaletteRow(false, item.Title, item.Detail, item.Shortcut));
        }

        var next = state with
        {
            Results = [.. results],
            Rows = [.. flatView],
            SelectableIndices = [.. selectableIndices],
            SelectedIndex = 0,
            ScrollOffset = 0,
        };
        return EnsureVisible(next);
    }

    private static int ScoreField(string text, string query) =>
        CommandPaletteScorer.Score(query, text) ?? -1;
}
