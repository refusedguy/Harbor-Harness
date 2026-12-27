namespace Harbor.Ui.App.Composer;

/// <summary>What a submitted composer line is routed to (ADR-088 S7).</summary>
public enum PromptSubmitKind : byte
{
    /// <summary>Blank after trimming; drop the submit.</summary>
    Empty = 0,

    /// <summary><c>!cmd</c> local shell escape (also owns <see cref="PromptSubmitDecision.Payload"/>).</summary>
    LocalShell = 1,

    /// <summary>Busy-time non-slash prompt; enqueue it for idle drain.</summary>
    QueueWhileBusy = 2,

    /// <summary>Busy-time slash line; rejected with the busy notice.</summary>
    BusySlash = 3,

    /// <summary>Idle slash line (full text in <see cref="PromptSubmitDecision.Payload"/>).</summary>
    SlashCommand = 4,

    /// <summary>Idle model prompt (trimmed text).</summary>
    Prompt = 5,
}

/// <summary>Result of classifying one submitted composer line (pure, no I/O).</summary>
public readonly record struct PromptSubmitDecision(PromptSubmitKind Kind, string Text, string Payload);

/// <summary>
///     Pure submit classification extracted from the CLI prompt pipeline
///     (ADR-088 S7): trimmed empty drop, <c>!cmd</c> local shell escape
///     (excluding <c>!=</c>), busy queueing, slash routing and model prompts.
///     The host still owns the actual agent/shell/slash effects.
/// </summary>
public static class PromptSubmitPolicy
{
    /// <summary>Classify raw draft text taken from the composer buffer.</summary>
    public static PromptSubmitDecision Classify(string? draft, bool isBusy)
    {
        string text = (draft ?? string.Empty).Trim();
        if (text.Length == 0)
        {
            return new PromptSubmitDecision(PromptSubmitKind.Empty, string.Empty, string.Empty);
        }

        if (text[0] == '!' && !text.StartsWith("!=", StringComparison.Ordinal))
        {
            return new PromptSubmitDecision(PromptSubmitKind.LocalShell, text, text[1..].Trim());
        }

        if (isBusy)
        {
            return text.StartsWith('/')
                ? new PromptSubmitDecision(PromptSubmitKind.BusySlash, text, text)
                : new PromptSubmitDecision(PromptSubmitKind.QueueWhileBusy, text, text);
        }

        return text.StartsWith('/')
            ? new PromptSubmitDecision(PromptSubmitKind.SlashCommand, text, text)
            : new PromptSubmitDecision(PromptSubmitKind.Prompt, text, text);
    }
}
