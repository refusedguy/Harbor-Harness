using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using Harbor.Abstractions.Lsp;
using Harbor.Abstractions.Tools;
using Microsoft.Extensions.Logging;
using Result = CSharpFunctionalExtensions.Result;

namespace Harbor.Tools.Builtin;
/// <summary>
///     Reads text (optionally a line window) or reports image metadata.
///     Streams lines for offset/limit — never loads whole multi‑MB files just to slice.
/// </summary>
[ToolInfo(
    "read",
    "Read",
    "Read a file. Text: returns numbered lines (use offset/limit for large files). Images: returns path/mime/size (vision payload depends on host wiring).",
    Glyph = "▸",
    PromptSnippet = "read: Read file contents (text or image)",
    PromptGuidelines = new[]
    {
        "Use `read` before editing",
        "For large files always pass offset + limit",
        "offset is 1-indexed line number",
        "Binary non-image files are rejected"
    })]
[ToolSchema]
[ToolParam("path", "string", Description = "Absolute or relative file path", Required = true)]
[ToolParam("offset", "integer", Description = "1-based start line (optional)")]
[ToolParam("limit", "integer", Description = "Max lines to return (optional)")]
public sealed partial class ReadTool : ITool
{

    private const int MaxChars = 100_000;
    private const int MaxFileBytes = 10 * 1024 * 1024; // 10 MiB hard cap for text
    private const int BinaryProbeBytes = 8192;
    private const int ImageTokenEstimate = 1200;
    private const int DefaultLineLimit = 2000; // full-file safety when no limit given
    private readonly ILogger<ReadTool> _logger;

    /// <summary>Language server used by the auto-open hook; null when the host wired no LSP.</summary>
    private readonly ILspService? _lsp;

    private readonly bool _hashline;

    /// <summary>Construct a read tool, optionally with a language server.</summary>
    /// <param name="logger">Logger for diagnostics.</param>
    /// <param name="lsp">
    ///     Optional language server (#470). Injected by
    ///     <c>ToolsCatalog.CreateToolRegistry</c>; the tool used to reach for the
    ///     per-call service provider that the agent loop always handed it as
    ///     null, so the auto-open hook was dead in production.
    /// </param>
    public ReadTool(ILogger<ReadTool> logger, ILspService? lsp = null)
        : this(logger, lsp, hashline: false)
    {
    }

    internal ReadTool(ILogger<ReadTool> logger, ILspService? lsp, bool hashline)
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

        Result offset = JsonArgValidator.OptionalIntAtLeast(args, "offset", 1, "'offset' must be >= 1.");
        if (offset.IsFailure)
            return offset;

