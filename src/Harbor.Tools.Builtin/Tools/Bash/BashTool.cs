using AutoCtor;
using Harbor.Abstractions.Extensions;
using Microsoft.Extensions.Logging;
namespace Harbor.Tools.Builtin;
/// <summary>
///     Executes shell commands. Captures stdout/stderr/exit code.
/// </summary>
[ToolInfo(
    "bash",
    "Bash",
    "Execute a shell command. Output is captured and returned. Commands run in the current working directory. Use `cwd` to override.",
    Glyph = "$",
    ExecutionMode = ExecutionMode.Sequential,
    PromptSnippet = "bash: Execute shell commands",
    PromptGuidelines = new[]
    {
        "Prefer dedicated tools (read, edit, glob, grep) for file operations",
        "Use `bash` for compilation, testing, git, and other shell tasks",
        "Specify `timeout` for long-running commands (default: 30s)",
        "Use $HARBOR_GIT_BASE instead of hard-coding main/master as a git diff/log base"
    })]
[AutoConstruct]
[ToolSchema]
[ToolParam("command", "string", Description = "Shell command to execute", Required = true)]
[ToolParam("cwd", "string", Description = "Working directory (default: current)")]
[ToolParam("timeout", "integer", Description = "Timeout in seconds (default: 30, max: 600)")]
[ToolParam("env", "object", Description = "Additional environment variables")]
public sealed partial class BashTool : ITool
{
    // #1590 (Proxy): the tool no longer touches `System.Diagnostics.Process`
    // directly — process creation, pipe drain and tree-kill live behind
    // IProcessProxy (SystemProcessProxy in production, a scripted fake in
    // tests). Declared before _logger so the generated ctor reads
    // (proxy, logger) in field order.
    private readonly IProcessProxy _processes;
    private readonly ILogger<BashTool> _logger;

    // #3387: the receipt writer for completed commands. A delegate, not
    // ICommandReceiptStore, because this assembly is Infrastructure and may
    // not reference Harbor.AgentRuntime, which owns that contract. The
    // composition root binds it to the ICommandReceiptStore singleton. A
    // get/set property (not a readonly field) is deliberate: AutoCtor's
    // generated ctor takes only eligible readonly fields and init-only
    // properties, so every existing two-argument constructor call stays valid
    // and the tool's observable output is unchanged when no store is wired.
    public Func<string, string, string, DateTimeOffset, CancellationToken, Task>? ReceiptWriter { get; set; }

    // #3401: the shell-visible name an agent uses in place of a guessed
    // main/master. Resolved from the repository's refs before the command runs.
    private const string GitBaseVariable = "HARBOR_GIT_BASE";

    // #3182: status output is throttled so a chatty command's stdout cannot
    // trigger one progress publish per line.
    private const int ProgressReportIntervalMs = 1000;

    /// <inheritdoc />
    public ToolSafetyProfile SafetyProfile => ToolSafetyProfile.Command();

    public Result ValidateArguments(JsonElement args) =>
        JsonArgValidator.RequiredNonBlankString(
            args, "command", "Missing required argument 'command'.", "'command' cannot be empty.");

