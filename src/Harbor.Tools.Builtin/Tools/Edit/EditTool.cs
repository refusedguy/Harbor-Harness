using System.Text;
using Harbor.Abstractions.Extensions;
using Harbor.Abstractions.Lsp;
using Microsoft.Extensions.Logging;
using Result = CSharpFunctionalExtensions.Result;

namespace Harbor.Tools.Builtin;
/// <summary>
///     Surgical string replace. oldString must be unique unless replaceAll.
///     Multi-edit applies in order on the updated buffer.
/// </summary>
[ToolInfo(
    "edit",
    "Edit",
    "Replace text in a file. Single: oldString→newString. Multi: edits[]. oldString must be unique unless replaceAll=true.",
    Glyph = "✎",
    ExecutionMode = ExecutionMode.Sequential,
    PromptSnippet = "edit: String replacement in a file",
    PromptGuidelines = new[]
    {
        "Prefer `edit` over `write` for existing files",
        "Make oldString unique (include surrounding context)",
        "Use edits[] for several replacements in one file",
        "Set replaceAll=true only when every occurrence should change",
        "Pass expectedVersion (the [file-version: …] token from your last read/write/edit) so an external change is rejected instead of overwritten"
    })]
[ToolSchema]
[ToolParam("path", "string", Description = "File path to edit", Required = true)]
[ToolParam("oldString", "string", Description = "Exact text to find (unique unless replaceAll)")]
[ToolParam("newString", "string", Description = "Replacement (empty = delete)")]
[ToolParam("replaceAll", "boolean", Description = "Replace all occurrences (default: false)")]
[ToolParam("expectedVersion", "string", Description = "Version of the file as you last read it (the [file-version: sha256:…] token). The edit is rejected when the file changed on disk since")]
[ToolParam("edits", "array", Description = "Multiple edits applied in order")]
[ToolParam("oldString", "string", ItemsOf = "edits", Required = true)]
[ToolParam("newString", "string", ItemsOf = "edits", Required = true)]
[ToolParam("replaceAll", "boolean", ItemsOf = "edits")]
public sealed partial class EditTool : ITool
{

    private const int MaxFileChars = 5_000_000;
    private const long MaxFileBytes = 32 * 1024 * 1024; // memory guard for the byte snapshot (#1757)
    private const int MaxDiffLines = 80;
    private const int SnippetLen = 80;
    private readonly ILogger<EditTool> _logger;

    /// <summary>Language server used for the diagnostics note; null when the host wired no LSP.</summary>
    private readonly ILspService? _lsp;

    private readonly bool _hashline;

    /// <summary>Construct an edit tool, optionally with a language server.</summary>
    /// <param name="logger">Logger for diagnostics.</param>
    /// <param name="lsp">
    ///     Optional language server (#470). Injected by
    ///     <c>ToolsCatalog.CreateToolRegistry</c>; the tool used to reach for the
    ///     per-call service provider that the agent loop always handed it as
    ///     null, so the diagnostics note was dead in production.
    /// </param>
    public EditTool(ILogger<EditTool> logger, ILspService? lsp = null)
        : this(logger, lsp, hashline: false)
    {
    }

    internal EditTool(ILogger<EditTool> logger, ILspService? lsp, bool hashline)
    {
        _logger = logger;
        _lsp = lsp;
        _hashline = hashline;
    }

    /// <inheritdoc />
    public ToolSafetyProfile SafetyProfile => ToolSafetyProfile.Path();