        return JsonArgValidator.OptionalIntAtLeast(args, "limit", 1, "'limit' must be >= 1.");
    }

    public async Task<ToolResult> ExecuteAsync(
        JsonElement args,
        ToolContext context,
        CancellationToken cancellationToken = default)
    {
        string path = JsonArgs.GetString(args, "path")!;
        int? offset = JsonArgs.GetInt(args, "offset");
        int? limit = JsonArgs.GetInt(args, "limit");

        ReadToolLog.Reading(_logger, path, offset, limit);

        // S2 (#376): relative paths resolve against the context working
        // directory (the isolated worktree for sub-agent runs).
        string baseDir = !string.IsNullOrWhiteSpace(context.WorkingDirectory)
            ? context.WorkingDirectory!
            : Environment.CurrentDirectory;
        var resolvedPath = ToolPaths.ResolveAgainst(baseDir, path);
        if (resolvedPath.IsFailure)
            return ToolResult.Error(resolvedPath.Error);
        path = resolvedPath.Value;

        if (!File.Exists(path))
            return ToolResult.Error($"File not found: {path}");

        FileInfo info;
        try
        {
            info = new FileInfo(path);
        }
        catch (Exception ex)
        {
            ReadToolLog.StatFailed(_logger, ex, path);
            return ToolResult.Error($"Cannot stat file: {ex.Message}");
        }

        string mime = DetectMimeType(path);

        // ── images ──────────────────────────────────────────────
        if (IsImageMimeType(mime))
        {
            if (info.Length > 20 * 1024 * 1024)
                return ToolResult.Error($"Image too large: {info.Length} bytes");

            // Host can attach bytes via metadata if vision is wired.
            // Don't dump base64 into the text channel by default (blows context).
            byte[] bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
            string b64 = Convert.ToBase64String(bytes);

            // #1757: the bytes are already in hand — the version is free here.
            string imageDigest = FileVersion.ComputeDigest(bytes);

            return ToolResult.Success(
                $"Image: {path} ({bytes.Length} bytes, {mime}). " +
                "Base64 is in metadata.imageBase64 for vision-capable hosts. " +
                FileVersion.Annotate(imageDigest),
                new
                {
                    path,
                    mimeType = mime,
                    sizeBytes = bytes.Length,
                    estimatedTokens = ImageTokenEstimate,
                    imageBase64 = b64,
                    fileVersion = FileVersion.Token(imageDigest)
                });
        }

        // ── reject obvious binary ────────────────────────────────
        if (mime == "application/pdf" || mime == "application/octet-stream")
        {
            if (IsBinaryFile(path, info.Length))
            {
                ReadToolLog.BinaryFileDetected(_logger, path);
                return ToolResult.Error(
                    $"Refusing to read binary file: {path} ({mime}, {info.Length} bytes).");
            }
        }
        else if (info.Length > 0 && IsBinaryFile(path, info.Length))
        {
            ReadToolLog.BinaryFileDetected(_logger, path);
            return ToolResult.Error($"Refusing to read binary file: {path} ({info.Length} bytes).");
        }

        if (info.Length > MaxFileBytes)
        {
            return ToolResult.Error(
                $"File too large ({info.Length} bytes). Max {MaxFileBytes}. " +
                "Use offset/limit on a smaller window, or another tool.");
        }

        // #1757: the version of the file the model is about to see. The raw
        // bytes are hashed in the same streaming pass that delivers the lines,
        // so the digest and the text come from one snapshot of the file. Null
        // when the read/digest cannot be completed.
        string? digest = null;
        using var digestHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        // ── text, streamed by line ───────────────────────────────
        int startLine = offset ?? 1; // 1-based
        int maxLines = limit ?? DefaultLineLimit; // always capped
        int skip = startLine - 1;

        var sb = new StringBuilder(Math.Min(MaxChars, 16 * 1024));
        int lineNo = 0;
        int taken = 0;
        bool truncatedByLines = false;
        bool truncatedByChars = false;
        int totalLinesSeen = 0;

        try
        {
            await using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite,
                64 * 1024,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            await using var hashing = new HashingReadStream(stream, digestHash);

            using var reader = new StreamReader(hashing, Encoding.UTF8,
                true, 64 * 1024);

            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string? line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                if (line is null)
                    break;

                totalLinesSeen++;
                lineNo++;

                if (lineNo <= skip)
                    continue;

                if (taken >= maxLines)
                {
                    truncatedByLines = true;
                    // If user gave explicit window, stop. Else keep counting? stop is fine.
                    break;
                }

                // Strip leftover CR if any weird file
                if (line.EndsWith('\r'))
                    line = line[..^1];

                string numbered = _hashline
                    ? $"[{lineNo:D4}#{Hashline.ComputeLineHash(line)}] {line}"
                    : $"[{lineNo:D4}] {line}";

                if (sb.Length + numbered.Length + 1 > MaxChars)
                {
                    truncatedByChars = true;
                    break;
                }

                if (sb.Length > 0)
                    sb.Append('\n');
                sb.Append(numbered);
                taken++;
            }

            bool digestReady = true;
            if (truncatedByLines || truncatedByChars)
            {
                // The text window stopped early; hash the rest of the file so
                // the token still describes the whole bytes on disk.
                try
                {
                    await hashing.DrainAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    // The version is an enrichment — a read must not fail
                    // because finishing the digest did.
                    digestReady = false;
                    ReadToolLog.VersionUnavailable(_logger, path, ex.Message);
                }
            }

            if (digestReady)
                digest = FileVersion.ToHex(digestHash.GetHashAndReset());
        }
        catch (Exception ex)
        {
            // ROP-A П.13: boundary message policy lives in one handler.
            ReadToolLog.ReadFailed(_logger, ex, path);
            return ToolResult.Error(ToolErrors.Handler(WellKnownTools.Read, cancellationToken, failurePrefix: "Failed to read: ")(ex));
        }

        string? version = null;
        string annotation = string.Empty;
        if (digest is not null)
        {
            version = FileVersion.Token(digest);
            annotation = FileVersion.Annotate(digest);
        }

        if (taken == 0 && skip > 0)
        {
            if (totalLinesSeen == 0)
            {
                return ToolResult.Error(
                    $"Offset {startLine} is beyond file end: the file has 0 lines (empty file).");
            }

            return ToolResult.Error(
                $"Offset {startLine} is beyond file end: the file has {totalLinesSeen} lines; " +
                $"valid offset range is 1..{totalLinesSeen}. Hint: use offset <= {totalLinesSeen} or omit offset.");
        }

        if (taken == 0)
            return ToolResult.Success(
                $"[empty file] {path} {annotation}",
                new { path, mimeType = mime, sizeBytes = info.Length, fileVersion = version });

        if (truncatedByLines || truncatedByChars)
        {
            // #1587: note wording from the output-limit seam — the line window
            // is user-guided (offset/limit hint), the char cap stays a tool
            // resource bound. Only one of the two stops can fire (the first
            // break exits the stream).
            if (truncatedByLines)
                sb.Append(ToolOutputLimit.TruncationNote(maxLines, "lines", "pass offset/limit to continue"));
            if (truncatedByChars)
                sb.Append(ToolOutputLimit.TruncationNote(MaxChars, "chars"));
        }

        // #1757: the version the model may hand back as expectedVersion.
        if (annotation.Length > 0)
            sb.Append('\n').Append(annotation);

        ReadToolLog.ReadComplete(_logger, taken, truncatedByLines || truncatedByChars);

        await OpenInLanguageServerAsync(path, cancellationToken).ConfigureAwait(false);

        return ToolResult.Success(
            sb.ToString(),
            new
            {
                path,
                mimeType = mime,
                sizeBytes = info.Length,
                startLine,
                linesReturned = taken,
                truncated = truncatedByLines || truncatedByChars,
                fileVersion = version
            });
    }

    /// <summary>
    ///     Auto-spawn hook: open text files in the language server so later
    ///     <c>lsp</c> queries (diagnostics/definition/references) see the
    ///     content. Best-effort — LSP must never break a read.
    /// </summary>
    private async Task OpenInLanguageServerAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            // #470: ctor-injected by the composition root; absent LSP just means
            // no auto-open enrichment (never a throw, never a service lookup).
            if (_lsp is not { } lsp)
                return;
            if (!lsp.SupportsFile(path))
                return;
            string text = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
            await lsp.OpenFileAsync(path, text, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ReadToolLog.LspAutoOpenFailed(_logger, ex, path);
        }
    }

    private static bool IsBinaryFile(string path, long length)   {
        try
        {
            int toRead = (int)Math.Min(length, BinaryProbeBytes);
            if (toRead == 0) return false;

            byte[] buffer = ArrayPool<byte>.Shared.Rent(toRead);
            try
            {
                using var fs = new FileStream(
                    path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite,
                    toRead, FileOptions.SequentialScan);
                int n = fs.Read(buffer, 0, toRead);
                return buffer.AsSpan(0, n).IndexOf((byte)0) >= 0;
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }
        catch
        {
            return true;
        }
    }

    private static string DetectMimeType(string path)
    {
        string ext = Path.GetExtension(path).ToLowerInvariant();
        return ext switch
        {
            ".txt" or ".md" or ".markdown" or ".log" or ".csv" or ".tsv" => "text/plain",
            ".json" or ".jsonc" or ".jsonl" => "application/json",
            ".xml" or ".csproj" or ".fsproj" or ".sln" or ".props" or ".targets" => "application/xml",
            ".html" or ".htm" => "text/html",
            ".css" or ".scss" or ".less" => "text/css",
            ".js" or ".mjs" or ".cjs" => "application/javascript",
            ".ts" or ".tsx" or ".jsx" => "application/typescript",
            ".cs" => "text/x-csharp",
            ".fs" or ".fsx" => "text/x-fsharp",
            ".py" => "text/x-python",
            ".go" => "text/x-go",
            ".rs" => "text/x-rust",
            ".java" => "text/x-java",
            ".kt" => "text/x-kotlin",
            ".c" or ".h" => "text/x-c",
            ".cpp" or ".cc" or ".hpp" or ".cxx" => "text/x-cpp",
            ".sql" => "application/sql",
            ".yaml" or ".yml" => "application/yaml",
            ".toml" => "application/toml",
            ".sh" or ".bash" or ".zsh" or ".ps1" or ".bat" or ".cmd" => "text/x-shellscript",
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".gif" => "image/gif",
            ".webp" => "image/webp",
            ".svg" => "image/svg+xml",
            ".pdf" => "application/pdf",
            _ => "application/octet-stream"
        };
    }

    private static bool IsImageMimeType(string mime)
        => MimeTypes.IsImage(mime) && !mime.Equals("image/svg+xml", StringComparison.OrdinalIgnoreCase);
    // svg — text XML; often better as text. Toggle if you want vision for svg.

    /// <summary>
    ///     Read-only stream that hashes every byte as it is read, so the text
    ///     pass and the file-version digest share one snapshot of the file.
    /// </summary>
    private sealed class HashingReadStream(Stream inner, IncrementalHash hash) : Stream
    {
        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            int read = inner.Read(buffer, offset, count);
            if (read > 0)
                hash.AppendData(buffer, offset, read);
            return read;
        }

        public override int Read(Span<byte> buffer)
        {
            int read = inner.Read(buffer);
            if (read > 0)
                hash.AppendData(buffer[..read]);
            return read;
        }

        public override async Task<int> ReadAsync(
            byte[] buffer,
            int offset,
            int count,
            CancellationToken cancellationToken)
        {
            int read = await inner.ReadAsync(buffer.AsMemory(offset, count), cancellationToken)
                .ConfigureAwait(false);
            if (read > 0)
                hash.AppendData(buffer, offset, read);
            return read;
        }

        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            int read = await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read > 0)
                hash.AppendData(buffer.Span[..read]);
            return read;
        }

        public async Task DrainAsync(CancellationToken cancellationToken)
        {
            byte[] buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
            try
            {
                while (await ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false) > 0)
                {
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

/// <summary>
///     SG1: BCL <c>[LoggerMessage]</c> delegates for <see cref="ReadTool" />.
///     Templates, levels and operands are 1-to-1 with the former <c>LogX</c> calls.
/// </summary>
internal static partial class ReadToolLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Debug, Message = "Reading: {Path} (offset={Offset}, limit={Limit})")]
    public static partial void Reading(ILogger logger, string path, int? offset, int? limit);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "Binary file detected: {Path}")]
    public static partial void BinaryFileDetected(ILogger logger, string path);

    [LoggerMessage(EventId = 3, Level = LogLevel.Debug, Message = "Read complete: {Lines} lines, Truncated={Truncated}")]
    public static partial void ReadComplete(ILogger logger, int lines, bool truncated);

    [LoggerMessage(EventId = 4, Level = LogLevel.Debug, Message = "LSP auto-open failed for {Path}")]
    public static partial void LspAutoOpenFailed(ILogger logger, Exception ex, string path);

    [LoggerMessage(EventId = 5, Level = LogLevel.Debug, Message = "File version unavailable for {Path}: {Error}")]
    public static partial void VersionUnavailable(ILogger logger, string path, string error);

    [LoggerMessage(EventId = 6, Level = LogLevel.Warning, Message = "Cannot stat file for read: {Path}")]
    public static partial void StatFailed(ILogger logger, Exception ex, string path);

    [LoggerMessage(EventId = 7, Level = LogLevel.Error, Message = "Read failed for {Path}")]
    public static partial void ReadFailed(ILogger logger, Exception ex, string path);
}
