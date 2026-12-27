using Ensure = Harbor.Abstractions.Extensions.Ensure;
using Harbor.Ui.App.Projection;
using Harbor.Ui.App.State;
using Harbor.Ui.Framework.State;
using Harbor.Ui.Framework.Panels;
namespace Harbor.Ui.App.Panels;

/// <summary>
///     Cell-native tools panel: the structured tool-call snapshots the reducer
///     publishes in <see cref="ChatDomainState.ToolCalls" />. Rows are selectable,
///     <c>f</c> filters by status, and Enter shows the call's arguments, result and
///     diff metadata in a scrollable detail block.
/// </summary>
public sealed class HarborToolsPanel : PanelProviderBase
{
    private readonly object _gate = new();
    private readonly PanelCursorState _cursor = new("tools");
    private PanelToolFilter _filter = PanelToolFilter.All;
    private bool _details;
    private int _detailScroll;

    /// <inheritdoc />
    public override string Id => "tools";

    /// <inheritdoc />
    public override string Title => "Tools";

    /// <inheritdoc />
    public override TuiPanelPlacement DefaultPlacement => TuiPanelPlacement.Bottom;

    /// <inheritdoc />
    public override int DefaultSize => 10;

    private protected override IReadOnlyList<PanelLine> Render(PanelContext ctx)
    {
        Ensure.NotNull(ctx);
        var all = ctx.State.Chat.ToolCalls;
        bool stored = ctx.Deps.Store is not null;
        PanelToolFilter filter = stored ? ctx.State.Panels.ToolsFilter : ReadFallbackFilter();
        bool details = stored ? ctx.State.Panels.ToolsDetails : ReadFallbackDetails();
        int detailScroll = stored ? ctx.State.Panels.ToolsDetailScroll : ReadFallbackScroll();

        var rows = new List<PanelLine>(12)
        {
            PanelView.Section($"Tools ({all.Length})"),
        };

        if (all.Length == 0)
        {
            rows.Add(PanelView.Rule(ctx.Width));
            rows.Add(PanelView.Hint("No tool calls yet."));
            rows.Add(PanelView.Label("Tool activity appears here as the agent runs."));
            return rows;
        }

        int running = 0;
        int errors = 0;
        var visible = new List<ToolCallSnapshot>(all.Length);
        for (int i = 0; i < all.Length; i++)
        {
            ToolCallSnapshot call = all[i];
            bool active = call.Status is ToolCallState.Pending or ToolCallState.Running;
            if (active) running++;
            bool error = call.Status is ToolCallState.Error or ToolCallState.TimedOut;
            if (error) errors++;
            if (filter == PanelToolFilter.All || (filter == PanelToolFilter.Active && active) || (filter == PanelToolFilter.Errors && error))
            {
                visible.Add(call);
            }
        }

        rows.Add(PanelView.Rule(ctx.Width));
        rows.Add(PanelView.Label(
            $"{running} running · {errors} error(s) · filter:{FilterName(filter)}"));

        if (visible.Count == 0)
        {
            rows.Add(PanelView.Hint("No tool calls match this filter."));
            rows.Add(PanelView.Hint("f filter · j/k select · Enter details"));
            return rows;
        }

        int cursor = _cursor.Clamped(ctx, visible.Count);
        ToolCallSnapshot selected = visible[cursor];
        var detailRows = new List<PanelLine>();
        if (details)
        {
            detailRows = BuildDetail(selected, ctx.Width, detailScroll);
        }

        rows.Add(PanelView.Rule(ctx.Width));
        int reserved = 5 + detailRows.Count;
        int maxVisible = Math.Max(1, ctx.Height - reserved);
        int start = Math.Max(0, Math.Min(cursor - maxVisible + 1, Math.Max(0, visible.Count - maxVisible)));
        int end = Math.Min(visible.Count, start + maxVisible);
        int argsBudget = Math.Max(1, ctx.Width - 24);
        for (int i = start; i < end; i++)
        {
            ToolCallSnapshot call = visible[i];
            string args = string.IsNullOrWhiteSpace(call.ArgsPreview)
                ? string.Empty
                : "  " + PanelText.Truncate(call.ArgsPreview, argsBudget);
            PanelLine row = PanelView.Row(
                $"{call.Glyph} {call.ToolName}  {call.Status.ToString().ToLowerInvariant()}{args}",
                i == cursor);
            if (i != cursor)
            {
                row = row with { Kind = StatusKind(call.Status) };
            }

            rows.Add(row);
        }

        rows.AddRange(detailRows);
        rows.Add(PanelView.Hint(
            $"j/k select · f filter · Enter {(details ? "hide" : "open")} details · PgUp/PgDn scroll"));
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

        var all = ctx.State.Chat.ToolCalls;
        bool stored = ctx.Deps.Store is not null;
        PanelToolFilter filter = stored ? ctx.State.Panels.ToolsFilter : ReadFallbackFilter();
        bool details = stored ? ctx.State.Panels.ToolsDetails : ReadFallbackDetails();

        var visible = new List<ToolCallSnapshot>(all.Length);
        for (int i = 0; i < all.Length; i++)
        {
            ToolCallSnapshot call = all[i];
            bool active = call.Status is ToolCallState.Pending or ToolCallState.Running;
            bool error = call.Status is ToolCallState.Error or ToolCallState.TimedOut;
            if (filter == PanelToolFilter.All || (filter == PanelToolFilter.Active && active) || (filter == PanelToolFilter.Errors && error))
            {
                visible.Add(call);
            }
        }

        if (key.Code == UiKeyCode.Char && key.Character is 'f' or 'F')
        {
            if (ctx.Deps.Store is { } filterStore)
            {
                _ = filterStore.Dispatch(new HarborAppMsg.Panels(new PanelsMsg.CycleToolsFilter()));
            }
            else
            {
                lock (_gate)
                {
                    _filter = (PanelToolFilter)(((int)_filter + 1) % 3);
                    _detailScroll = 0;
                }
            }

            _cursor.Write(ctx, 0);
            return true;
        }

        if (PanelKeys.IsEnter(key))
        {
            if (ctx.Deps.Store is { } detailStore)
            {
                _ = detailStore.Dispatch(new HarborAppMsg.Panels(new PanelsMsg.ToggleToolsDetails()));
            }
            else
            {
                lock (_gate)
                {
                    _details = !_details;
                    _detailScroll = 0;
                }
            }

            return true;
        }

        int cursor = _cursor.Clamped(ctx, visible.Count);
        int page = Math.Max(1, ctx.Height - 5);
        if (details && key.Code is UiKeyCode.PageUp or UiKeyCode.PageDown && visible.Count > 0)
        {
            int detailCount = BuildDetail(visible[cursor], ctx.Width, 0).Count;
            if (ctx.Deps.Store is not null)
            {
                int currentScroll = ctx.State.Panels.ToolsDetailScroll;
                int next = key.Code == UiKeyCode.PageUp
                    ? Math.Max(0, currentScroll - page)
                    : Math.Min(Math.Max(0, detailCount - 1), currentScroll + page);
                _ = ctx.Deps.Store.Dispatch(new HarborAppMsg.Panels(new PanelsMsg.SetToolsDetailScroll(next)));
            }
            else
            {
                lock (_gate)
                {
                    int next = key.Code == UiKeyCode.PageUp
                        ? Math.Max(0, _detailScroll - page)
                        : Math.Min(Math.Max(0, detailCount - 1), _detailScroll + page);
                    _detailScroll = next;
                }
            }

            return true;
        }

        if (PanelKeys.TryMove(key, cursor, visible.Count, page, out int moved))
        {
            _cursor.Write(ctx, moved);
            if (ctx.Deps.Store is { } moveStore)
            {
                _ = moveStore.Dispatch(new HarborAppMsg.Panels(new PanelsMsg.SetToolsDetailScroll(0)));
            }
            else
            {
                lock (_gate)
                {
                    _detailScroll = 0;
                }
            }

            return true;
        }

        return false;
    }

