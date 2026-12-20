using System.Text;
using Harbor.Abstractions.Extensions;
using Harbor.Abstractions.Lsp;
using Microsoft.Extensions.Logging;
using Result = CSharpFunctionalExtensions.Result;

namespace Harbor.Tools.Builtin;
/// <summary>
///     Applies a unified-diff patch to a single file. Validates context lines match before
///     applying; writes to a temp file and renames atomically. Returns a compact preview of
///     what changed.
/// </summary>
[ToolInfo(
    "patch",
    "Patch",
    "Apply a unified-diff patch to a file. Context lines must match exactly. Atomic: writes a temp file then renames. Returns a compact preview of changes.",
    Glyph = "⌥",
    ExecutionMode = ExecutionMode.Sequential,
    PromptSnippet = "patch: Apply a unified-diff patch to a file",
    PromptGuidelines = new[]
    {
        "Use `patch` for multi-line or multi-hunk edits produced by `git diff` or similar",
        "For single-token changes prefer `edit` (faster, simpler)",
        "Patch must include 3 lines of context around each change (unified diff convention)",
        "Hunks with mismatched context are rejected — the file is left untouched"
    })]
[ToolSchema]
[ToolParam("path", "string", Description = "File to patch", Required = true)]
[ToolParam("patch", "string", Description = "Unified diff (one or more hunks starting with @@ ... @@)", Required = true)]
public sealed partial class PatchTool : ITool
{
    private const int MaxFileChars = 5_000_000;
    private const int MaxPatchLines = 5000;
    private const int MaxDiffPreviewLines = 80;

    private readonly ILogger<PatchTool> _logger;

    /// <summary>Language server used for the diagnostics note; null when the host wired no LSP.</summary>
    private readonly ILspService? _lsp;

    /// <summary>Construct a patch tool, optionally with a language server.</summary>
    /// <param name="logger">Logger for diagnostics.</param>
    /// <param name="lsp">Optional language server for post-patch diagnostics.</param>
    public PatchTool(ILogger<PatchTool> logger, ILspService? lsp = null)
    {
        _logger = logger;
        _lsp = lsp;
    }

    /// <inheritdoc />
    public ToolSafetyProfile SafetyProfile => ToolSafetyProfile.Path();

    /// <inheritdoc />
    public Result ValidateArguments(JsonElement args)
    {
        Result path = JsonArgValidator.RequiredPath(args);
        if (path.IsFailure)
            return path;

        return JsonArgValidator.RequiredString(args, "patch", "Missing or empty 'patch'.");
    }

