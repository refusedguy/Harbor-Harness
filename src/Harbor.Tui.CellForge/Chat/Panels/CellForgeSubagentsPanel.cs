using Harbor.Abstractions.Models;
using Harbor.Abstractions.Sessions;
using Harbor.Ui.App.Navigation;
using Harbor.Ui.App.Panels;
using Harbor.Ui.App.Projection;
using Harbor.Ui.App.State;
using Harbor.Ui.Framework.State;
using Harbor.Ui.Framework.Panels;
namespace Harbor.Tui.CellForge.Panels;

/// <summary>
///     Cell-native running-subagents panel (opencode Subagents-overlay
///     equivalent): lists the active session's children (by
///     <c>ParentSessionId</c>) plus every sub-agent-kind session with
///     agent/status/age columns, and opens a read-only transcript view on
///     <c>Enter</c>. The list is windowed around the cursor; the transcript
///     scrolls with j/k, PgUp/PgDn, Home/End and reloads on r.
/// </summary>
public sealed class CellForgeSubagentsPanel : CellForgePanelBase
{
    /// <summary>Minimum interval between revision-triggered store re-listings.</summary>
    internal const long RefreshThrottleMs = 1500;

    private readonly record struct RowsCacheKey(long Revision, string? ActiveSessionId, int Width);

    private readonly object _gate = new();
    private List<Session> _snapshot = new();
    private List<SubagentRow>? _rowsCache;
    private RowsCacheKey _rowsCacheKey;
    private bool _loaded;
    private long _lastRevision = -1;
    private long _lastRefreshTicks;
    private int _cursor;
    private bool _refreshRequested;
    private string? _loadError;

    private string? _transcriptSessionId;
    private string _transcriptTitle = string.Empty;
    private List<string> _transcriptBody = new();
    private int _transcriptWidth = -1;
    private int _transcriptScroll;
    private bool _transcriptLoading;
    private List<AgentMessage> _transcriptMessages = new();

    /// <inheritdoc />
    public override string Id => OverlayIds.Subagents;

    /// <inheritdoc />
    public override string Title => "Subagents";

    /// <inheritdoc />
    public override TuiPanelPlacement DefaultPlacement => TuiPanelPlacement.Right;

    /// <inheritdoc />
    public override int DefaultSize => 48;

    private protected override IReadOnlyList<PanelLine> Render(PanelContext ctx)
    {
        Harbor.Abstractions.Extensions.Ensure.NotNull(ctx);
        lock (_gate)
        {
            if (_transcriptSessionId is not null)
            {
                return TranscriptRowsLocked(ctx);
            }
        }

        List<SubagentRow> rows = ListRows(ctx);
        var lines = new List<PanelLine>(rows.Count + 6);
        lock (_gate)
        {
            _cursor = rows.Count == 0 ? 0 : Math.Clamp(_cursor, 0, rows.Count - 1);
            int cursor = _cursor;
            lines.Add(PanelView.Section($"Subagents ({rows.Count})"));
            lines.Add(PanelView.Rule(ctx.Width));
            if (_loadError is not null)
            {
                lines.Add(PanelView.Error(_loadError));
            }
            else if (rows.Count == 0)
            {
                lines.Add(PanelView.Hint(_loaded ? "(no subagents)" : "loading…"));
                if (_loaded)
                {
                    lines.Add(PanelView.Label("Sub-agents spawned by the task tool appear here."));
                }
            }
            else
            {
                int maxVisible = Math.Max(1, ctx.Height - 5);
                int start = Math.Max(0, Math.Min(cursor - maxVisible + 1, Math.Max(0, rows.Count - maxVisible)));
                int end = Math.Min(rows.Count, start + maxVisible);
                if (start > 0)
                {
                    lines.Add(PanelView.Hint($"↑ {start} more above"));
                }

                for (int i = start; i < end; i++)
                {
                    PanelLine line = PanelView.Row(rows[i].RowText, i == cursor);
                    if (i != cursor)
                    {
                        line = line with { Kind = StatusKind(rows[i].Status) };
                    }

                    lines.Add(line);
                }

                if (end < rows.Count)
                {
                    lines.Add(PanelView.Hint($"↓ {rows.Count - end} more below"));
                }
            }

            lines.Add(PanelView.Hint("↑↓ move · Enter view · r refresh · Esc close"));
        }

        return lines;
    }

