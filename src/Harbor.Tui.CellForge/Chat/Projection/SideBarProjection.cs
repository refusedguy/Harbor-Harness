using System.Collections.Generic;
using System.Collections.Immutable;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.App.State;
namespace Harbor.Tui.CellForge;

/// <summary>
///     Projects <see cref="HarborUiState"/> session data into a <see cref="SideBarState"/>.
///     The active session's chrome (title, id, model, tokens, cost) populates the
///     top-level sidebar fields; the full session list is attached for the
///     sessions section rendered by <see cref="SideBarView"/>.
/// </summary>
public static class SideBarProjection
{
    /// <summary>
    ///     Projects <see cref="HarborUiState"/> session data into a <see cref="SideBarState"/>
    ///     without a cache. The active session's chrome (title, id, model, tokens,
    ///     cost) populates the top-level sidebar fields; the full session list is
    ///     attached for the sessions section rendered by <see cref="SideBarView"/>.
    /// </summary>
    public static SideBarState ProjectFromStore(HarborUiState state) => Project(state, null);

    /// <summary>
    ///     <see cref="ProjectFromStore(HarborUiState)"/> through a
    ///     <paramref name="cache"/>: the linear active-session scan and the
    ///     session-list array copy are skipped while the fingerprint is unchanged
    ///     (issue #466).
    /// </summary>
    public static SideBarState Project(HarborUiState state, SideBarProjectionCache? cache)
    {
        if (cache is not null && cache.TryGet(state, out SideBarState cached))
        {
            return cached;
        }

        SessionInfo? active = default;
        for (int i = 0; i < state.Chat.Sessions.Length; i++)
        {
            var s = state.Chat.Sessions[i];
            if (s.SessionId == state.Chat.ActiveSessionId)
            {
                active = s;
                break;
            }
        }

        // No ToArray: ImmutableArray<SessionInfo> is already immutable (never
        // mutated in place — the projection cache relies on that too) and it
        // implements IReadOnlyList<SessionInfo>, so handing it over boxes one
        // struct instead of copying N elements on every cache miss.
        IReadOnlyList<SessionInfo>? sessions =
            state.Chat.Sessions.Length == 0 ? null : state.Chat.Sessions;
        List<string>? modifiedFiles = null;
        if (state.Chat.ToolCalls.Length > 0)
        {
            var seenFiles = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < state.Chat.ToolCalls.Length; i++)
            {
                string? file = state.Chat.ToolCalls[i].DiffFilePath;
                if (!string.IsNullOrEmpty(file) && seenFiles.Add(file))
                {
                    modifiedFiles ??= new List<string>();
                    modifiedFiles.Add(file);
                }
            }
        }

        var projected = new SideBarState(
            SessionTitle: active?.Title,
            SessionId: active?.SessionId?.Value,
            Model: string.IsNullOrEmpty(state.Chat.Model) ? null : state.Chat.Model,
            TokensIn: state.Chat.Cost.TokensIn,
            TokensOut: state.Chat.Cost.TokensOut,
            CostUsd: (double)state.Chat.Cost.CostUsd,
            ModifiedFiles: modifiedFiles,
            LspErrors: CountLanguageServer(state.Chat.Diagnostics, DiagnosticIssueSeverity.Error),
            LspWarnings: CountLanguageServer(state.Chat.Diagnostics, DiagnosticIssueSeverity.Warning),
            McpServers: null,
            ActiveSessionId: state.Chat.ActiveSessionId,
            Sessions: sessions,
            Agent: string.IsNullOrEmpty(state.Chat.AgentName) ? null : state.Chat.AgentName,
            MessageCount: state.Chat.Lines.Length,
            TokensCacheRead: state.Chat.Cost.TokensCacheRead,
            TokensCacheWrite: state.Chat.Cost.TokensCacheWrite,
            TraceErrors: CountToolOutput(state.Chat.Diagnostics, errorsOnly: true),
            TraceDebug: CountToolOutput(state.Chat.Diagnostics, errorsOnly: false),
            ContextTokens: state.Chat.Cost.ContextTokens);

        cache?.Store(state, projected);
        return projected;
    }

    /// <summary>
    ///     How many of the core's diagnostics a language server reported at
    ///     <paramref name="severity" />.
    /// </summary>
    /// <remarks>
    ///     Counted over <see cref="DiagnosticIssueSource.LanguageServer" /> rows
    ///     ONLY, and that restriction is the point. The snapshot also carries
    ///     <see cref="DiagnosticIssueSource.ToolOutput" /> rows — issues a
    ///     detector pulled out of a build log — and those are not what a sidebar
    ///     section labelled after the language server means. Counting them here
    ///     would re-fuse the two concepts #674 separated, in the one place where
    ///     the label makes the difference visible. #674 also found this pair
    ///     hardcoded to <c>0</c>: an empty snapshot and a never-connected path
    ///     then drew the same picture, so a wired-but-silent channel was
    ///     indistinguishable from a working one.
    /// </remarks>
    internal static int CountLanguageServer(
        ImmutableArray<DiagnosticIssue> issues,
        DiagnosticIssueSeverity severity)
    {
        var count = 0;
        for (int i = 0; i < issues.Length; i++)
        {
            DiagnosticIssue issue = issues[i];
            if (issue.Source == DiagnosticIssueSource.LanguageServer && issue.Severity == severity)
            {
                count++;
            }
        }

        return count;
    }

    /// <summary>Counts tool-output rows: errors when <paramref name="errorsOnly" />, debug/warnings otherwise.</summary>
    internal static int CountToolOutput(ImmutableArray<DiagnosticIssue> issues, bool errorsOnly)
    {
        var count = 0;
        for (int i = 0; i < issues.Length; i++)
        {
            DiagnosticIssue issue = issues[i];
            if (issue.Source != DiagnosticIssueSource.ToolOutput)
            {
                continue;
            }

            bool error = issue.Severity == DiagnosticIssueSeverity.Error;
            if (errorsOnly == error)
            {
                count++;
            }
        }

        return count;
    }
}
