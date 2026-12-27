using Harbor.Ui.Framework.Diagnostics;
using Ensure = Harbor.Abstractions.Extensions.Ensure;
using Harbor.Ui.App.Projection;
using Microsoft.Extensions.Logging;

using Harbor.Ui.App.State;
using Harbor.Ui.Framework.State;
using Harbor.Ui.Framework.Panels;
namespace Harbor.Ui.App.Panels;

/// <summary>
///     Cell-native logs panel: live <c>ILogger</c> output surfaced from
///     <see cref="IDiagnosticsPanel"/> on <see cref="PanelServices"/>.
///     j/k/PgUp/PgDn scroll the arrival-ordered rows, <c>f</c> cycles the level
///     filter, <c>c</c> clears the buffer, Enter expands the selected message,
///     and <c>F12</c> toggles the panel.
/// </summary>
public sealed class HarborLogsPanel : PanelProviderBase
{
    private readonly object _gate = new();
    private int _offset;
    private PanelLogFilter _filter = PanelLogFilter.All;
    private bool _details;

    /// <inheritdoc />
    public override string Id => "logs";

    /// <inheritdoc />
    public override string Title => "Logs";

    /// <inheritdoc />
    public override TuiPanelPlacement DefaultPlacement => TuiPanelPlacement.Bottom;

    /// <inheritdoc />
    public override int DefaultSize => 10;

    private protected override IReadOnlyList<PanelLine> Render(PanelContext ctx)
    {
        Ensure.NotNull(ctx);
        IDiagnosticsPanel? panel = ctx.Deps.Diagnostics;
        if (panel is null)
        {
            var missing = new List<PanelLine>
            {
                PanelView.Section("Logs"),
                PanelView.Rule(ctx.Width),
                PanelView.Error("Diagnostics panel not registered."),
                PanelView.Label("HostBuilder registers IDiagnosticsPanel for interactive TUIs."),
            };
            return missing;
        }

        IReadOnlyList<DiagnosticEntry> recent = panel.GetRecent(200);
        bool stored = ctx.Deps.Store is not null;
        PanelLogFilter filter = stored ? ctx.State.Panels.LogsFilter : ReadFilterFallback();
        bool details = stored ? ctx.State.Panels.LogsDetails : ReadDetailsFallback();
        int offset = stored ? ctx.State.Panels.LogsOffset : ReadOffsetFallback();

        var visible = new List<DiagnosticEntry>(recent.Count);
        for (int i = 0; i < recent.Count; i++)
        {
            if (Passes(recent[i].Level, filter))
            {
                visible.Add(recent[i]);
            }
        }

        var rows = new List<PanelLine>(16)
        {
            PanelView.Section("Logs"),
            FilterLine(filter),
        };

        if (recent.Count == 0)
        {
            rows.Add(PanelView.Rule(ctx.Width));
            rows.Add(PanelView.Hint("No log entries yet."));
            rows.Add(PanelView.Label("Logs from every ILogger will appear here in arrival order."));
            rows.Add(PanelView.Hint($"filter:{FilterName(filter)} · f filter · c clear · F12 hide"));
            return rows;
        }

        if (visible.Count == 0)
        {
            rows.Add(PanelView.Rule(ctx.Width));
            rows.Add(PanelView.Hint($"No log entries at {FilterName(filter)} or above."));
            rows.Add(PanelView.Hint($"filter:{FilterName(filter)} · f filter · c clear · F12 hide"));
            return rows;
        }

        offset = Math.Clamp(offset, 0, visible.Count - 1);
        int selectedIndex = visible.Count - 1 - offset;
        DiagnosticEntry selected = visible[selectedIndex];
        var detailRows = new List<PanelLine>();
        if (details)
        {
            int budget = Math.Max(1, ctx.Width - 2);
            string localTime = selected.Timestamp.ToLocalTime().ToString(
                "HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
            detailRows.Add(PanelView.Segments(
                new PanelSpan(localTime, PanelLineKind.Muted),
                new PanelSpan(" · ", PanelLineKind.Muted),
                new PanelSpan(LogLevelTag.For(selected.Level), LevelKind(selected.Level)),
                new PanelSpan(" · ", PanelLineKind.Muted),
                new PanelSpan(ShortenCategory(selected.Category), PanelLineKind.Accent)));
            foreach (string line in Wrap(selected.Message, budget))
            {
                detailRows.Add(PanelView.Value("  " + line));
            }
        }

        // header, filter line, rule, detail rows, footer
        int reserved = 4 + detailRows.Count;
        int maxVisible = Math.Max(1, ctx.Height - reserved);
        int start = Math.Max(0, Math.Min(selectedIndex - maxVisible + 1, Math.Max(0, visible.Count - maxVisible)));
        int end = Math.Min(visible.Count, start + maxVisible);
        rows.Add(PanelView.Rule(ctx.Width));

        for (int i = start; i < end; i++)
        {
            DiagnosticEntry entry = visible[i];
            string category = ShortenCategory(entry.Category);
            int budget = ctx.Width - LogRowFormat.TimestampWidth - LogLevelTag.Width - category.Length - 9;
            string body = PanelText.SingleLine(entry.Message);
            if (budget <= 0)
            {
                body = string.Empty;
            }
            else if (body.Length > budget)
            {
                body = budget == 1 ? "…" : body[..(budget - 1)] + "…";
            }

            string timestamp = entry.Timestamp.ToLocalTime().ToString(
                LogRowFormat.TimestampFormat, System.Globalization.CultureInfo.InvariantCulture);
            var spans = new List<PanelSpan>(7)
            {
                new(timestamp, PanelLineKind.Muted),
                new(" ", PanelLineKind.Normal),
                new(LogLevelTag.For(entry.Level), LevelKind(entry.Level)),
                new(" ", PanelLineKind.Normal),
                new(category, PanelLineKind.Label),
            };
            if (body.Length > 0)
            {
                spans.Add(new PanelSpan(" ", PanelLineKind.Normal));
                spans.Add(new PanelSpan(body, MessageKind(entry.Level)));
            }

            rows.Add(PanelView.Row(i == selectedIndex, [.. spans]));
        }

        rows.AddRange(detailRows);
        string total = visible.Count == recent.Count
            ? visible.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)
            : $"{visible.Count}/{recent.Count}";
        rows.Add(PanelView.Hint(
            $"{total} entries · filter:{FilterName(filter)} · offset:{offset} · j/k scroll · f filter · c clear · Enter details · F12 hide"));
        return rows;
    }

