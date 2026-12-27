using System.Text;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Env;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Providers;
using Harbor.Abstractions.Sessions;
using Harbor.Abstractions.Tools;
using Harbor.App.Cli.Commands;
using Harbor.App.Cli.Repl.Commands;
using Harbor.Ipc.Operations;
using Microsoft.Extensions.Logging;
using Harbor.Registries.Providers;
using Harbor.Tools.Builtin;

namespace Harbor.App.Cli.Repl;

/// <summary>
///     Auto-title service (opencode-style, SRP extraction from the REPL runner):
///     sessions born with the default <c>Session yyyy-MM-dd HH:mm</c> stamp get
///     the first user prompt as an instant heuristic title, then a background
///     micro-request asks the model for a real 2-5 word title. The loop is never
///     blocked and never hijacked — the title call bypasses the agent entirely.
///     All collaboration flows through <see cref="ITuiCommandSurface"/>; no service locator.
/// </summary>
internal sealed class SessionTitleService(ITuiCommandSurface host, ILogger logger)
{
    private readonly HashSet<string> _autoTitledSessions = new();

    /// <summary>
    ///     Regenerate the current session's title from the sessions menu
    ///     (issue #2684 S06). Kept here, next to the one-shot auto-title, so
    ///     both paths share the host surface already measured for this file.
    /// </summary>
    public static Task<Result<string>> RegenerateForHostAsync(ITuiCommandSurface host, CancellationToken ct)
    {
        if (host.SessionStore is not { } store)
        {
            return Task.FromResult(Result.Failure<string>("хост без хранилища сессий"));
        }

        return SessionTitleRegenerator.RegenerateAsync(
            store, host.ProviderRegistry, host.SessionModel.Id, ct);
    }

    public async Task MaybeAutoTitleAsync(CancellationToken ct)
    {
        // Deterministic harness escape hatch (PTY E2E): the background AI
        // upgrade races request-order assertions by design, so suites that
        // assert on the mock wire set HARBOR_NO_AUTOTITLE=1.
        if (HarborEnv.Get(HarborEnv.NoAutotitle) == "1")
        {
            return;
        }

        if (!IsDefaultTitle(host.SessionModel.Title) || !_autoTitledSessions.Add(host.SessionModel.Id))
        {
            return;
        }

        if (host.SessionStore is not { } store)
        {
            return;
        }

        var messages = await store.GetMessagesAsync(host.SessionModel.Id, ct).ConfigureAwait(false);
        if (messages.IsFailure)
        {
            _autoTitledSessions.Remove(host.SessionModel.Id);
            return;
        }

        // First non-blank user message. "No such message" is absence, not a
        // failure and not an empty string, so it travels as Maybe<string>.
        Maybe<string> first = messages.Value
            .TryFirst(m => m is UserMessage u && !string.IsNullOrWhiteSpace(u.Content))
            .Map(m => ((UserMessage)m).Content);

        if (first.HasNoValue)
        {
            _autoTitledSessions.Remove(host.SessionModel.Id);
            return;
        }

        string firstPrompt = first.Value;
        await ApplySessionTitleAsync(store, host.SessionModel, HeuristicTitle(firstPrompt), ct).ConfigureAwait(false);

        // The policy builds the naming context from recent user messages; the
        // service only decides when to ask and what to do with the answer.
        // #3414: no manual prompt concatenation here any more.
        var userMessages = new List<string>();
        foreach (var message in messages.Value)
        {
            if (message is UserMessage u)
            {
                userMessages.Add(u.Content);
            }
        }

        // AI upgrade on the pool: full observation inside, the frame loop never waits.
        Session captured = host.SessionModel;
        TaskFireAndForget.Forget(
            Task.Run(() => UpgradeTitleWithAiAsync(captured, userMessages)),
            ex => SessionTitleServiceLog.AiTitleUpgradeTaskFaulted(logger, ex));
    }

    /// <summary>First line of the first prompt, 48 chars max.</summary>
    private static string HeuristicTitle(string firstUserMessage)
    {
        string title = firstUserMessage.Split('\n')[0].Trim();
        return title.Length > 48 ? title[..47] + "…" : title;
    }