    /// <inheritdoc />
    public override bool OnKey(UiKey key, PanelContext ctx)
    {
        Harbor.Abstractions.Extensions.Ensure.NotNull(ctx);

        if (key.Code == UiKeyCode.Char && key.Mods.IsCommandModifier())
        {
            return false;
        }

        lock (_gate)
        {
            if (_transcriptSessionId is not null)
            {
                return OnTranscriptKeyLocked(key, ctx);
            }

            switch (key.Code)
            {
                case UiKeyCode.Up:
                case UiKeyCode.Char when key.Character is 'k' or 'K':
                    _cursor = Math.Max(0, _cursor - 1);
                    return true;
                case UiKeyCode.Down:
                case UiKeyCode.Char when key.Character is 'j' or 'J':
                    _cursor = Math.Min(Math.Max(0, RowsCountLocked - 1), _cursor + 1);
                    return true;
                case UiKeyCode.PageUp:
                    _cursor = Math.Max(0, _cursor - Math.Max(1, ctx.Height - 5));
                    return true;
                case UiKeyCode.PageDown:
                    _cursor = Math.Min(Math.Max(0, RowsCountLocked - 1), _cursor + Math.Max(1, ctx.Height - 5));
                    return true;
                case UiKeyCode.Home:
                    _cursor = 0;
                    return true;
                case UiKeyCode.End:
                    _cursor = Math.Max(0, RowsCountLocked - 1);
                    return true;
                case UiKeyCode.Enter:
                    EnterTranscriptLocked(ctx);
                    return true;
                case UiKeyCode.Escape:
                    HideViaStore(ctx);
                    return true;
                case UiKeyCode.Char when key.Character is 'r' or 'R':
                    _refreshRequested = true;
                    KickRefreshLocked(ctx);
                    return true;
                default:
                    return false;
            }
        }
    }

    private List<SubagentRow> ListRows(PanelContext ctx)
    {
        lock (_gate)
        {
            ObserveRevisionLocked(ctx, ctx.Deps.SessionStore);
            return CachedRowsLocked(ctx);
        }
    }

    /// <summary>
    ///     Rows for the current key, built at most once per revision/active
    ///     session/width. Call only under <c>_gate</c>; a cached list is never
    ///     mutated after construction, so <see cref="Render" /> can read it
    ///     outside the lock.
    /// </summary>
    private List<SubagentRow> CachedRowsLocked(PanelContext ctx)
    {
        var key = new RowsCacheKey(
            ctx.Revision, ctx.State.Chat.ActiveSessionId?.Value, ctx.Width);
        if (_rowsCache is null || _rowsCacheKey != key)
        {
            _rowsCache = BuildRowsLocked(ctx);
            _rowsCacheKey = key;
        }

        return _rowsCache;
    }

    /// <summary>Build rows straight from the owned snapshot. Call only under <c>_gate</c>.</summary>
    private List<SubagentRow> BuildRowsLocked(PanelContext ctx)
    {
        var rows = new List<SubagentRow>(SubagentsModel.BuildRows(
            _snapshot, ctx.State.Chat.ActiveSessionId?.Value, DateTimeOffset.UtcNow));

        var sessions = ctx.Deps.Sessions;
        if (sessions is not null)
        {
            for (int i = 0; i < rows.Count; i++)
            {
                string? live = sessions.GetStatusText(rows[i].SessionId);
                if (live is not null)
                {
                    rows[i] = rows[i] with { Status = live };
                }
            }
        }

        return rows;
    }

    /// <summary>Cached row count for cursor clamping. Call only under <c>_gate</c>.</summary>
    private int RowsCountLocked => _rowsCache?.Count ?? 0;

    /// <summary>Note a new store revision and kick a refresh when due. Call only under <c>_gate</c>.</summary>
    private void ObserveRevisionLocked(PanelContext ctx, ISessionStore? store)
    {
        long revision = ctx.Revision;
        bool moved = revision != _lastRevision;
        _lastRevision = revision;
        if (moved)
        {
            _rowsCache = null;
        }

        if (store is null)
        {
            if (!_loaded)
            {
                _loadError = "session store unavailable";
            }

            return;
        }

        if (!_loaded || _refreshRequested
            || (moved && Environment.TickCount64 - _lastRefreshTicks >= RefreshThrottleMs))
        {
            KickRefreshLocked(ctx, store);
        }
    }