    private static List<PanelLine> BuildDetail(ToolCallSnapshot call, int width, int scroll)
    {
        var lines = new List<PanelLine>();
        int budget = Math.Max(1, width - 4);
        lines.Add(PanelView.Label(
            $"id: {call.Id} · status: {call.Status.ToString().ToLowerInvariant()}{(call.IsDiffTool ? " · diff" : string.Empty)}"));

        if (!string.IsNullOrWhiteSpace(call.ArgsPreview))
        {
            lines.Add(PanelView.Label("ARGS"));
            foreach (string line in Wrap(call.ArgsPreview, budget))
            {
                lines.Add(PanelView.Value("  " + line));
            }
        }

        if (!string.IsNullOrWhiteSpace(call.ResultPreview))
        {
            lines.Add(PanelView.Label("RESULT"));
            foreach (string line in Wrap(call.ResultPreview, budget))
            {
                lines.Add(PanelView.Value("  " + line));
            }
        }

        if (call.IsDiffTool && !string.IsNullOrWhiteSpace(call.DiffFilePath))
        {
            lines.Add(PanelView.Label("DIFF"));
            lines.Add(PanelView.Value("  " + PanelText.Truncate(call.DiffFilePath, budget)));
            string? preview = string.IsNullOrWhiteSpace(call.DiffPreview) ? call.DiffFull : call.DiffPreview;
            if (!string.IsNullOrWhiteSpace(preview))
            {
                string[] body = preview.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
                int shown = 0;
                foreach (string raw in body)
                {
                    if (shown >= 6)
                    {
                        break;
                    }

                    lines.Add(new PanelLine("  " + PanelText.Truncate(raw, budget), ClassifyDiff(raw)));
                    shown++;
                }
            }
        }

        if (lines.Count == 1)
        {
            lines.Add(PanelView.Hint("No arguments or result recorded yet."));
        }

        int max = Math.Max(1, lines.Count - 1);
        int start = Math.Clamp(scroll, 0, max);
        return start == 0 ? lines : lines.GetRange(start, lines.Count - start);
    }

