using Harbor.Abstractions.Extensions;

namespace Harbor.App.Cli.Commands;

/// <summary>
///     Options for <c>harbor attach</c>.
/// </summary>
/// <param name="SessionId">Attach to this existing daemon session; null creates a new one.</param>
/// <param name="ShowHelp">Print usage instead of attaching.</param>
public sealed record AttachOptions(string? SessionId, bool ShowHelp)
{
    /// <summary>
    ///     Parse attach args.
    /// </summary>
    /// <param name="args">Args after the <c>attach</c> keyword.</param>
    /// <param name="options">The parsed options (null on failure).</param>
    /// <param name="error">Human-readable error on failure.</param>
    /// <returns>True when parsing succeeded.</returns>
    public static bool TryParse(string[] args, out AttachOptions? options, out string? error)
    {
        Ensure.NotNull(args);
        string? sessionId = null;
        var cursor = new CliArgs.Cursor(args);
        while (cursor.HasNext)
        {
            string a = cursor.Next();
            if (a is "--help" or "-h")
            {
                options = new AttachOptions(null, true);
                error = null;
                return true;
            }

            CliArgs.OptionMatch sessionMatch = CliArgs.TrySplitOption(a, "--session", true);
            if (a is "--session" or "-s" || sessionMatch.Matched)
            {
                string? raw = cursor.ReadValue(sessionMatch.InlineValue);
                if (raw is null)
                {
                    options = null;
                    error = "Missing value for --session <id>.";
                    return false;
                }

                sessionId = raw;
                continue;
            }

            if (a.StartsWith("-", StringComparison.Ordinal))
            {
                options = null;
                error = $"Unknown flag: {a}";
                return false;
            }

            options = null;
            error = $"Unexpected argument: {a}";
            return false;
        }

        options = new AttachOptions(sessionId, false);
        error = null;
        return true;
    }

    /// <summary>Print attach usage.</summary>
    /// <param name="output">Where usage goes.</param>
    public static void PrintUsage(TextWriter output)
    {
        Ensure.NotNull(output);
        output.WriteLine("""
                         harbor attach — open the full-screen CellForge REPL against a running daemon.

                         Usage:
                           harbor attach [--session <id>] [--help]

                           --session <id>   attach to an existing daemon session
                           --help           show this help

                         Connects over the existing Harbor IPC client. Without --session,
                         creates a new session on the daemon. Defaults to
                         HARBOR_MODE=ipc-client; an explicit non-IPC mode falls back to
                         the normal in-process REPL. Start a daemon with `harbor serve`
                         or `systemctl --user start harbor.service`.
                         """);
    }
}