    public async Task<ToolResult> ExecuteAsync(
        JsonElement args,
        ToolContext context,
        CancellationToken cancellationToken = default)
    {
        string command = JsonArgs.GetString(args, "command")!;
        string? cwd = JsonArgs.GetString(args, "cwd");
        // #3389: the requested timeout, its bounds and the fallback all live
        // in CommandTimeoutResolver now. The old inline default plus range
        // clamp encoded the same policy a second time; Resolve is the single
        // authority and this call is its real product consumer (not just the
        // resolver's unit tests).
        int timeout = CommandTimeoutResolver.Resolve(JsonArgs.GetInt(args, "timeout"));
        var env = args.TryGetProperty("env", out var e) && e.ValueKind == JsonValueKind.Object
            ? e.EnumerateObject().ToDictionary(
                p => p.Name,
                // GetString() would throw for non-string JSON kinds; fall back
                // to the raw token ("123", "true") instead of crashing.
                p => p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() ?? "" : p.Value.GetRawText())
            : null;

        // #3112: validate and fold explicit per-call overrides through the
        // shared environment aggregator before any process is built.
        Dictionary<string, string>? effectiveEnv = null;
        if (env is not null)
        {
            Result<IReadOnlyDictionary<string, string>> aggregated =
                ShellEnvironmentAggregator.Aggregate(null, env);
            if (aggregated.IsFailure)
                return ToolResult.Error(aggregated.Error);
            effectiveEnv = new Dictionary<string, string>(aggregated.Value, StringComparer.Ordinal);
        }

        // #3112: parse proposed git branch/commit text through the shared
        // pure normalizers before launching the shell.
        Result<string> normalizedCommand = NormalizeGitCommand(command);
        if (normalizedCommand.IsFailure)
            return ToolResult.Error(normalizedCommand.Error);
        command = normalizedCommand.Value;

        // S2 (#376): an explicit `cwd` wins; otherwise the context working
        // directory (the isolated worktree for sub-agent runs), else the
        // process directory. A missing effective directory fails closed.
        string baseDir = !string.IsNullOrWhiteSpace(context.WorkingDirectory)
            ? context.WorkingDirectory!
            : Environment.CurrentDirectory;
        if (cwd is not null && !Directory.Exists(cwd))
            return ToolResult.Error($"Working directory does not exist: '{cwd}'.");
        if (cwd is null && !Directory.Exists(baseDir))
            return ToolResult.Error($"Working directory does not exist: '{baseDir}'.");

        // #3401: resolve the base branch from the repository refs when the
        // command asks for it. The command text is NOT rewritten, so the
        // permission gate still sees exactly the string the caller approved;
        // only the child's environment gains the detected value.
        if (command.Contains(GitBaseVariable, StringComparison.Ordinal))
        {
            Result<string> detected = await ResolveGitBaseAsync(cwd ?? baseDir, cancellationToken)
                .ConfigureAwait(false);
            if (detected.IsFailure)
                return ToolResult.Error(detected.Error);
            effectiveEnv ??= new Dictionary<string, string>(StringComparer.Ordinal);
            effectiveEnv[GitBaseVariable] = detected.Value;
        }

        var spec = new ProcessSpec
        {
            FileName = GetShell(),
            Arguments = OperatingSystem.IsWindows() ? ["/c", command] : ["-c", command],
            WorkingDirectory = cwd ?? baseDir,
            Environment = effectiveEnv
        };

        // §PERF-006 (RESOLVED): stdout/stderr are accumulated in two StringBuilders
        // rented from StringBuilderPool (no per-call allocation), and each is capped
        // at MaxOutputChars so a runaway `find /` or `cat huge.log` can't OOM the
        // process. Once the cap is hit, further lines are silently dropped (the
        // dropped-bytes counter is kept for diagnostic logging) — partial output is
        // strictly better than crashing the agent. Append('\n') is used instead of
        // AppendLine() to keep the separator platform-independent (the rendered
        // transcript already normalises line endings).
        // #1590: process creation went through the Proxy seam. The seam
        // preserves the tool's exact failure messages, the subscribe-before-Begin
        // ordering (BCL buffers lines until BeginReading) and the detach-in-finally
        // discipline (use-after-return on the pooled builders).
        Result<IProcessHandle> started = _processes.Start(spec);
        if (started.IsFailure)
            return ToolResult.Error(started.Error);
        using var process = started.Value;
        const int MaxOutputChars = 100_000;
        using var stdout = StringBuilderPool.Rent(4096);
        using var stderr = StringBuilderPool.Rent(1024);
        long stdoutDropped = 0;
        long stderrDropped = 0;
        // End-of-stream sentinels: the async output callbacks can still fire
        // AFTER WaitForExitAsync returns (and after a kill). Every code path
        // below drains both sentinels (bounded 2s, non-fatal on timeout) and
        // detaches the handlers in the finally before the pooled builders are
        // read or returned, so no late callback can write into a returned slot.
        var stdoutEof = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stderrEof = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(timeout));

        string? latestProgressLine = null;
        using var progressCts = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
        Task progressTask = ReportProgressLoopAsync(
            context, timeout, () => latestProgressLine, progressCts.Token);