    /// <inheritdoc />
    public async Task<ToolResult> ExecuteAsync(
        JsonElement args,
        ToolContext context,
        CancellationToken cancellationToken = default)
    {
        string rawPath = args.GetProperty("path").GetString()!;
        string patch = args.GetProperty("patch").GetString()!;

        if (SymlinkGuard.ContainsTraversalSegments(rawPath))
            return ToolResult.Error(
                "Path traversal ('..') is not allowed; provide a direct path without '..' segments.");

        // S2 (#376): relative paths resolve against the context working
        // directory (the isolated worktree for sub-agent runs).
        string baseDir = !string.IsNullOrWhiteSpace(context.WorkingDirectory)
            ? context.WorkingDirectory!
            : Environment.CurrentDirectory;
        var resolvedPath = ToolPaths.ResolveAgainst(baseDir, rawPath);
        if (resolvedPath.IsFailure)
            return ToolResult.Error(resolvedPath.Error);
        string path = resolvedPath.Value;

        var symlinkCheck = SymlinkGuard.Check(path, baseDir);
        if (symlinkCheck.IsFailure)
            return ToolResult.Error(symlinkCheck.Error);

        // ROP-A Z1 п.3: the six sequential guards became one named railway —
        // a single failure exit instead of six early returns.
        var prep = await LoadPatchInputAsync(path, patch, cancellationToken).ConfigureAwait(false);
        if (prep.IsFailure)
            return ToolResult.Error(prep.Error);

        string original = prep.Value.Original;
        string[] originalLines = prep.Value.Lines;
        List<Hunk> hunks = prep.Value.Hunks;

        // B7perf: stream applied lines straight into the temp file instead of
        // materializing List<string> + one giant string.Join copy (~9 MB at
        // 5000 hunks). The historical semantics — LF-normalized output,
        // trailing-newline TrimEnd rule, "no changes" detection against the
        // raw original — are reproduced exactly by ApplyHunks + the verdict
        // logic below.
        bool originalEndsWithNewline = original.EndsWith('\n');
        bool originalHasCr = original.IndexOf('\r') >= 0;

        var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        string? failure = null;

        try
        {
            // Atomic write: stream into a temp sibling, then rename over the target.
            await AtomicFile.WriteAsync(
                path,
                async (stream, token) =>
                {
                    using var writer = new StreamWriter(stream, utf8);
                    var applied = ApplyHunks(originalLines, hunks, writer, originalEndsWithNewline, originalHasCr);
                    if (applied.IsFailure)
                    {
                        // ROP-A Z1 п.4: pure Result return instead of a mutable
                        // Failure field on stateful DTO.
                        failure = applied.Error;
                        return false;
                    }
                    PatchApplyState apply = applied.Value;

                    await writer.FlushAsync(token).ConfigureAwait(false);

                    if (!originalEndsWithNewline && apply.TrailingArtifactLfBytes > 0)
                    {
                        // Reproduce the historical TrimEnd('\n'): the streamed output
                        // ends with blank-line separators that the joined-string path
                        // would have trimmed. Each artifact contributed exactly one
                        // LF byte.
                        stream.SetLength(stream.Length - apply.TrailingArtifactLfBytes);
                    }

                    if (apply.ProducedNoChanges)
                    {
                        failure = "Patch applied but produced no changes (already applied?).";
                        return false;
                    }

                    return true;
                },
                cancellationToken,
                overwrite: true,
                uniqueTemp: true).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // ROP-A П.13: boundary message policy lives in one handler.
            return ToolResult.Error(ToolErrors.Handler(WellKnownTools.Patch, cancellationToken, failurePrefix: "Failed to write: ")(ex));
        }

        if (failure is not null)
            return ToolResult.Error(failure);

        PatchToolLog.Patched(_logger, path, hunks.Count);

        string preview = BuildPreview(hunks, MaxDiffPreviewLines);

        var msg = new StringBuilder(128);
        msg.Append("Patched ").Append(path)
            .Append(": ").Append(hunks.Count).Append(" hunk(s) applied");
        if (preview.Length > 0)
            msg.Append("\n\n").Append(preview);

        string note = await DiagnosticsNoteAsync(path, cancellationToken).ConfigureAwait(false);
        msg.Append(note);

        return ToolResult.Success(
            msg.ToString(),
            new { path, hunks = hunks.Count });
    }