    /// <summary>Kick a store re-listing (completed-task fast path applies inline). Call only under <c>_gate</c>.</summary>
    private void KickRefreshLocked(PanelContext ctx, ISessionStore? store = null)
    {
        store ??= ctx.Deps.SessionStore;
        if (store is null)
        {
            return;
        }

        _refreshRequested = false;
        _lastRefreshTicks = Environment.TickCount64;
        var task = store.ListAsync();
        if (task.IsCompletedSuccessfully)
        {
            ApplyListResult(task.Result);
            return;
        }

        _ = task.ContinueWith(t =>
        {
            lock (_gate)
            {
                if (t.IsFaulted || t.IsCanceled)
                {
                    _ = t.Exception;
                    _loadError = "store listing failed";
                }
                else
                {
                    ApplyListResult(t.Result);
                }
            }
        }, TaskScheduler.Default);
    }

    /// <summary>Apply a finished listing to the snapshot. Call only under <c>_gate</c>.</summary>
    private void ApplyListResult(CSharpFunctionalExtensions.Result<IReadOnlyList<Session>> result)
    {
        if (result.IsFailure)
        {
            _loadError = $"store listing failed: {result.Error}";
            return;
        }

        _snapshot = new List<Session>(result.Value);
        _rowsCache = null;
        _loaded = true;
        _loadError = null;
    }

    /// <summary>Enter transcript mode for the cursor row. Call only under <c>_gate</c> (list mode).</summary>
    private void EnterTranscriptLocked(PanelContext ctx)
    {
        var rows = CachedRowsLocked(ctx);
        if (_cursor < 0 || _cursor >= rows.Count)
        {
            return;
        }

        var row = rows[_cursor];
        _transcriptSessionId = row.SessionId;
        _transcriptTitle = row.Title;
        _transcriptBody = new List<string> { "loading transcript…" };
        _transcriptMessages = new List<AgentMessage>();
        _transcriptScroll = 0;
        _transcriptLoading = true;
        _transcriptWidth = -1;

        var store = ctx.Deps.SessionStore;
        if (store is null)
        {
            _transcriptBody = new List<string> { "(session store unavailable)" };
            _transcriptLoading = false;
            return;
        }

        string sessionId = row.SessionId;
        var task = store.GetMessagesAsync(sessionId);
        if (task.IsCompletedSuccessfully)
        {
            ApplyTranscriptResult(task.Result, ctx.Width);
            return;
        }

        _ = task.ContinueWith(t =>
        {
            lock (_gate)
            {
                if (_transcriptSessionId != sessionId)
                {
                    return;
                }

                if (t.IsFaulted || t.IsCanceled)
                {
                    _ = t.Exception;
                    _transcriptBody = new List<string> { "(transcript load failed)" };
                    _transcriptLoading = false;
                }
                else
                {
                    _transcriptWidth = -1;
                    ApplyTranscriptResult(t.Result, -1);
                }
            }
        }, TaskScheduler.Default);
    }

    /// <summary>Apply a finished message history to the transcript cache. Call only under <c>_gate</c>.</summary>
    private void ApplyTranscriptResult(CSharpFunctionalExtensions.Result<IReadOnlyList<AgentMessage>> result, int width)
    {
        _transcriptLoading = false;
        if (result.IsFailure)
        {
            _transcriptBody = new List<string> { "(transcript load failed)" };
            return;
        }

        _transcriptMessages = new List<AgentMessage>(result.Value);
        if (width > 0)
        {
            _transcriptBody = BodyOf(SubagentsModel.TranscriptRows(_transcriptTitle, _transcriptMessages, width));
            _transcriptWidth = width;
        }
    }

    private static List<string> BodyOf(List<string> rows)
    {
        return rows.Count > 2 ? rows.GetRange(2, rows.Count - 2) : new List<string>();
    }