        try
        {
        BashToolLog.Executing(_logger, command, timeout);

        process.StdoutLine += OnStdout;
        process.StderrLine += OnStderr;

        // After a successful Start the handle is live; lines are buffered by
        // the BCL until BeginReading, so attaching the callbacks just above
        // (before the readers begin) cannot miss early output.
        process.BeginReading();

        // Bounded drain: wait for the reader callbacks to signal end-of-stream
        // so the builders are quiescent before they are read or returned.
        // #53 audit: a drain timeout no longer propagates — throwing out of
        // here would dispose the pooled builders while callbacks may still be
        // in flight (use-after-return). Handlers are detached in the finally
        // below regardless of outcome.
        async Task DrainAsync()
        {
            try
            {
                await Task.WhenAll(stdoutEof.Task, stderrEof.Task)
                    .WaitAsync(TimeSpan.FromSeconds(2), CancellationToken.None).ConfigureAwait(false);
            }
            catch (TimeoutException ex)
            {
                BashToolLog.OutputDrainTimeout(_logger, ex);
            }
        }

        try
        {
            await process.WaitForExitAsync(cts.Token).ConfigureAwait(false);
            await DrainAsync().ConfigureAwait(false);
        }
        catch (OperationCanceledException ex)
        {
            if (!process.HasExited)
            {
                // ROP-A Z1 п.14: kill semantics live in one shared helper.
                process.KillTree();
                bool timedOut = !cancellationToken.IsCancellationRequested;
                await DrainAsync().ConfigureAwait(false);
                if (timedOut)
                {
                    BashToolLog.CommandTimedOut(_logger, ex, timeout);
                    await RecordReceiptAsync().ConfigureAwait(false);
                    return ToolResult.Error(
                        $"Command timed out after {timeout}s and was killed.\nStdout so far:\n{stdout}\nStderr:\n{stderr}");
                }

                BashToolLog.CommandCancelled(_logger, ex);
                await RecordReceiptAsync().ConfigureAwait(false);
                return ToolResult.Error(
                    $"Command was cancelled.\nStdout so far:\n{stdout}\nStderr:\n{stderr}");
            }
        }
        finally
        {
            // Detach BEFORE the pooled builders are read or returned, so no
            // late process callback can append into a recycled builder.
            process.StdoutLine -= OnStdout;
            process.StderrLine -= OnStderr;
            process.CancelReading();
        }

        // §PERF-006 (tail): the composed transcript was the last per-call
        // `new StringBuilder()` in this method — rented now. Safe: built
        // synchronously after the drain+detach in the finally above, so no
        // process callback can touch it; read into the ToolResult string
        // before the `using` returns it.
        using var output = StringBuilderPool.Rent(8192);
        if (stdout.Builder.Length > 0) output.Builder.Append(stdout.Builder).Append('\n');
        if (stderr.Builder.Length > 0) output.Builder.Append("[stderr]\n").Append(stderr.Builder).Append('\n');
        output.Builder.Append("[exit code: ").Append(process.ExitCode).Append(']').Append('\n');
        if (stdoutDropped > 0 || stderrDropped > 0)
        {
            // Surface truncation to the model, not just to the logs — the
            // agent must be able to tell that output was incomplete.
            output.Builder.Append("[output truncated: ").Append(stdoutDropped + stderrDropped)
                .Append(" chars dropped (cap=").Append(MaxOutputChars).Append(")]\n");
            BashToolLog.OutputTruncated(_logger, stdoutDropped, stderrDropped, MaxOutputChars);
        }

        BashToolLog.CommandCompleted(_logger, process.ExitCode);

        if (output.Builder.Length > 50_000)
        {
            // #1587: the tail note comes from the unified output-limit seam; its
            // own leading newline is the separator (the cut can land mid-line),
            // so the total stays exactly the hard cut (asserted by the Proxy tests).
            string hardCutNote = ToolOutputLimit.TruncationNote(50_000, "chars");
            output.Builder.Length = 50_000 - hardCutNote.Length;
            output.Builder.Append(hardCutNote);
        }

        bool isError = process.ExitCode != 0;
        var result = isError
            ? ToolResult.Error(output.ToString(), new { exitCode = process.ExitCode })
            : ToolResult.Success(output.ToString(), new { exitCode = process.ExitCode });
        // #3387: the process has exited and the output has been read, so this
        // is the point where a receipt can be recorded. A failed exit code is
        // still a completed command, so it gets a receipt too.
        await RecordReceiptAsync().ConfigureAwait(false);
        return result;
        }
        finally
        {
            progressCts.Cancel();
            await progressTask.ConfigureAwait(false);
        }

