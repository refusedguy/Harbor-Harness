using System.Text;
using Harbor.Abstractions.Lsp;
using Microsoft.Extensions.Logging;

namespace Harbor.Tools.Builtin;

/// <summary>
///     Formats a bounded, deterministic diagnostics note for the file-writing
///     tools. Best-effort: LSP must never break an edit, write, or patch.
/// </summary>
internal static class LspDiagnosticsFeedback
{
    internal const int MaxDiagnosticsPerFile = 50;

    /// <summary>
    ///     Push the new content and return the formatted note, or "" when no
    ///     service, unsupported file, or no diagnostics.
    /// </summary>
    public static async Task<string> BuildAsync(
        ILspService? lsp,
        string path,
        string content,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        if (lsp is null || !lsp.SupportsFile(path))
        {
            return string.Empty;
        }

        try
        {
            await lsp.NotifyChangeAsync(path, content, cancellationToken).ConfigureAwait(false);
            IReadOnlyList<LspDiagnostic> diagnostics =
                await lsp.GetDiagnosticsAsync(path, cancellationToken).ConfigureAwait(false);
            return diagnostics.Count == 0 ? string.Empty : Format(diagnostics);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LspDiagnosticsFeedbackLog.NoteFailed(logger, ex, path);
            return string.Empty;
        }
    }

    /// <summary>
    ///     Group by file, order by position/severity/source/message, and cap
    ///     each file at <see cref="MaxDiagnosticsPerFile" /> lines.
    /// </summary>
    internal static string Format(IReadOnlyList<LspDiagnostic> diagnostics)
    {
        int errors = 0;
        int warnings = 0;
        var byFile = new SortedDictionary<string, List<LspDiagnostic>>(StringComparer.Ordinal);
        for (int i = 0; i < diagnostics.Count; i++)
        {
            LspDiagnostic diagnostic = diagnostics[i];
            if (diagnostic.Severity == LspSeverity.Error)
            {
                errors++;
            }
            else if (diagnostic.Severity == LspSeverity.Warning)
            {
                warnings++;
            }

            if (!byFile.TryGetValue(diagnostic.FilePath, out List<LspDiagnostic>? list))
            {
                list = [];
                byFile.Add(diagnostic.FilePath, list);
            }

            list.Add(diagnostic);
        }

        var note = new StringBuilder(diagnostics.Count * 64);
        note.Append("\n\nLSP: ").Append(diagnostics.Count).Append(" diagnostic(s) (")
            .Append(errors).Append(" error(s), ").Append(warnings).Append(" warning(s)):");
        foreach (KeyValuePair<string, List<LspDiagnostic>> group in byFile)
        {
            List<LspDiagnostic> list = group.Value;
            list.Sort(Compare);
            int shown = Math.Min(list.Count, MaxDiagnosticsPerFile);
            for (int i = 0; i < shown; i++)
            {
                LspDiagnostic diagnostic = list[i];
                note.Append('\n')
                    .Append(diagnostic.FilePath).Append(':')
                    .Append(diagnostic.Line + 1).Append(':')
                    .Append(diagnostic.Column + 1)
                    .Append(" [").Append(diagnostic.Severity.ToString().ToLowerInvariant()).Append("] ")
                    .Append(diagnostic.Source).Append(' ')
                    .Append(diagnostic.Message);
            }

            if (list.Count > shown)
            {
                note.Append("\n… ").Append(list.Count - shown)
                    .Append(" more diagnostic(s) in ").Append(group.Key)
                    .Append(" — use the lsp tool for details.");
            }
        }

        return note.ToString();
    }

    private static int Compare(LspDiagnostic left, LspDiagnostic right)
    {
        int result = left.Line.CompareTo(right.Line);
        if (result != 0)
        {
            return result;
        }

        result = left.Column.CompareTo(right.Column);
        if (result != 0)
        {
            return result;
        }

        result = left.Severity.CompareTo(right.Severity);
        if (result != 0)
        {
            return result;
        }

        result = string.CompareOrdinal(left.Source, right.Source);
        if (result != 0)
        {
            return result;
        }

        return string.CompareOrdinal(left.Message, right.Message);
    }
}

internal static partial class LspDiagnosticsFeedbackLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Debug, Message = "LSP diagnostics note failed for {Path}")]
    public static partial void NoteFailed(ILogger logger, Exception ex, string path);
}