    /// <summary>Transcript-mode rows with a scroll window. Call only under <c>_gate</c>.</summary>
    private List<PanelLine> TranscriptRowsLocked(PanelContext ctx)
    {
        if (_transcriptLoading)
        {
            return new List<PanelLine>
            {
                PanelView.Section($"{_transcriptTitle} (read-only)"),
                PanelView.Rule(ctx.Width),
                PanelView.Hint("loading transcript…"),
                PanelView.Hint("j/k scroll · r reload · Esc back"),
            };
        }

        if (_transcriptWidth != ctx.Width && _transcriptMessages.Count > 0)
        {
            _transcriptBody = BodyOf(SubagentsModel.TranscriptRows(_transcriptTitle, _transcriptMessages, ctx.Width));
            _transcriptWidth = ctx.Width;
        }

        var body = _transcriptBody;
        int maxBody = Math.Max(1, ctx.Height - 6);
        int start = body.Count == 0 ? 0 : Math.Clamp(_transcriptScroll, 0, Math.Max(0, body.Count - maxBody));
        _transcriptScroll = start;
        int end = Math.Min(body.Count, start + maxBody);

        var rows = new List<PanelLine>(end - start + 7)
        {
            PanelView.Section($"{_transcriptTitle} (read-only)"),
            PanelView.Rule(ctx.Width),
        };
        if (body.Count == 0)
        {
            rows.Add(PanelView.Hint("(no messages yet)"));
        }
        else
        {
            if (start > 0)
            {
                rows.Add(PanelView.Hint("↑ more above"));
            }

            for (int i = start; i < end; i++)
            {
                rows.Add(new PanelLine(body[i], PanelLineKind.Value));
            }

            if (end < body.Count)
            {
                rows.Add(PanelView.Hint("↓ more below"));
            }
        }

        string range = body.Count == 0 ? "empty" : $"{start + 1}-{end} of {body.Count}";
        rows.Add(PanelView.Hint($"↑↓/j/k scroll · PgUp/PgDn page · r reload · Esc back · {range}"));
        return rows;
    }

    /// <summary>Transcript-mode keys. Call only under <c>_gate</c>. Everything is consumed; nothing is dispatched.</summary>
    private bool OnTranscriptKeyLocked(UiKey key, PanelContext ctx)
    {
        int page = Math.Max(1, ctx.Height - 6);
        switch (key.Code)
        {
            case UiKeyCode.Escape:
                _transcriptSessionId = null;
                _transcriptBody = new List<string>();
                _transcriptMessages = new List<AgentMessage>();
                _transcriptScroll = 0;
                return true;
            case UiKeyCode.Up:
            case UiKeyCode.Char when key.Character is 'k' or 'K':
                _transcriptScroll = Math.Max(0, _transcriptScroll - 1);
                return true;
            case UiKeyCode.Down:
            case UiKeyCode.Char when key.Character is 'j' or 'J':
                _transcriptScroll = Math.Min(Math.Max(0, _transcriptBody.Count - 1), _transcriptScroll + 1);
                return true;
            case UiKeyCode.PageUp:
                _transcriptScroll = Math.Max(0, _transcriptScroll - page);
                return true;
            case UiKeyCode.PageDown:
                _transcriptScroll = Math.Min(Math.Max(0, _transcriptBody.Count - 1), _transcriptScroll + page);
                return true;
            case UiKeyCode.Home:
                _transcriptScroll = 0;
                return true;
            case UiKeyCode.End:
                _transcriptScroll = Math.Max(0, _transcriptBody.Count - 1);
                return true;
            case UiKeyCode.Enter:
                return true;
            case UiKeyCode.Char when key.Character is 'r' or 'R':
                ReloadTranscriptLocked(ctx);
                return true;
            default:
                return false;
        }
    }

    /// <summary>Re-read the transcript snapshot (live appends arrive via refresh). Call only under <c>_gate</c>.</summary>
    private void ReloadTranscriptLocked(PanelContext ctx)
    {
        if (_transcriptSessionId is not { } sessionId)
        {
            return;
        }

        var store = ctx.Deps.SessionStore;
        if (store is null)
        {
            return;
        }

        _transcriptLoading = true;
        var task = store.GetMessagesAsync(sessionId);
        if (task.IsCompletedSuccessfully)
        {
            ApplyTranscriptResult(task.Result, ctx.Width);
            return;
        }

        _ = task.ContinueWith(t =>
        {
            lock (_gate)
            {
                if (_transcriptSessionId != sessionId)
                {
                    return;
                }

                if (t.IsFaulted || t.IsCanceled)
                {
                    _ = t.Exception;
                    _transcriptBody = new List<string> { "(transcript load failed)" };
                    _transcriptLoading = false;
                }
                else
                {
                    _transcriptWidth = -1;
                    ApplyTranscriptResult(t.Result, -1);
                }
            }
        }, TaskScheduler.Default);
    }

    private static void HideViaStore(PanelContext ctx)
    {
        if (ctx.Deps.Store is { } store)
        {
            _ = store.Dispatch(new HarborAppMsg.TogglePanel(OverlayIds.Subagents));
        }
    }

    private static PanelLineKind StatusKind(string status) => status switch
    {
        "running" => PanelLineKind.Warning,
        "done" => PanelLineKind.Success,
        "error" => PanelLineKind.Error,
        _ => PanelLineKind.Value,
    };
}