        // #3387: a receipt is a side-car observation, not part of the tool's
        // answer. It never changes the result (or a golden frame): a store
        // that refuses the write is logged and swallowed. Cancellation is
        // deliberately not forwarded — a killed command still gets its one
        // receipt, and a replay must still see it as a duplicate.
        async Task RecordReceiptAsync()
        {
            if (ReceiptWriter is null) return;
            try
            {
                await ReceiptWriter(
                    NonBlank(context.CallId, command),
                    NonBlank(context.SessionId, "bash"),
                    NonBlank(context.MessageId, context.CallId ?? command),
                    DateTimeOffset.UtcNow,
                    CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                BashToolLog.ReceiptWriteFailed(_logger, ex);
            }
        }

        static string NonBlank(string? value, string fallback) =>
            string.IsNullOrWhiteSpace(value) ? fallback : value!;

        // #53 audit: named locals (not inline lambdas) so they can be
        // detached in the finally above. The async output callbacks can still
        // fire AFTER WaitForExitAsync returns, after a kill, or after the 2s
        // drain gives up — without detach, a late callback would append into
        // a pooled builder already returned to StringBuilderPool
        // (use-after-return corrupting another renter's buffer).
        void OnStdout(object? _, ProcessLineEventArgs e)
        {
            if (e.Line is null)
            {
                stdoutEof.TrySetResult();
                return;
            }
            latestProgressLine = e.Line;
            if (stdout.Builder.Length >= MaxOutputChars)
            {
                stdoutDropped += e.Line.Length + 1;
                return;
            }
            stdout.Builder.Append(e.Line).Append('\n');
        }

        void OnStderr(object? _, ProcessLineEventArgs e)
        {
            if (e.Line is null)
            {
                stderrEof.TrySetResult();
                return;
            }
            if (stderr.Builder.Length >= MaxOutputChars)
            {
                stderrDropped += e.Line.Length + 1;
                return;
            }
            stderr.Builder.Append(e.Line).Append('\n');
        }
    }

    /// <summary>
    ///     #3182: reports tool progress through the existing
    ///     <see cref="ToolContext.ReportProgress" /> seam. The first pass reports
    ///     that the command is running (so even a long silent command is
    ///     visible); later passes at most once per interval report the latest
    ///     stdout line. Cancellation ends the pump without touching the result.
    /// </summary>
    private async Task ReportProgressLoopAsync(
        ToolContext context,
        int timeout,
        Func<string?> readLatestLine,
        CancellationToken ct)
    {
        string? lastLine = null;
        bool reportedInitial = false;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                string? line = readLatestLine();
                if (!reportedInitial || !string.Equals(line, lastLine, StringComparison.Ordinal))
                {
                    string status = string.IsNullOrWhiteSpace(line)
                        ? $"Running command (timeout {timeout}s)…"
                        : $"Running: {SummarizeProgressLine(line)}";
                    lastLine = line;
                    reportedInitial = true;
                    await context.ReportProgress(new ToolProgressUpdate(status), ct).ConfigureAwait(false);
                }

                await Task.Delay(ProgressReportIntervalMs, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Normal end of the progress pump.
        }
        catch (Exception ex)
        {
            BashToolLog.ProgressReportFailed(_logger, ex);
        }
    }

    private static string SummarizeProgressLine(string line)
    {
        string trimmed = line.Trim();
        return trimmed.Length <= 160 ? trimmed : trimmed[..159] + "…";
    }

