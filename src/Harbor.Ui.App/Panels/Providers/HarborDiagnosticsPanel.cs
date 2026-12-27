using Harbor.Ui.App.Projection;
using Harbor.Ui.App.State;
using Harbor.Ui.Framework.State;
using Harbor.Ui.Framework.Panels;
namespace Harbor.Ui.App.Panels;

/// <summary>
///     Cell-native diagnostics panel: transcript errors classified via
///     <see cref="PanelExtractors.CollectDiagnostics(HarborUiState)"/>. Rows are
///     selectable with j/k/PgUp/PgDn, <c>f</c> limits the list to errors, and
///     Enter expands the selected issue's origin, producer and full message.
/// </summary>
public sealed class HarborDiagnosticsPanel : PanelProviderBase
{
    private readonly object _gate = new();
    private readonly PanelCursorState _cursor = new("diagnostics");
    private bool _errorsOnly;
    private bool _details;

    /// <inheritdoc />
    public override string Id => "diagnostics";

    /// <inheritdoc />
    public override string Title => "Diagnostics";

    /// <inheritdoc />
    public override TuiPanelPlacement DefaultPlacement => TuiPanelPlacement.Bottom;

    /// <inheritdoc />
    public override int DefaultSize => 10;

    private protected override IReadOnlyList<PanelLine> Render(PanelContext ctx)
    {
        Harbor.Abstractions.Extensions.Ensure.NotNull(ctx);
        IReadOnlyList<PanelDiagnostic> all = PanelExtractors.CollectDiagnostics(ctx.State);
        bool errorsOnly = ctx.Deps.Store is not null ? ctx.State.Panels.DiagnosticsErrorsOnly : ReadErrorsOnlyFallback();
        bool details = ctx.Deps.Store is not null ? ctx.State.Panels.DiagnosticsDetails : ReadDetailsFallback();

        var visible = new List<PanelDiagnostic>(all.Count);
        int errors = 0;
        int warnings = 0;
        for (int i = 0; i < all.Count; i++)
        {
            PanelDiagnostic diagnostic = all[i];
            if (diagnostic.Severity == PanelDiagnosticSeverity.Error) errors++;
            else warnings++;
            if (!errorsOnly || diagnostic.Severity == PanelDiagnosticSeverity.Error)
            {
                visible.Add(diagnostic);
            }
        }

        string header = all.Count == 0
            ? "Diagnostics (0 issue(s))"
            : $"Diagnostics ({all.Count} issue(s) · {errors} errors · {warnings} warnings{(errorsOnly ? " · errors only" : string.Empty)})";
        var rows = new List<PanelLine>(visible.Count + 12)
        {
            PanelView.Section(header),
            PanelView.Rule(ctx.Width),
        };

        if (all.Count == 0)
        {
            rows.Add(PanelView.Hint("No diagnostics reported."));
            rows.Add(PanelView.Label("Language-server reports and detected tool output land here."));
            return rows;
        }

        if (visible.Count == 0)
        {
            rows.Add(PanelView.Hint("No errors match this filter. Press f to show warnings."));
            rows.Add(PanelView.Hint("j/k move · f filter · Enter details"));
            return rows;
        }

        int cursor = _cursor.Clamped(ctx, visible.Count);
        PanelDiagnostic selected = visible[cursor];
        var detailRows = new List<PanelLine>();
        if (details)
        {
            int detailBudget = Math.Max(1, ctx.Width - 2);
            detailRows.Add(PanelView.Label(
                $"origin: {OriginLabel(selected.Origin)} · producer: {selected.Source} · severity: {selected.Severity}"));
            foreach (string line in Wrap(selected.Message, detailBudget))
            {
                detailRows.Add(PanelView.Value("  " + line));
            }
        }

        int reserved = 3 + detailRows.Count;
        int maxVisible = Math.Max(1, ctx.Height - reserved);
        int start = Math.Max(0, Math.Min(cursor - maxVisible + 1, Math.Max(0, visible.Count - maxVisible)));
        int end = Math.Min(visible.Count, start + maxVisible);
        int messageBudget = Math.Max(1, ctx.Width - 5);
        if (start > 0)
        {
            rows.Add(PanelView.Hint($"↑ {start} more above"));
        }

        for (int i = start; i < end; i++)
        {
            PanelDiagnostic diagnostic = visible[i];
            string icon = diagnostic.Severity == PanelDiagnosticSeverity.Warning ? "▲" : "✗";
            PanelLine line = PanelView.Row($"{icon} {PanelText.Truncate(diagnostic.Message, messageBudget)}", i == cursor);
            if (i != cursor)
            {
                line = line with
                {
                    Kind = diagnostic.Severity == PanelDiagnosticSeverity.Warning
                        ? PanelLineKind.Warning
                        : PanelLineKind.Error,
                };
            }

            rows.Add(line);
        }

        if (end < visible.Count)
        {
            rows.Add(PanelView.Hint($"↓ {visible.Count - end} more below"));
        }

        rows.AddRange(detailRows);
        rows.Add(PanelView.Hint(
            $"origin: {OriginLabel(selected.Origin)} · {selected.Source} · j/k move · f filter · Enter details"));
        return rows;
    }

    /// <inheritdoc />
    public override bool OnKey(UiKey key, PanelContext ctx)
    {
        Harbor.Abstractions.Extensions.Ensure.NotNull(ctx);
        if (key.Mods.IsCommandModifier())
        {
            return false;
        }

        IReadOnlyList<PanelDiagnostic> all = PanelExtractors.CollectDiagnostics(ctx.State);
        bool errorsOnly = ctx.Deps.Store is not null ? ctx.State.Panels.DiagnosticsErrorsOnly : ReadErrorsOnlyFallback();

        var visible = new List<PanelDiagnostic>(all.Count);
        for (int i = 0; i < all.Count; i++)
        {
            if (!errorsOnly || all[i].Severity == PanelDiagnosticSeverity.Error)
            {
                visible.Add(all[i]);
            }
        }

        if (key.Code == UiKeyCode.Char && key.Character is 'f' or 'F')
        {
            if (ctx.Deps.Store is { } filterStore)
            {
                _ = filterStore.Dispatch(new HarborAppMsg.Panels(new PanelsMsg.ToggleDiagnosticsErrorsOnly()));
            }
            else
            {
                lock (_gate)
                {
                    _errorsOnly = !_errorsOnly;
                }
            }

            _cursor.Write(ctx, 0);
            return true;
        }

        if (PanelKeys.IsEnter(key))
        {
            if (ctx.Deps.Store is { } detailStore)
            {
                _ = detailStore.Dispatch(new HarborAppMsg.Panels(new PanelsMsg.ToggleDiagnosticsDetails()));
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

        int page = Math.Max(1, ctx.Height - 5);
        if (PanelKeys.TryMove(key, _cursor.Clamped(ctx, visible.Count), visible.Count, page, out int next))
        {
            _cursor.Write(ctx, next);
            return true;
        }

        return false;
    }

    private bool ReadErrorsOnlyFallback()
    {
        lock (_gate)
        {
            return _errorsOnly;
        }
    }

    private bool ReadDetailsFallback()
    {
        lock (_gate)
        {
            return _details;
        }
    }

    private static string OriginLabel(Harbor.Abstractions.Models.DiagnosticIssueSource origin) => origin switch
    {
        Harbor.Abstractions.Models.DiagnosticIssueSource.LanguageServer => "language server",
        Harbor.Abstractions.Models.DiagnosticIssueSource.ToolOutput => "tool output",
        _ => origin.ToString(),
    };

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