    public Result ValidateArguments(JsonElement args)
    {
        Result path = JsonArgValidator.RequiredPath(args);
        if (path.IsFailure)
            return path;

        bool hasSingle = JsonArgValidator.HasString(args, "oldString")
                         && JsonArgValidator.HasString(args, "newString");
        bool hasMulti = JsonArgValidator.HasNonEmptyArray(args, "edits");

        if (!hasSingle && !hasMulti)
            return Result.Failure("Provide edits[] or both oldString and newString.");

        if (hasSingle && string.IsNullOrEmpty(JsonArgs.GetString(args, "oldString")))
            return Result.Failure("oldString must not be empty.");

        if (hasMulti)
        {
            foreach (var e in args.GetProperty("edits").EnumerateArray())
            {
                Result oldString = JsonArgValidator.RequiredNonEmptyString(
                    e, "oldString", "Each edit needs non-empty oldString.");
                if (oldString.IsFailure)
                    return oldString;
                Result newString = JsonArgValidator.RequiredStringPresent(
                    e, "newString", "Each edit needs newString.");
                if (newString.IsFailure)
                    return newString;
            }
        }

        // #1757: the compare-and-swap base. Optional — absent means "no
        // freshness constraint", which is the pre-#1757 behaviour.
        string? rawExpected = JsonArgs.GetString(args, "expectedVersion");
        if (!string.IsNullOrWhiteSpace(rawExpected))
        {
            Result<string> expectedVersion = FileVersion.NormalizeExpected(rawExpected);
            if (expectedVersion.IsFailure)
                return expectedVersion.ConvertFailure();
        }

        return Result.Success();
    }