    /// <summary>
    ///     #3401: queries the repository refs through the same process seam as
    ///     the command itself and picks the base branch with
    ///     <see cref="GitBaseDetector" />. <c>trunk</c> joins the detector's
    ///     default candidates after them, so a trunk-only repo is recognised
    ///     without demoting main/master/develop.
    /// </summary>
    private async Task<Result<string>> ResolveGitBaseAsync(string repoDir, CancellationToken cancellationToken)
    {
        var spec = new ProcessSpec
        {
            FileName = "git",
            Arguments = ["for-each-ref", "--format=%(refname:short)", "refs/heads", "refs/remotes"],
            WorkingDirectory = repoDir
        };

        Result<IProcessHandle> started = _processes.Start(spec);
        if (!started.IsSuccess) return started.ConvertFailure<string>();
        using var process = started.Value;

        var refs = new List<string>();
        var eof = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        process.StdoutLine += OnRefLine;

        try
        {
            // Subscribe before BeginReading: the proxy buffers lines until the
            // readers start, and a late subscriber could miss the first ref.
            process.BeginReading();
            using var queryCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            queryCts.CancelAfter(TimeSpan.FromSeconds(10));
            await process.WaitForExitAsync(queryCts.Token).ConfigureAwait(false);
            await eof.Task.WaitAsync(TimeSpan.FromSeconds(2), CancellationToken.None).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return Result.Failure<string>("Git base detection was cancelled or timed out.");
        }
        catch (TimeoutException)
        {
            return Result.Failure<string>("Git base detection timed out waiting for the ref query output.");
        }
        finally
        {
            process.StdoutLine -= OnRefLine;
            process.CancelReading();
        }

        if (process.ExitCode != 0)
            return Result.Failure<string>(
                $"Git base detection failed: 'git for-each-ref' exited with {process.ExitCode}.");

        string? baseBranch = GitBaseDetector.Detect(
            refs, GitBaseDetector.DefaultCandidates.Concat(new[] { "trunk" }));
        return baseBranch is null
            ? Result.Failure<string>("Git base detection failed: no default base branch found in repository refs.")
            : Result.Success(baseBranch);

        void OnRefLine(object? _, ProcessLineEventArgs e)
        {
            if (e.Line is null) eof.TrySetResult();
            else refs.Add(e.Line.Trim());
        }
    }

    /// <summary>
    ///     #3112: normalizes a simple <c>git branch &lt;name&gt;</c> or
    ///     <c>git commit -m &lt;message&gt;</c> command through the pure
    ///     <see cref="BranchNameGenerator" /> / <see cref="ConventionalCommitMessage" />
    ///     helpers. Complex or unrelated commands pass through untouched.
    /// </summary>
    private static Result<string> NormalizeGitCommand(string command)
    {
        if (!TryTokenizeSimpleCommand(command, out List<string> tokens)
            || tokens.Count < 2
            || !string.Equals(tokens[0], "git", StringComparison.Ordinal))
        {
            return Result.Success(command);
        }

        if (string.Equals(tokens[1], "branch", StringComparison.Ordinal))
        {
            if (tokens.Count != 3 || IsGitFlagToken(tokens[2]))
                return Result.Success(command);

            string proposed = tokens[2];
            if (IsValidGitBranchName(proposed))
                return Result.Success(command);

            string? slug = BranchNameGenerator.Parse(proposed);
            return slug is null
                ? Result.Failure<string>($"Invalid git branch name '{proposed}'.")
                : Result.Success("git branch " + slug);
        }

        if (string.Equals(tokens[1], "commit", StringComparison.Ordinal))
        {
            if (tokens.Count != 4 || tokens[2] != "-m")
                return Result.Success(command);

            string proposed = tokens[3];
            ConventionalCommitMessage? parsed = ConventionalCommitMessage.Parse(proposed);
            if (parsed is null)
            {
                return Result.Failure<string>(
                    "Commit message must follow Conventional Commits (type(scope): description).");
            }

            return Result.Success("git commit -m " + QuoteForShell(parsed.ToString()));
        }

        return Result.Success(command);
    }

    /// <summary>True for a git option token such as <c>-a</c> or <c>--list</c>.</summary>
    private static bool IsGitFlagToken(string token)
    {
        if (token.Length < 2 || token[0] != '-')
            return false;
        int index = token.Length > 2 && token[1] == '-' ? 2 : 1;
        return index < token.Length && char.IsAsciiLetter(token[index]);
    }

