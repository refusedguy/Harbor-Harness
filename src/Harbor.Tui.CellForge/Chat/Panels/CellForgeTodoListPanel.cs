using Harbor.Ui.App.Panels;
using Ensure = Harbor.Abstractions.Extensions.Ensure;
using Harbor.Ui.App.Projection;
using Harbor.Ui.App.State;
using Harbor.Ui.Framework.State;
using Harbor.Ui.Framework.Panels;
namespace Harbor.Tui.CellForge.Panels;

/// <summary>
///     Cell-native todo-list panel: the freshest <c>[ ]</c> / <c>[~]</c> /
///     <c>[x]</c> block parsed from the transcript via
///     <see cref="PanelExtractors.ExtractTodos(HarborUiState)"/>. Rows are selectable;
///     <c>f</c> cycles the status filter and j/k/PgUp/PgDn scroll the visible
///     window without leaving the panel.
/// </summary>
public sealed class CellForgeTodoListPanel : CellForgePanelBase
{
    private enum TodoFilter : byte
    {
        All = 0,
        Pending = 1,
        Active = 2,
        Done = 3,
    }

    private readonly object _gate = new();
    private readonly PanelCursorState _cursor = new("todo-list");
    private TodoFilter _filter = TodoFilter.All;

    /// <inheritdoc />
    public override string Id => "todo-list";

    /// <inheritdoc />
    public override string Title => "Todo List";

    /// <inheritdoc />
    public override TuiPanelPlacement DefaultPlacement => TuiPanelPlacement.Right;

    /// <inheritdoc />
    public override int DefaultSize => 40;

    private protected override IReadOnlyList<PanelLine> Render(PanelContext ctx)
    {
        Ensure.NotNull(ctx);
        IReadOnlyList<TodoItem> todos = PanelExtractors.ExtractTodos(ctx.State);

        TodoFilter filter;
        lock (_gate)
        {
            filter = _filter;
        }

        var visible = new List<(string Icon, string Content)>(todos.Count);
        int done = 0;
        int active = 0;
        int pending = 0;
        for (int i = 0; i < todos.Count; i++)
        {
            TodoItem item = todos[i];
            (string icon, TodoFilter bucket) = Classify(item.Marker);
            if (bucket == TodoFilter.Done) done++;
            else if (bucket == TodoFilter.Active) active++;
            else if (bucket == TodoFilter.Pending) pending++;

            if (filter == TodoFilter.All || filter == bucket)
            {
                visible.Add((icon, item.Content));
            }
        }

        var rows = new List<PanelLine>(visible.Count + 7)
        {
            PanelView.Section($"Todo List ({todos.Count} items)"),
            PanelView.Rule(ctx.Width),
        };

        if (todos.Count == 0)
        {
            rows.Add(PanelView.Hint("No todos yet."));
            rows.Add(PanelView.Label("Ask the agent to use the todo tool."));
            return rows;
        }

        int cursor = _cursor.Clamped(ctx, visible.Count);
        int contentBudget = Math.Max(1, ctx.Width - 8);
        int reserved = 5; // header, rule, summary rule, summary, footer
        int maxVisible = Math.Max(1, ctx.Height - reserved);
        int start = Math.Max(0, Math.Min(cursor - maxVisible + 1, Math.Max(0, visible.Count - maxVisible)));
        int end = Math.Min(visible.Count, start + maxVisible);
        if (start > 0)
        {
            rows.Add(PanelView.Hint($"↑ {start} more above"));
        }

        for (int i = start; i < end; i++)
        {
            rows.Add(PanelView.Row(
                $"{visible[i].Icon}  {PanelText.Truncate(visible[i].Content, contentBudget)}",
                i == cursor));
        }

        if (end < visible.Count)
        {
            rows.Add(PanelView.Hint($"↓ {visible.Count - end} more below"));
        }

        rows.Add(PanelView.Rule(ctx.Width));
        rows.Add(PanelView.Label($"✓ {done}  → {active}  ○ {pending}"));
        if (visible.Count == 0)
        {
            rows.Add(PanelView.Hint("No todos match this filter."));
        }

        rows.Add(PanelView.Hint($"filter:{FilterName(filter)} · j/k select · f filter"));
        return rows;
    }

    /// <inheritdoc />
    public override bool OnKey(UiKey key, PanelContext ctx)
    {
        Ensure.NotNull(ctx);
        if (key.Mods.IsCommandModifier())
        {
            return false;
        }

        IReadOnlyList<TodoItem> todos = PanelExtractors.ExtractTodos(ctx.State);
        TodoFilter filter;
        lock (_gate)
        {
            filter = _filter;
        }

        int count = 0;
        for (int i = 0; i < todos.Count; i++)
        {
            if (filter == TodoFilter.All || Classify(todos[i].Marker).Bucket == filter)
            {
                count++;
            }
        }

        if (key.Code == UiKeyCode.Char && key.Character is 'f' or 'F')
        {
            lock (_gate)
            {
                _filter = (TodoFilter)(((int)_filter + 1) % 4);
            }

            _cursor.Write(ctx, 0);
            return true;
        }

        int page = Math.Max(1, ctx.Height - 5);
        if (PanelKeys.TryMove(key, _cursor.Clamped(ctx, count), count, page, out int next))
        {
            _cursor.Write(ctx, next);
            return true;
        }

        return false;
    }

    private static (string Icon, TodoFilter Bucket) Classify(string marker) => marker switch
    {
        "[x]" or "[X]" => ("✓", TodoFilter.Done),
        "[~]" => ("→", TodoFilter.Active),
        "[ ]" => ("○", TodoFilter.Pending),
        _ => ("?", TodoFilter.All),
    };

    private static string FilterName(TodoFilter filter) => filter switch
    {
        TodoFilter.Pending => "pending",
        TodoFilter.Active => "active",
        TodoFilter.Done => "done",
        _ => "all",
    };
}