    /// <inheritdoc />
    public override bool OnKey(UiKey key, PanelContext ctx)
    {
        Ensure.NotNull(ctx);
        if (key.Code == UiKeyCode.F12)
        {
            if (ctx.Deps.Store is { } toggleStore)
            {
                _ = toggleStore.Dispatch(new HarborAppMsg.TogglePanel(Id));
            }

            return true;
        }

        if (key.Mods.IsCommandModifier())
        {
            return false;
        }

        IDiagnosticsPanel? panel = ctx.Deps.Diagnostics;
        if (panel is null)
        {
            return false;
        }

        IReadOnlyList<DiagnosticEntry> recent = panel.GetRecent(200);
        PanelLogFilter filter = ctx.Deps.Store is not null
            ? ctx.State.Panels.LogsFilter
            : ReadFilterFallback();

        int count = 0;
        for (int i = 0; i < recent.Count; i++)
        {
            if (Passes(recent[i].Level, filter))
            {
                count++;
            }
        }

        if (key.Code == UiKeyCode.Char && key.Character is 'f' or 'F')
        {
            if (ctx.Deps.Store is { } filterStore)
            {
                _ = filterStore.Dispatch(new HarborAppMsg.Panels(new PanelsMsg.CycleLogsFilter()));
            }
            else
            {
                lock (_gate)
                {
                    _filter = (PanelLogFilter)(((int)_filter + 1) % 4);
                    _offset = 0;
                }
            }

            return true;
        }

        if (key.Code == UiKeyCode.Char && key.Character is 'c' or 'C')
        {
            panel.Clear();
            if (ctx.Deps.Store is { } clearStore)
            {
                _ = clearStore.Dispatch(new HarborAppMsg.Panels(new PanelsMsg.ClearLogsView()));
            }
            else
            {
                lock (_gate)
                {
                    _offset = 0;
                    _details = false;
                }
            }

            return true;
        }

        if (PanelKeys.IsEnter(key))
        {
            if (ctx.Deps.Store is { } detailStore)
            {
                _ = detailStore.Dispatch(new HarborAppMsg.Panels(new PanelsMsg.ToggleLogsDetails()));
            }
            else
            {
                lock (_gate)
                {
                    _details = !_details;
                }
            }

            return true;
        }

        int page = Math.Max(1, ctx.Height - 4);
        int currentOffset = ctx.Deps.Store is not null ? ctx.State.Panels.LogsOffset : ReadOffsetFallback();
        int current = count <= 0 ? 0 : Math.Clamp(currentOffset, 0, count - 1);
        int next = current;
        bool moved = true;
        switch (key.Code)
        {
            case UiKeyCode.Up:
                next = Math.Min(count - 1, current + 1);
                break;
            case UiKeyCode.Down:
                next = Math.Max(0, current - 1);
                break;
            case UiKeyCode.PageUp:
                next = Math.Min(count - 1, current + page);
                break;
            case UiKeyCode.PageDown:
                next = Math.Max(0, current - page);
                break;
            case UiKeyCode.Home:
                next = Math.Max(0, count - 1);
                break;
            case UiKeyCode.End:
                next = 0;
                break;
            case UiKeyCode.Char when key.Character is 'k' or 'K':
                next = Math.Min(count - 1, current + 1);
                break;
            case UiKeyCode.Char when key.Character is 'j' or 'J':
                next = Math.Max(0, current - 1);
                break;
            default:
                moved = false;
                break;
        }

        if (!moved)
        {
            return false;
        }

        if (ctx.Deps.Store is { } offsetStore)
        {
            _ = offsetStore.Dispatch(new HarborAppMsg.Panels(new PanelsMsg.SetLogsOffset(Math.Max(0, next))));
        }
        else
        {
            lock (_gate)
            {
                _offset = Math.Max(0, next);
            }
        }

        return true;
    }