    /// <summary>True when the text is already a safe git ref name that should not be rewritten.</summary>
    private static bool IsValidGitBranchName(string name)
    {
        if (name.Length == 0
            || string.Equals(name, "HEAD", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith('-')
            || name.StartsWith('.')
            || name.EndsWith('.')
            || name.EndsWith('/')
            || name.Contains("..", StringComparison.Ordinal)
            || name.Contains("//", StringComparison.Ordinal)
            || name.Contains("@{", StringComparison.Ordinal))
        {
            return false;
        }

        foreach (char c in name)
        {
            if (char.IsWhiteSpace(c) || char.IsControl(c)
                || c is '~' or '^' or ':' or '?' or '*' or '[' or '\\' || c == '\u007F')
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    ///     Splits a simple shell command into unquoted words; rejects scripts
    ///     with shell operators, expansions or unbalanced quotes so they pass
    ///     through untouched instead of being rewritten.
    /// </summary>
    private static bool TryTokenizeSimpleCommand(string command, out List<string> tokens)
    {
        tokens = new List<string>();
        var current = new System.Text.StringBuilder();
        char quote = '\0';
        bool hasToken = false;

        for (int i = 0; i < command.Length; i++)
        {
            char c = command[i];
            if (quote != '\0')
            {
                if (c == quote)
                {
                    quote = '\0';
                }
                else if (c == '\\' && quote == '"' && i + 1 < command.Length)
                {
                    current.Append(command[++i]);
                }
                else
                {
                    current.Append(c);
                }
                hasToken = true;
                continue;
            }

            if (c is '\'' or '"')
            {
                quote = c;
                hasToken = true;
                continue;
            }

            if (c == '\\' && i + 1 < command.Length)
            {
                current.Append(command[++i]);
                hasToken = true;
                continue;
            }

            if (char.IsWhiteSpace(c))
            {
                if (hasToken)
                {
                    tokens.Add(current.ToString());
                    current.Clear();
                    hasToken = false;
                }
                continue;
            }

            if (c is ';' or '&' or '|' or '>' or '<' or '$' or '`' or '(' or ')' or '{' or '}'
                or '*' or '?' or '[' or ']' or '~')
            {
                return false;
            }

            current.Append(c);
            hasToken = true;
        }

        if (quote != '\0')
            return false;
        if (hasToken)
            tokens.Add(current.ToString());
        return true;
    }

    private static string QuoteForShell(string text)
    {
        if (OperatingSystem.IsWindows())
        {
            return "\"" + text.Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
        }

        return "'" + text.Replace("'", "'\\''", StringComparison.Ordinal) + "'";
    }

    private static string GetShell() =>
        OperatingSystem.IsWindows() ? "cmd.exe" : "/bin/bash";
}

/// <summary>
///     SG1: BCL <c>[LoggerMessage]</c> delegates for <see cref="BashTool" />.
///     Templates, levels and operands are 1-to-1 with the former <c>LogX</c> calls.
/// </summary>
internal static partial class BashToolLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Debug, Message = "Executing: {Command} (timeout: {Timeout}s)")]
    public static partial void Executing(ILogger logger, string command, int timeout);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "Timed out waiting for process output drains; continuing with output so far")]
    public static partial void OutputDrainTimeout(ILogger logger, Exception ex);

    [LoggerMessage(EventId = 3, Level = LogLevel.Warning, Message = "Command timed out after {Timeout}s")]
    public static partial void CommandTimedOut(ILogger logger, Exception ex, int timeout);

    [LoggerMessage(EventId = 4, Level = LogLevel.Information, Message = "Command cancelled before completion")]
    public static partial void CommandCancelled(ILogger logger, Exception ex);

    [LoggerMessage(EventId = 5, Level = LogLevel.Warning, Message = "Bash output truncated: stdout dropped {StdoutDropped} chars, stderr dropped {StderrDropped} chars (cap={Cap})")]
    public static partial void OutputTruncated(ILogger logger, long stdoutDropped, long stderrDropped, int cap);

    [LoggerMessage(EventId = 6, Level = LogLevel.Information, Message = "Command completed: exit={ExitCode}")]
    public static partial void CommandCompleted(ILogger logger, int exitCode);

    [LoggerMessage(EventId = 7, Level = LogLevel.Warning, Message = "Could not record the command receipt for a completed bash command")]
    public static partial void ReceiptWriteFailed(ILogger logger, Exception ex);

    [LoggerMessage(EventId = 8, Level = LogLevel.Warning, Message = "Bash progress report failed; command continues")]
    public static partial void ProgressReportFailed(ILogger logger, Exception ex);
}
