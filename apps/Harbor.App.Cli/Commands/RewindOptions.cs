using CSharpFunctionalExtensions;
using Harbor.Abstractions.Extensions;

namespace Harbor.App.Cli.Commands;

/// <summary>
///     Which surface of <c>harbor sessions rewind</c> the caller asked for.
/// </summary>
public enum RewindMode
{
    /// <summary>Rewind messages — the existing <c>sessions rewind</c> behaviour.</summary>
    Messages,

    /// <summary>Restore only the files a checkpoint recorded as touched (#2659, U07).</summary>
    Files,

    /// <summary>Rewind messages and restore touched files in one pass (#2659, U08).</summary>
    Both
}

/// <summary>
///     Parsed arguments of <c>harbor sessions rewind</c>. A mode flag selects
///     the surface to rewind: <c>--files</c> restores only the paths recorded
///     as touched at the checkpoint, leaving the rest of the workspace and any
///     user edits made after it alone; <c>--messages</c> rewinds only the
///     messages; <c>--both</c> does both. Without a flag the command keeps its
///     existing message-rewind behaviour.
/// </summary>
/// <remarks>
///     The parser is the one CLI surface of #2659: the file mode restores the
///     touched-path journal written by the write-tool decorator (#3107/#3108),
///     while the message modes keep the checkpoint rewind path. The mode flags
///     are mutually exclusive; with no flag the command keeps its existing
///     message-rewind behaviour.
/// </remarks>
/// <param name="Mode">The rewind surface to run.</param>
/// <param name="SessionId">Session whose checkpoint or file journal is being rewound.</param>
/// <param name="CheckpointId">Checkpoint that carries the rewind target; empty in files-only mode.</param>
/// <param name="ShowHelp">Print usage instead of running a rewind.</param>
/// <param name="Path">Optional workspace-relative path filter for file restore.</param>
public sealed record RewindOptions(
    RewindMode Mode,
    string SessionId,
    string CheckpointId,
    bool ShowHelp,
    string? Path = null)
{
    /// <summary>True when <c>--files</c> was passed.</summary>
    public bool IsFiles => Mode == RewindMode.Files;

    /// <summary>True when no mode flag or <c>--messages</c> was passed.</summary>
    public bool IsMessages => Mode == RewindMode.Messages;

    /// <summary>True when <c>--both</c> was passed.</summary>
    public bool IsBoth => Mode == RewindMode.Both;

    /// <summary>
    ///     Parse the args that follow <c>sessions rewind</c>. Positional args are
    ///     <c>&lt;session-id&gt; [&lt;checkpoint-id&gt;]</c> in either order relative
    ///     to flags; a single mode flag (<c>--files</c>, <c>--messages</c> or
    ///     <c>--both</c>) may appear anywhere before, between or after them. The
    ///     checkpoint id is optional only for <c>--files</c>; <c>--path &lt;p&gt;</c>
    ///     filters the file restore to one workspace-relative path.
    /// </summary>
    /// <param name="args">Args after the <c>rewind</c> keyword.</param>
    /// <returns>The parsed options, or a failure carrying the diagnostic.</returns>
    public static Result<RewindOptions> Parse(string[] args)
    {
        Ensure.NotNull(args);

        string? modeFlag = null;
        string? pathFilter = null;
        var positional = new List<string>(2);
        var cursor = new CliArgs.Cursor(args);
        while (cursor.HasNext)
        {
            string a = cursor.Next();
            if (a is "--help" or "-h")
                return Result.Success(new RewindOptions(RewindMode.Messages, string.Empty, string.Empty, true));

            if (a == "--path")
            {
                if (pathFilter is not null)
                    return Result.Failure<RewindOptions>("Duplicate --path flag.");
                if (!cursor.HasNext)
                    return Result.Failure<RewindOptions>("Missing value for --path.");
                string value = cursor.Next();
                if (string.IsNullOrWhiteSpace(value))
                    return Result.Failure<RewindOptions>("--path must be non-empty.");
                pathFilter = value;
                continue;
            }

            if (a is "--files" or "--messages" or "--both")
            {
                if (modeFlag is not null)
                    return Result.Failure<RewindOptions>(modeFlag == a
                        ? $"Duplicate {a} flag."
                        : $"Conflicting rewind modes: {modeFlag} and {a} cannot be combined.");
                modeFlag = a;
                continue;
            }

            if (a.StartsWith('-'))
                return Result.Failure<RewindOptions>($"Unknown flag: {a}");

            positional.Add(a);
        }

        RewindMode mode = modeFlag switch
        {
            "--files" => RewindMode.Files,
            "--messages" => RewindMode.Messages,
            "--both" => RewindMode.Both,
            _ => RewindMode.Messages
        };

        if (positional.Count == 0)
            return Result.Failure<RewindOptions>("Missing <session-id> and <checkpoint-id>.");

        if (mode == RewindMode.Files)
        {
            if (positional.Count > 2)
                return Result.Failure<RewindOptions>($"Unexpected argument: {positional[2]}");
            if (string.IsNullOrWhiteSpace(positional[0]))
                return Result.Failure<RewindOptions>("<session-id> and <checkpoint-id> must be non-empty.");
            string checkpoint = positional.Count > 1 ? positional[1] : string.Empty;
            if (positional.Count > 1 && string.IsNullOrWhiteSpace(checkpoint))
                return Result.Failure<RewindOptions>("<session-id> and <checkpoint-id> must be non-empty.");
            return Result.Success(new RewindOptions(mode, positional[0], checkpoint, false, pathFilter));
        }

        if (positional.Count < 2)
        {
            return Result.Failure<RewindOptions>(positional.Count == 0
                ? "Missing <session-id> and <checkpoint-id>."
                : "Missing <checkpoint-id>.");
        }

        if (positional.Count > 2)
            return Result.Failure<RewindOptions>($"Unexpected argument: {positional[2]}");

        if (string.IsNullOrWhiteSpace(positional[0]) || string.IsNullOrWhiteSpace(positional[1]))
            return Result.Failure<RewindOptions>("<session-id> and <checkpoint-id> must be non-empty.");

        return Result.Success(new RewindOptions(
            mode,
            positional[0],
            positional[1],
            false,
            pathFilter));
    }

    /// <summary>Print rewind usage.</summary>
    /// <param name="output">Where usage goes.</param>
    public static void PrintUsage(TextWriter output)
    {
        Ensure.NotNull(output);
        output.WriteLine("""
                         harbor sessions rewind <session-id> [<checkpoint-id>] [--files | --messages | --both] [--path <path>] [--help]

                           <session-id>    session whose checkpoint or file journal is rewound
                           <checkpoint-id> checkpoint that carries the rewind target
                                           (required for --messages/--both; optional for --files)
                           --files         restore only the paths recorded as touched at the
                                           checkpoint; leave the rest of the workspace and any
                                           user edits made after it untouched
                           --messages      rewind only the messages (the default when no mode
                                           flag is given)
                           --both          rewind the messages and restore the touched paths
                           --path <path>   restrict --files restore to one workspace-relative path
                           --help          show this help

                         The mode flags are mutually exclusive. With no mode flag this
                         command keeps its existing message-rewind behaviour.
                         """);
    }
}