    private static PanelLineKind StatusKind(ToolCallState status) => status switch
    {
        ToolCallState.Success => PanelLineKind.Success,
        ToolCallState.Error or ToolCallState.TimedOut => PanelLineKind.Error,
        ToolCallState.Running or ToolCallState.Pending => PanelLineKind.Warning,
        _ => PanelLineKind.Muted,
    };

    private PanelToolFilter ReadFallbackFilter()
    {
        lock (_gate)
        {
            return _filter;
        }
    }

    private bool ReadFallbackDetails()
    {
        lock (_gate)
        {
            return _details;
        }
    }

    private int ReadFallbackScroll()
    {
        lock (_gate)
        {
            return _detailScroll;
        }
    }

    private static string FilterName(PanelToolFilter filter) => filter switch
    {
        PanelToolFilter.Active => "active",
        PanelToolFilter.Errors => "errors",
        _ => "all",
    };

    private static PanelLineKind ClassifyDiff(string raw) => raw.StartsWith('+')
        ? PanelLineKind.Success
        : raw.StartsWith('-') ? PanelLineKind.Error : PanelLineKind.Value;

    private static List<string> Wrap(string text, int width)
    {
        var lines = new List<string>();
        string[] parts = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        foreach (string part in parts)
        {
            string remaining = part;
            if (remaining.Length == 0)
            {
                lines.Add(string.Empty);
                continue;
            }

            while (remaining.Length > 0)
            {
                if (remaining.Length <= width)
                {
                    lines.Add(remaining);
                    break;
                }

                lines.Add(remaining[..width]);
                remaining = remaining[width..];
            }
        }

        return lines;
    }
}