    private async Task<string> DiagnosticsNoteAsync(string path, CancellationToken cancellationToken)
    {
        if (_lsp is null || !_lsp.SupportsFile(path))
        {
            return string.Empty;
        }

        try
        {
            string patchedContent = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
            return await LspDiagnosticsFeedback.BuildAsync(
                _lsp, path, patchedContent, _logger, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            PatchToolLog.DiagnosticsReadBackFailed(_logger, ex, path);
            return string.Empty;
        }
    }

    /// <summary>
    ///     Outcome of <see cref="ApplyHunks" /> (ROP-A Z1 п.4: failures travel
    ///     through <c>Result</c>, not through a mutable field).
    /// </summary>
    private sealed class PatchApplyState
    {
        /// <summary>True when the patched output is byte-identical to the original (historical "already applied?" error).</summary>
        public bool ProducedNoChanges;

        /// <summary>
        ///     Trailing LF bytes that the historical <c>TrimEnd('\n')</c> would
        ///     have removed from the joined output (blank-line artifacts of the
        ///     no-trailing-newline rule). Zero when nothing needs trimming.
        /// </summary>
        public long TrailingArtifactLfBytes;
    }

    /// <summary>
    ///     Walks hunks in order, validates context, and streams output lines
    ///     straight into <paramref name="output" /> — byte-identical to the
    ///     historical <c>string.Join("\n", applied)</c> (first line has no
    ///     leading separator). Simultaneously performs a positional equality
    ///     check between the emitted line sequence and
    ///     <paramref name="originalLines" /> so the "produced no changes"
    ///     verdict matches the old <c>updated == original</c> string
    ///     comparison without materializing either string:
    ///     <list type="bullet">
    ///         <item>
    ///             The old comparison compared the LF-normalized join against
    ///             the RAW original — for files containing <c>\r</c> it could
    ///             never be equal, hence the <paramref name="originalHasCr" />
    ///             gate.
    ///         </item>
    ///         <item>
    ///             When the original lacked a trailing newline, the old code
    ///             applied <c>TrimEnd('\n')</c> before comparing; trailing
    ///             blank-line emissions beyond the original's length are
    ///             therefore exempt from the mismatch check and are reported
    ///             in <see cref="PatchApplyState.TrailingArtifactLfBytes" />
    ///             so the caller can truncate them from the temp file.
    ///         </item>
    ///     </list>
    /// </summary>
    private static Result<PatchApplyState> ApplyHunks(
        string[] originalLines,
        List<Hunk> hunks,
        TextWriter output,
        bool originalEndsWithNewline,
        bool originalHasCr)
    {
        var state = new PatchApplyState();
        int originalCursor = 0;

        // ── Positional-equality bookkeeping ──
        bool mismatch = false;
        int emitted = 0;         // total lines emitted so far (incl. blank lines)
        int pendingEmpties = 0;  // consecutive blank emissions not yet judged (always a suffix run)
        bool wroteAny = false;

        void FlushPendingVerdict()
        {
            for (int k = pendingEmpties; k > 0; k--)
            {
                int p = emitted - k;
                mismatch |= p >= originalLines.Length || originalLines[p].Length != 0;
            }
            pendingEmpties = 0;
        }

        void Emit(string line)
        {
            if (wroteAny)
            {
                output.Write('\n');
            }
            wroteAny = true;

            if (line.Length == 0)
            {
                pendingEmpties++;
                emitted++;
                return;
            }

            FlushPendingVerdict();
            mismatch |= emitted >= originalLines.Length || originalLines[emitted] != line;
            emitted++;
            output.Write(line);
        }

        foreach (var h in hunks)
        {
            // The hunk header is 1-based; we use 0-based internally.
            int targetStart = h.OldStart - 1;

            // If header is 0 or negative, fall back to "find best window".
            if (targetStart < 0)
                targetStart = originalCursor;

            // Allow some slack: if exact position doesn't match, search ±N lines.
            // #201 C3: the drift search rides the Result railway — a miss carries
            // the hunk line for the ToolResult.Error message instead of a null.
            Result<int> resolvedStart = TryResolveHunkStart(originalLines, h, targetStart);
            if (resolvedStart.IsFailure)
            {
                return resolvedStart.ConvertFailure<PatchApplyState>();
            }

            // Copy unchanged lines up to hunk start.
            while (originalCursor < resolvedStart.Value)
            {
                Emit(originalLines[originalCursor]);
                originalCursor++;
            }

            // Apply the hunk: walk its lines.
            foreach (var hl in h.Lines)
            {
                switch (hl.Type)
                {
                    case HunkLineType.Context:
                        if (originalCursor >= originalLines.Length
                            || originalLines[originalCursor] != hl.Text)
                        {
                            return Result.Failure<PatchApplyState>(
                                $"Context line did not match at file line {originalCursor + 1}: " +
                                $"expected «{hl.Text}». File left untouched.");
                        }
                        Emit(originalLines[originalCursor]);
                        originalCursor++;
                        break;
                    case HunkLineType.Deletion:
                        if (originalCursor >= originalLines.Length
                            || originalLines[originalCursor] != hl.Text)
                        {
                            return Result.Failure<PatchApplyState>(
                                $"Deletion line did not match at file line {originalCursor + 1}: " +
                                $"expected «{hl.Text}». File left untouched.");
                        }
                        originalCursor++;
                        break;
                    case HunkLineType.Addition:
                        Emit(hl.Text);
                        break;
                }
            }
        }

        // Copy any tail lines after the last hunk.
        while (originalCursor < originalLines.Length)
        {
            Emit(originalLines[originalCursor]);
            originalCursor++;
        }

        // ── Final verdict ──
        int artifacts = 0;
        for (int k = pendingEmpties; k > 0; k--)
        {
            int p = emitted - k;
            if (!originalEndsWithNewline && p >= originalLines.Length)
            {
                // TrimEnd('\n') artifact: beyond the original sequence and the
                // original had no trailing newline. Exempt from the mismatch
                // check; its separator byte gets truncated from the temp file.
                artifacts++;
                continue;
            }

            mismatch |= p >= originalLines.Length || originalLines[p].Length != 0;
        }

        bool sequencesEqual = !mismatch && emitted - artifacts == originalLines.Length;
        state.ProducedNoChanges = sequencesEqual && !originalHasCr;
        // Each artifact wrote exactly one separator byte — except when the
        // artifact run includes the very first output line (the first line is
        // written without a leading separator).
        state.TrailingArtifactLfBytes = artifacts > 0 ? artifacts - (emitted == artifacts ? 1 : 0) : 0;

        return Result.Success(state);
    }

    /// <summary>
    ///     ROP-A Z1 п.3: prelude railway — existence guards, capped read and
    ///     hunk parsing compose into one result; FormatException stops being a
    ///     cross-method control-flow channel.
    /// </summary>
    private sealed record PatchInput(string Original, string[] Lines, List<Hunk> Hunks);

    private async Task<Result<PatchInput>> LoadPatchInputAsync(string path, string patch, CancellationToken ct)
    {
        // #1558: the four-step ladder is one rail. Each link short-circuits on
        // failure and hands the SAME error on — `Bind` re-types a failure to
        // the chain's result type, which is what the old
        // `x.ConvertFailure<PatchInput>()` guard did — so every message and
        // every failure point is unchanged. The order of the checks is the
        // order of the old ladder: existence, read, size, parse.
        // Two type facts shape the links:
        //   - `ConfiguredTaskAwaitable<T>` is not a `Task<T>`, so a
        //     `.ConfigureAwait(false)` inside a continuation does not bind. The
        //     read link hands `Bind` the TASK; the library's own `Result.Try`
        //     awaits with `DefaultConfigureAwait` (false), so the
        //     ConfigureAwait that came off it bought nothing.
        //   - a `Bind` continuation receives the UNWRAPPED value, so the size
        //     check rides on the `Task<Result<string>>` (`Ensure` has a Task
        //     overload) rather than on the string.
        return await Result.Success(path)
            .Ensure(static p => !Directory.Exists(p), p => $"Path is a directory: {p}")
            .Ensure(static p => File.Exists(p), p => $"File not found: {p}")
            .Bind(_ => Result.Try(
                    () => File.ReadAllTextAsync(path, Encoding.UTF8, ct),
                    ex => $"Failed to read: {ex.Message}")
                .Ensure(s => s.Length <= MaxFileChars,
                    s => $"File too large ({s.Length} chars; max {MaxFileChars})."))
            .Bind(sized => HunkParser.TryParse(patch)
                .MapError(static e => $"Failed to parse patch: {e}")
                .Bind(parsed => Result.Success(new PatchInput(sized, SplitLines(sized), parsed))
                    .Ensure(pi => pi.Hunks.Count > 0,
                        "Patch contains no hunks (no @@ ... @@ headers found).")
                    .Ensure(pi => pi.Hunks.Count <= MaxPatchLines,
                        pi => $"Patch has too many hunks ({pi.Hunks.Count}; max {MaxPatchLines}).")))
            .ConfigureAwait(false);
    }

    private static Result<int> TryResolveHunkStart(string[] lines, Hunk h, int targetStart)
    {
        // Try the targetStart as-is, then ±1, ±2, ±3 for whitespace/line-number drift.
        for (int delta = 0; delta <= 3; delta++)
        {
            foreach (int sign in delta == 0 ? new[] { 0 } : new[] { -1, 1 })
            {
                int candidate = targetStart + sign * delta;
                if (candidate < 0 || candidate >= lines.Length) continue;
                if (ContextMatches(lines, candidate, h))
                    return Result.Success(candidate);
            }
        }
        return Result.Failure<int>(
            $"Hunk at line {h.OldStart} did not match (context mismatch). " +
            "File left untouched.");
    }

    private static bool ContextMatches(string[] lines, int start, Hunk h)
    {
        int cursor = start;
        foreach (var hl in h.Lines)
        {
            if (hl.Type == HunkLineType.Addition)
                continue;
            if (cursor >= lines.Length) return false;
            if (lines[cursor] != hl.Text) return false;
            cursor++;
        }
        return true;
    }

    private static string BuildPreview(List<Hunk> hunks, int maxLines)
    {
        using var sb = StringBuilderPool.Rent(1024);
        var b = sb.Builder;
        b.Append("Patch preview:");
        int lines = 0;
        foreach (var h in hunks)
        {
            if (lines >= maxLines) break;
            b.Append("\n@@ -").Append(h.OldStart).Append(',').Append(h.OldCount)
                .Append(" +").Append(h.NewStart).Append(',').Append(h.NewCount).Append(" @@");
            lines++;
            foreach (var hl in h.Lines)
            {
                if (lines >= maxLines)
                {
                    b.Append("\n… preview truncated");
                    break;
                }
                char prefix = hl.Type switch
                {
                    HunkLineType.Context => ' ',
                    HunkLineType.Deletion => '-',
                    HunkLineType.Addition => '+',
                    _ => ' '
                };
                b.Append('\n').Append(prefix).Append(' ').Append(hl.Text);
                lines++;
            }
        }
        return b.ToString();
    }

    private static string[] SplitLines(string text)
    {
        // Span-based split (same accounting as EditTool): one pass, \r\n folded
        // as a single break, no full-text Replace copies. Trailing "" kept —
        // hunk-start search relies on Split('\n') line numbering.
        var lines = new List<string>();
        ReadOnlySpan<char> rest = text.AsSpan();
        while (true)
        {
            int nl = rest.IndexOfAny('\r', '\n');
            if (nl < 0)
            {
                lines.Add(rest.ToString());
                return lines.ToArray();
            }

            lines.Add(rest.Slice(0, nl).ToString());
            int next = nl + 1;
            if (rest[nl] == '\r' && next < rest.Length && rest[next] == '\n')
            {
                next++;
            }

            rest = rest.Slice(next);
        }
    }

}

/// <summary>
///     SG1: BCL <c>[LoggerMessage]</c> delegates for <see cref="PatchTool" />.
///     Templates, levels and operands are 1-to-1 with the former <c>LogX</c> calls.
/// </summary>
internal static partial class PatchToolLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Patched {Path} ({Hunks} hunks)")]
    public static partial void Patched(ILogger logger, string path, int hunks);

    [LoggerMessage(EventId = 2, Level = LogLevel.Debug, Message = "Could not read back patched {Path} for LSP diagnostics")]
    public static partial void DiagnosticsReadBackFailed(ILogger logger, Exception ex, string path);
}