    /// <summary>
    ///     Builds the naming request text for a session from its recent user
    ///     messages (issue #3414). The bounded, deterministic context comes
    ///     from <see cref="SessionTitlePolicy.BuildPrompt" />; this service
    ///     only wraps it in the instruction that turns it into a title request.
    ///     Internal for the policy behavior test (InternalsVisibleTo).
    /// </summary>
    internal static string BuildNamingPrompt(IReadOnlyList<string> userMessages)
    {
        string context = SessionTitlePolicy.BuildPrompt(userMessages);
        return "Generate a short chat title (2-5 words) for a conversation that started " +
               "with these user messages. Reply with the title only — no quotes, no punctuation " +
               "around it, same language as the messages:\n" + context;
    }

    /// <summary>Background title summarization: one micro-request, timeout 30 s.</summary>
    private async Task UpgradeTitleWithAiAsync(Session session, IReadOnlyList<string> userMessages)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            if (host.SessionStore is not { } store)
            {
                return;
            }

            var clientResult = host.ProviderRegistry.GetClient(ProviderId.Create(session.ProviderId));
            if (clientResult.IsFailure)
            {
                return;
            }

            string prompt = BuildNamingPrompt(userMessages);
            var request = new LlmRequest(
                Model: session.Model,
                Messages: [LlmUserMessage.Text(prompt)],
                SystemPrompt: "You name chat sessions. Reply with a 2-5 word title only.",
                Tools: []);
            var sb = new StringBuilder();
            await foreach (var evt in clientResult.Value.StreamAsync(request, timeout.Token).ConfigureAwait(false))
            {
                if (evt is TextDeltaEvent td)
                {
                    sb.Append(td.Delta);
                }
            }

            string? title = SanitizeAiTitle(sb.ToString());
            if (title is null)
            {
                return;
            }

            await ApplySessionTitleAsync(store, session, title, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Heuristic title already applied — AI upgrade is best-effort.
            SessionTitleServiceLog.AiTitleUpgradeFailed(logger, ex);
        }
    }

    /// <summary>Sanitize a model-produced title; null when unusable.</summary>
    private static string? SanitizeAiTitle(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        string title = raw.Split('\n')[0].Trim().Trim('"', '\'', '«', '»', '.', '!', ':');
        if (title.Length == 0 || IsDefaultTitle(title))
        {
            return null;
        }

        return title.Length > 48 ? title[..47] + "…" : title;
    }

    /// <summary>Persist a title; refresh the live session + sidebar when current.</summary>
    private async Task ApplySessionTitleAsync(
        ISessionStore store, Session session, string title, CancellationToken ct)
    {
        var updated = session with { Title = title };
        var saved = await store.UpdateAsync(updated, ct).ConfigureAwait(false);
        if (saved.IsFailure)
        {
            return;
        }

        if (session.Id == host.SessionModel.Id)
        {
            host.SessionModel = updated;
            if (host.Screen.Sidebar is { } sidebar)
            {
                sidebar.State = sidebar.State with { SessionTitle = title };
            }

            if (host is CellForgeReplRunner runner)
            {
                runner.ApplySessionTitle();
            }

            host.WakeUp();
        }
    }

    /// <summary>Default stamp from <c>Session.Create</c> (<c>Session yyyy-MM-dd HH:mm</c>).</summary>
    private static bool IsDefaultTitle(string title) =>
        title.Length == 24 && title.StartsWith("Session 2", StringComparison.Ordinal);
}

/// <summary>
///     SG9: BCL <c>[LoggerMessage]</c> delegates for <see cref="SessionTitleService" />.
///     Templates, levels and operands are 1-to-1 with the former <c>LogX</c> calls.
/// </summary>
internal static partial class SessionTitleServiceLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Debug, Message = "AI title upgrade failed")]
    public static partial void AiTitleUpgradeFailed(ILogger logger, Exception ex);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "AI title upgrade task faulted")]
    public static partial void AiTitleUpgradeTaskFaulted(ILogger logger, Exception ex);
}