    private PanelLogFilter ReadFilterFallback()
    {
        lock (_gate)
        {
            return _filter;
        }
    }

    private bool ReadDetailsFallback()
    {
        lock (_gate)
        {
            return _details;
        }
    }

    private int ReadOffsetFallback()
    {
        lock (_gate)
        {
            return _offset;
        }
    }

    private static bool Passes(LogLevel level, PanelLogFilter filter) => filter switch
    {
        PanelLogFilter.Information => (int)level >= (int)LogLevel.Information,
        PanelLogFilter.Warning => (int)level >= (int)LogLevel.Warning,
        PanelLogFilter.Error => (int)level >= (int)LogLevel.Error,
        _ => true,
    };

    private static string FilterName(PanelLogFilter filter) => filter switch
    {
        PanelLogFilter.Information => "INFO+",
        PanelLogFilter.Warning => "WARN+",
        PanelLogFilter.Error => "ERROR+",
        _ => "ALL",
    };

    private static PanelLineKind LevelKind(LogLevel level) => level switch
    {
        LogLevel.Error or LogLevel.Critical => PanelLineKind.Error,
        LogLevel.Warning => PanelLineKind.Warning,
        LogLevel.Information => PanelLineKind.Success,
        LogLevel.Debug => PanelLineKind.Debug,
        _ => PanelLineKind.Muted,
    };

    private static PanelLineKind MessageKind(LogLevel level) => level switch
    {
        LogLevel.Error or LogLevel.Critical => PanelLineKind.Error,
        LogLevel.Warning => PanelLineKind.Warning,
        LogLevel.Debug => PanelLineKind.Muted,
        _ => PanelLineKind.Value,
    };

    private static PanelLine FilterLine(PanelLogFilter filter)
    {
        string active = FilterName(filter);
        return PanelView.Segments(
            new PanelSpan("filter:", PanelLineKind.Muted),
            new PanelSpan(active, FilterKind(filter)),
            new PanelSpan("  ", PanelLineKind.Normal),
            new PanelSpan("TRACE ", PanelLineKind.Muted),
            new PanelSpan("DEBUG ", PanelLineKind.Debug),
            new PanelSpan("INFO ", PanelLineKind.Success),
            new PanelSpan("WARN ", PanelLineKind.Warning),
            new PanelSpan("ERROR", PanelLineKind.Error));
    }

    private static PanelLineKind FilterKind(PanelLogFilter filter) => filter switch
    {
        PanelLogFilter.Information => PanelLineKind.Success,
        PanelLogFilter.Warning => PanelLineKind.Warning,
        PanelLogFilter.Error => PanelLineKind.Error,
        _ => PanelLineKind.Accent,
    };

    private static string ShortenCategory(string category)
    {
        if (string.IsNullOrEmpty(category))
        {
            return "-";
        }

        int lastDot = category.LastIndexOf('.');
        return lastDot >= 0 && lastDot < category.Length - 1 ? category[(lastDot + 1)..] : category;
    }

    private static List<string> Wrap(string text, int width)
    {
        var lines = new List<string>();
        if (string.IsNullOrEmpty(text))
        {
            return lines;
        }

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