    public async Task<ToolResult> ExecuteAsync(
        JsonElement args,
        ToolContext context,
        CancellationToken cancellationToken = default)
    {
        string rawPath = args.GetProperty("path").GetString()!;

        if (SymlinkGuard.ContainsTraversalSegments(rawPath))
            return ToolResult.Error(
                "Path traversal ('..') is not allowed; provide a direct path without '..' segments.");

        // S2 (#376): relative paths resolve against the context working
        // directory (the isolated worktree for sub-agent runs).
        string baseDir = !string.IsNullOrWhiteSpace(context.WorkingDirectory)
            ? context.WorkingDirectory!
            : Environment.CurrentDirectory;
        string path;
        try
        {
            path = Path.IsPathRooted(rawPath)
                ? Path.GetFullPath(rawPath)
                : Path.GetFullPath(Path.Combine(baseDir, rawPath));
        }
        catch (Exception ex)
        {
            EditToolLog.InvalidPath(_logger, ex);
            return ToolResult.Error($"Invalid path: {ex.Message}");
        }

        if (Directory.Exists(path))
            return ToolResult.Error($"Path is a directory: {path}");
        if (!File.Exists(path))
            return ToolResult.Error($"File not found: {path}");

        var symlinkCheck = SymlinkGuard.Check(path, baseDir);
        if (symlinkCheck.IsFailure)
            return ToolResult.Error(symlinkCheck.Error);

        // #1757: the bytes are read ONCE — the digest and the text come from
        // the same snapshot, so the version the model is compared against is
        // the version the edit is actually applied to.
        byte[] raw;
        try
        {
            var info = new FileInfo(path);
            if (info.Length > MaxFileBytes)
                return ToolResult.Error(
                    $"File too large to edit in-memory ({info.Length} bytes; max {MaxFileBytes}).");

            raw = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            EditToolLog.ReadFailed(_logger, ex, path);
            return ToolResult.Error($"Failed to read: {ex.Message}");
        }

        string currentDigest = FileVersion.ComputeDigest(raw);

        // #1757: compare-and-swap. A file that moved on since the model read
        // it is rejected instead of edited on top of somebody else's change.
        string? expectedVersion = JsonArgs.GetString(args, "expectedVersion");
        if (!string.IsNullOrWhiteSpace(expectedVersion))
        {
            Result cas = FileVersion.Check(path, expectedVersion, currentDigest);
            if (cas.IsFailure)
            {
                EditToolLog.VersionMismatch(_logger, path, cas.Error);
                return ToolResult.Error(cas.Error);
            }
        }

        string original;
        try
        {
            original = DecodeText(raw);
        }
        catch (Exception ex)
        {
            EditToolLog.DecodeFailed(_logger, ex, path);
            return ToolResult.Error($"Failed to read: {ex.Message}");
        }

        if (original.Length > MaxFileChars)
            return ToolResult.Error(
                $"File too large to edit in-memory ({original.Length} chars; max {MaxFileChars}).");

        string content = original;
        int totalReplacements = 0;
        int editSteps = 0;

        try
        {
            bool multi = args.TryGetProperty("edits", out var editsEl)
                && editsEl.ValueKind == JsonValueKind.Array
                && editsEl.GetArrayLength() > 0;
            List<EditRequest> requests = ReadEditRequests(args, multi, editsEl);
            Result<(string Text, int Count, int Steps)> applied = _hashline
                ? ApplyHashlineAware(content, requests, multi)
                : ApplyStringEdits(content, requests, multi);
            if (applied.IsFailure)
                return ToolResult.Error(applied.Error);

            content = applied.Value.Text;
            totalReplacements = applied.Value.Count;
            editSteps = applied.Value.Steps;
        }
        catch (Exception ex)
        {
            EditToolLog.ApplyFailed(_logger, ex, path);
            return ToolResult.Error($"Edit failed: {ex.Message}");
        }

        EditToolLog.Editing(_logger, path, editSteps, totalReplacements);

        if (totalReplacements == 0 || ReferenceEquals(content, original) || content == original)
        {
            EditToolLog.EditNotFound(_logger, Snippet(args.TryGetProperty("oldString", out var os2) ? os2.GetString() ?? "" : ""));
            return ToolResult.Error(
                "No changes applied: the replacement produced identical content (oldString and newString are equivalent). " +
                "If the file changed since you read it, re-read it to refresh your observation.");
        }

        var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        try
        {
            await File.WriteAllTextAsync(path, content, utf8, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // ROP-A П.13: boundary message policy lives in one handler.
            return ToolResult.Error(ToolErrors.Handler(WellKnownTools.Edit, cancellationToken, failurePrefix: "Failed to write: ")(ex));
        }

        // #1757: the version of what was just written, so the model can keep
        // editing against the file it now knows without re-reading it.
        string digest = FileVersion.ComputeDigest(content.AsSpan(), utf8);

        string diff = GenerateContextDiff(original, content, MaxDiffLines);
        // §PERF-006: per-call result transcript rented, not allocated.
        // Synchronous composition — no callback can touch it.
        using var msg = StringBuilderPool.Rent(1024);
        msg.Builder.Append("Edited ").Append(path)
            .Append(": ").Append(totalReplacements).Append(" replacement(s) in ")
            .Append(editSteps).Append(" edit step(s)")
            .Append(' ').Append(FileVersion.Annotate(digest));
        if (diff.Length > 0)
            msg.Builder.Append("\n\n").Append(diff);

        msg.Builder.Append(await LspDiagnosticsFeedback.BuildAsync(
            _lsp, path, content, _logger, cancellationToken).ConfigureAwait(false));

        return ToolResult.Success(
            msg.ToString(),
            new { path, changes = totalReplacements, steps = editSteps, fileVersion = FileVersion.Token(digest) })
        with { Effect = ToolResultEffect.FileChange };
    }

    /// <summary>
    ///     Decode the file's bytes as text, mirroring
    ///     <c>File.ReadAllTextAsync(path, Encoding.UTF8)</c>: UTF-8 with
    ///     byte-order-mark detection, so a UTF-16 file still decodes the way it
    ///     did before the read moved to bytes (#1757).
    /// </summary>
    /// <param name="raw">The file's bytes.</param>
    /// <returns>The decoded text.</returns>
    private static string DecodeText(byte[] raw)
    {
        using var stream = new MemoryStream(raw, writable: false);
        using var reader = new StreamReader(
            stream,
            Encoding.UTF8,
            detectEncodingFromByteOrderMarks: true,
            bufferSize: 64 * 1024);
        return reader.ReadToEnd();
    }

    /// <summary>
    ///     #721: the outcome rides the Result railway instead of a hand-rolled
    ///     <c>(bool Ok, string? Error)</c> pair. A failed edit used to also carry
    ///     <c>Text = string.Empty</c> and <c>Count = 0</c>, so a caller that read the
    ///     text before checking the flag got a plausible empty file back rather than
    ///     a complaint. Here a failure has no text and no count at all, and
    ///     <c>.Error</c> is read only under an <c>IsFailure</c> guard — the one shape
    ///     CFE0001 models.
    /// </summary>
    private static List<EditRequest> ReadEditRequests(
        JsonElement args, bool multi, JsonElement editsEl)
    {
        var requests = new List<EditRequest>();
        if (multi)
        {
            int step = 0;
            foreach (JsonElement edit in editsEl.EnumerateArray())
            {
                step++;
                requests.Add(new EditRequest(
                    step,
                    edit.GetProperty("oldString").GetString()!,
                    edit.GetProperty("newString").GetString() ?? string.Empty,
                    GetBool(edit, "replaceAll")));
            }
        }
        else
        {
            requests.Add(new EditRequest(
                0,
                args.GetProperty("oldString").GetString()!,
                args.GetProperty("newString").GetString() ?? string.Empty,
                GetBool(args, "replaceAll")));
        }

        return requests;
    }

    private static Result<(string Text, int Count, int Steps)> ApplyStringEdits(
        string content, List<EditRequest> requests, bool multi)
    {
        string current = content;
        int total = 0;
        int steps = 0;
        foreach (EditRequest request in requests)
        {
            Result<(string Text, int Count)> applied =
                ApplyEdit(current, request.OldString, request.NewString, request.ReplaceAll);
            if (applied.IsFailure)
            {
                string error = multi ? $"Edit #{request.Step} failed: {applied.Error}" : applied.Error;
                return Result.Failure<(string Text, int Count, int Steps)>(error);
            }

            current = applied.Value.Text;
            total += applied.Value.Count;
            steps++;
        }

        return Result.Success((current, total, steps));
    }

    private static Result<(string Text, int Count, int Steps)> ApplyHashlineAware(
        string content, List<EditRequest> requests, bool multi)
    {
        var anchored = new List<HashlineEditRequest>();
        int anchoredCount = 0;
        foreach (EditRequest request in requests)
        {
            if (!Hashline.TryParseOperation(request.OldString, out HashlineOperation operation))
                continue;

            anchoredCount++;
            if (request.ReplaceAll)
            {
                const string message = "replaceAll=true is not supported with anchor oldString.";
                string error = multi ? $"Edit #{request.Step} failed: {message}" : message;
                return Result.Failure<(string Text, int Count, int Steps)>(error);
            }

            anchored.Add(new HashlineEditRequest(request.Step, operation, request.NewString));
        }

        if (anchoredCount == 0)
            return ApplyStringEdits(content, requests, multi);

        if (anchoredCount != requests.Count)
        {
            return Result.Failure<(string Text, int Count, int Steps)>(
                "Cannot mix anchored and exact-string edits in the same call.");
        }

        Result<string> result = Hashline.ApplyAnchorEdits(content, anchored, multi);
        if (result.IsFailure)
            return result.ConvertFailure<(string Text, int Count, int Steps)>();

        return Result.Success((result.Value, requests.Count, requests.Count));
    }

    private sealed record EditRequest(int Step, string OldString, string NewString, bool ReplaceAll);

    private static Result<(string Text, int Count)> ApplyEdit(
        string content, string oldStr, string newStr, bool replaceAll)
    {
        if (string.IsNullOrEmpty(oldStr))
            return Result.Failure<(string Text, int Count)>("oldString must not be empty.");

        if (oldStr == newStr)
            return Result.Failure<(string Text, int Count)>("oldString and newString are identical.");

        if (replaceAll)
        {
            int count = CountOccurrences(content, oldStr);
            if (count == 0)
                return Result.Failure<(string Text, int Count)>(NotFoundMessage(content, oldStr));

            return Result.Success((content.Replace(oldStr, newStr, StringComparison.Ordinal), count));
        }

        int first = content.IndexOf(oldStr, StringComparison.Ordinal);
        if (first < 0)
            return Result.Failure<(string Text, int Count)>(NotFoundMessage(content, oldStr));

        int second = content.IndexOf(oldStr, first + oldStr.Length, StringComparison.Ordinal);
        if (second >= 0)
        {
            int total = CountOccurrences(content, oldStr);
            return Result.Failure<(string Text, int Count)>(
                $"oldString found {total} times (ambiguous match); make it unique or set replaceAll=true. " +
                $"Snippet: {Snippet(oldStr)}");
        }

        string replaced = string.Concat(
            content.AsSpan(0, first),
            newStr.AsSpan(),
            content.AsSpan(first + oldStr.Length));

        return Result.Success((replaced, 1));
    }

    private static int CountOccurrences(string haystack, string needle) =>
        TextAnchorMatcher.CountExact(haystack, needle);

    private static string NotFoundMessage(string content, string oldStr)
    {
        int lineEndingMatches = TextAnchorMatcher.CountLineEndingNormalized(content, oldStr);
        IReadOnlyList<TextAnchorMatcher.AnchorMatch> whitespaceMatches =
            TextAnchorMatcher.FindWhitespaceEquivalentMatches(content, oldStr);
        var detail = new StringBuilder();
        detail.Append("oldString not found: ").Append(Snippet(oldStr))
            .Append(" (exact matches: 0; line-ending-normalized matches: ").Append(lineEndingMatches)
            .Append("; whitespace-equivalent matches: ").Append(whitespaceMatches.Count).Append(')');

        if (lineEndingMatches > 0 && !string.Equals(
                TextAnchorMatcher.NormalizeLineEndings(content),
                content,
                StringComparison.Ordinal))
        {
            string fileStyle = DescribeLineEndings(content);
            string needleStyle = DescribeLineEndings(oldStr);
            detail.Append(". Line-ending mismatch: file uses ").Append(fileStyle)
                .Append(", oldString uses ").Append(needleStyle);
        }

        if (whitespaceMatches.Count == 1)
        {
            TextAnchorMatcher.AnchorMatch match = whitespaceMatches[0];
            string matched = content.Substring(match.Index, Math.Min(match.Length, 240));
            detail.Append(". Hint: the only match differs only by line endings or whitespace (tabs/spaces); ")
                .Append("matched file text: ").Append(Snippet(matched))
                .Append(". Re-read the file and retry with the exact text.");
        }
        else if (whitespaceMatches.Count > 1)
        {
            detail.Append(". Ambiguous match: ").Append(whitespaceMatches.Count)
                .Append(" whitespace-equivalent occurrences; include more surrounding context to make it unique.");
        }
        else
        {
            detail.Append(". Hint: re-read the file to refresh your observation and copy the exact text, ")
                .Append("including line endings and indentation.");
        }

        return detail.ToString();
    }

    private static string DescribeLineEndings(string text)
    {
        bool crlf = TextAnchorMatcher.HasCrlf(text);
        bool loneLf = TextAnchorMatcher.HasLoneLf(text);
        bool loneCr = TextAnchorMatcher.HasLoneCr(text);
        if (!crlf && !loneLf && !loneCr)
        {
            return "no line breaks";
        }

        if (crlf && !loneLf && !loneCr)
        {
            return "CRLF";
        }

        if (loneLf && !crlf && !loneCr)
        {
            return "LF";
        }

        if (loneCr && !crlf && !loneLf)
        {
            return "CR";
        }

        return "mixed line endings";
    }

    /// <summary>
    ///     Compact unified-ish diff: only changed line ranges with small context.
    ///     Not a full LCS diff — good enough for agent feedback, O(n) lines.
    /// </summary>
    private static string GenerateContextDiff(string oldText, string newText, int maxHunkLines)
    {
        string[] oldLines = SplitLines(oldText);
        string[] newLines = SplitLines(newText);

        // Myers would be ideal; for tool output use simple LCS-free window:
        // find first/last differing region by scanning from start/end.
        int oLen = oldLines.Length;
        int nLen = newLines.Length;

        int prefix = 0;
        while (prefix < oLen && prefix < nLen
                             && oldLines[prefix] == newLines[prefix])
        {
            prefix++;
        }

        int oSuffix = oLen - 1;
        int nSuffix = nLen - 1;
        while (oSuffix >= prefix && nSuffix >= prefix
                                 && oldLines[oSuffix] == newLines[nSuffix])
        {
            oSuffix--;
            nSuffix--;
        }

        if (prefix > oSuffix && prefix > nSuffix)
            return "(no line-level diff; same lines / whitespace-only mid-line change)";

        // §PERF-006: same — diff hunk buffer rented (capped by
        // maxHunkLines lines, so it never retains a large buffer).
        using var sb = StringBuilderPool.Rent(1024);
        var b = sb.Builder;
        b.AppendLine("Diff (context):");

        const int ctx = 2;
        int fromOld = Math.Max(0, prefix - ctx);
        int toOld = Math.Min(oLen - 1, oSuffix + ctx);
        int fromNew = Math.Max(0, prefix - ctx);
        int toNew = Math.Min(nLen - 1, nSuffix + ctx);

        int linesUsed = 0;

        for (int i = fromOld; i < prefix && linesUsed < maxHunkLines; i++, linesUsed++)
            b.Append("  ").AppendLine(oldLines[i]);

        for (int i = prefix; i <= oSuffix && i < oLen && linesUsed < maxHunkLines; i++, linesUsed++)
            b.Append("- ").AppendLine(oldLines[i]);

        for (int i = prefix; i <= nSuffix && i < nLen && linesUsed < maxHunkLines; i++, linesUsed++)
            b.Append("+ ").AppendLine(newLines[i]);

        for (int i = oSuffix + 1; i <= toOld && linesUsed < maxHunkLines; i++, linesUsed++)
            b.Append("  ").AppendLine(oldLines[i]);

        if (linesUsed >= maxHunkLines)
            b.AppendLine("… diff truncated");

        return b.ToString().TrimEnd();
    }

    private static string[] SplitLines(string text)
    {
        // Span-based split: one pass, \r\n folded as a single break, no
        // full-text Replace copies. Empty trailing line behaviour unchanged.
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

    private static string Snippet(string s)
    {
        string t = s.Replace('\n', '⏎').Replace('\r', ' ');
        return t.Length <= SnippetLen ? $"«{t}»" : $"«{t[..SnippetLen]}…»";
    }

    private static bool GetBool(JsonElement args, string name)
        => JsonArgs.GetBool(args, name);
}

/// <summary>
///     SG1: BCL <c>[LoggerMessage]</c> delegates for <see cref="EditTool" />.
///     Templates, levels and operands are 1-to-1 with the former <c>LogX</c> calls.
/// </summary>
internal static partial class EditToolLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Debug, Message = "Editing: {Path} ({Steps} steps, {Replacements} replacements)")]
    public static partial void Editing(ILogger logger, string path, int steps, int replacements);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "Edit not found: {Snippet}")]
    public static partial void EditNotFound(ILogger logger, string snippet);

    [LoggerMessage(EventId = 4, Level = LogLevel.Warning, Message = "Edit rejected — file version changed: {Path}: {Reason}")]
    public static partial void VersionMismatch(ILogger logger, string path, string reason);

    [LoggerMessage(EventId = 5, Level = LogLevel.Warning, Message = "Invalid edit path")]
    public static partial void InvalidPath(ILogger logger, Exception ex);

    [LoggerMessage(EventId = 6, Level = LogLevel.Error, Message = "Could not read {Path} for edit")]
    public static partial void ReadFailed(ILogger logger, Exception ex, string path);

    [LoggerMessage(EventId = 7, Level = LogLevel.Warning, Message = "Could not decode {Path} as text for edit")]
    public static partial void DecodeFailed(ILogger logger, Exception ex, string path);

    [LoggerMessage(EventId = 8, Level = LogLevel.Error, Message = "Edit apply failed for {Path}")]
    public static partial void ApplyFailed(ILogger logger, Exception ex, string path);
}
