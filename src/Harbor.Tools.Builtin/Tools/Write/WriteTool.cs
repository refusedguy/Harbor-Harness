using System.Text;
using Harbor.Abstractions.Lsp;
using Microsoft.Extensions.Logging;
using Result = CSharpFunctionalExtensions.Result;

namespace Harbor.Tools.Builtin;
/// <summary>
///     Writes/overwrites a text file. Sequential. Creates parent dirs by default.
/// </summary>
[ToolInfo(
    "write",
    "Write",
    "Write content to a file (create or overwrite). Creates parent directories by default.",
    Glyph = "✚",
    ExecutionMode = ExecutionMode.Sequential,
    PromptSnippet = "write: Write file contents",
    PromptGuidelines = new[]
    {
        "Use `write` to create new files or fully replace existing ones",
        "For small changes prefer `edit` after `read`",
        "Paths are absolute or relative to the working directory",
        "Pass expectedVersion (the [file-version: …] token from your last read/write/edit) so an external change is rejected instead of overwritten"
    })]
[ToolSchema]
[ToolParam("path", "string", Description = "File path to write", Required = true)]
[ToolParam("content", "string", Description = "Full file content", Required = true)]
[ToolParam("createDirs", "boolean", Description = "Create parent dirs (default: true)")]
[ToolParam("expectedVersion", "string", Description = "Version of the file as you last read it (the [file-version: sha256:…] token). The write is rejected when the file changed on disk since")]
public sealed partial class WriteTool : ITool
{

    private const int MaxContentChars = 5_000_000; // hard safety vs runaway model output
    private readonly ILogger<WriteTool> _logger;

    /// <summary>Language server used for the diagnostics note; null when the host wired no LSP.</summary>
    private readonly ILspService? _lsp;

    /// <summary>Construct a write tool, optionally with a language server.</summary>
    /// <param name="logger">Logger for diagnostics.</param>
    /// <param name="lsp">Optional language server for post-write diagnostics.</param>
    public WriteTool(ILogger<WriteTool> logger, ILspService? lsp = null)
    {
        _logger = logger;
        _lsp = lsp;
    }

    /// <inheritdoc />
    public ToolSafetyProfile SafetyProfile => ToolSafetyProfile.Path();

    public Result ValidateArguments(JsonElement args)
    {
        Result path = JsonArgValidator.RequiredPath(args);
        if (path.IsFailure)
            return path;

        Result<string> contentResult = JsonArgValidator.RequiredStringPresent(
            args, "content", "Missing required argument 'content'.");
        if (contentResult.IsFailure)
            return contentResult;

        string content = contentResult.Value;
        if (content.Length > MaxContentChars)
            return Result.Failure(
                $"content too large ({content.Length} chars; max {MaxContentChars}).");

        // #1757: the compare-and-swap base. Validated here so a malformed
        // token fails before the file is touched, not after. The argument is
        // optional — absent means "no freshness constraint", which is the
        // pre-#1757 behaviour.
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

        string content = args.GetProperty("content").GetString() ?? string.Empty;
        bool createDirs = GetBoolDefaultTrue(args, "createDirs");

        if (content.Length > MaxContentChars)
            return ToolResult.Error(
                $"content too large ({content.Length} chars; max {MaxContentChars}).");

        // S2 (#376): relative paths resolve against the context working
        // directory (the isolated worktree for sub-agent runs).
        string baseDir = !string.IsNullOrWhiteSpace(context.WorkingDirectory)
            ? context.WorkingDirectory!
            : Environment.CurrentDirectory;
        var resolvedPath = ToolPaths.ResolveAgainst(baseDir, rawPath)
            .Bind(p => SymlinkGuard.Check(p, baseDir).Map(() => p));
        if (resolvedPath.IsFailure)
            return ToolResult.Error(resolvedPath.Error);
        string path = resolvedPath.Value;

        WriteToolLog.Writing(_logger, path, content.Length);

        if (Directory.Exists(path))
            return ToolResult.Error($"Path is a directory, not a file: {path}");

        // #1757: compare-and-swap. When the caller states which version of the
        // file it observed, a file that moved on in the meantime is rejected
        // instead of silently overwritten. The current bytes are read once as
        // a single snapshot; the digest comes from that same snapshot, so a
        // mismatch is reported against the bytes that are on disk right now.
        string? expectedVersion = JsonArgs.GetString(args, "expectedVersion");
        if (!string.IsNullOrWhiteSpace(expectedVersion))
        {
            string? currentDigest;
            try
            {
                byte[]? snapshot = await FileVersion.ReadSnapshotAsync(path, cancellationToken)
                    .ConfigureAwait(false);
                currentDigest = snapshot is null ? null : FileVersion.ComputeDigest(snapshot);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                WriteToolLog.VersionCheckReadFailed(_logger, ex, path);
                return ToolResult.Error(
                    $"Failed to read {path} for the version check: {ex.Message}");
            }

            Result cas = FileVersion.Check(path, expectedVersion, currentDigest);
            if (cas.IsFailure)
            {
                WriteToolLog.VersionMismatch(_logger, path, cas.Error);
                return ToolResult.Error(cas.Error);
            }
        }

        bool existed = File.Exists(path);
        var encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        // Encode once: the bytes written and the reported version come from
        // the same snapshot.
        byte[] payload = encoding.GetBytes(content);
        try
        {
            if (createDirs)
            {
                string? dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir); // no-op if exists
            }
            else
            {
                string? dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    return ToolResult.Error($"Parent directory does not exist: {dir}");
            }

            // Explicit UTF-8 no BOM — stable across runtimes

            await File.WriteAllBytesAsync(path, payload, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return ToolResult.Error("write cancelled");
        }
        catch (UnauthorizedAccessException ex)
        {
            WriteToolLog.AccessDenied(_logger, ex, path);
            return ToolResult.Error($"Access denied: {ex.Message}");
        }
        catch (IOException ex)
        {
            WriteToolLog.IoFailed(_logger, ex, path);
            return ToolResult.Error($"I/O error: {ex.Message}");
        }
        catch (Exception ex)
        {
            WriteToolLog.WriteError(_logger, ex, path, ex.Message);
            return ToolResult.Error($"Failed to write: {ex.Message}");
        }

        string action = existed ? "Overwrote" : "Created";
        int bytes = payload.Length;

        // #1757: the version of what was just written, so the model can keep
        // writing against the file it now knows without re-reading it.
        string digest = FileVersion.ComputeDigest(payload);
        string note = await LspDiagnosticsFeedback.BuildAsync(
            _lsp, path, content, _logger, cancellationToken).ConfigureAwait(false);

        return ToolResult.Success(
            $"{action} {path} ({content.Length} chars, {bytes} bytes) {FileVersion.Annotate(digest)}{note}",
            new
            {
                path,
                chars = content.Length,
                bytes,
                created = !existed,
                overwritten = existed,
                fileVersion = FileVersion.Token(digest)
            })
        with { Effect = ToolResultEffect.FileChange };
    }

    private static bool GetBoolDefaultTrue(JsonElement args, string name)
        => JsonArgs.GetBoolOrNull(args, name) ?? true;
}

/// <summary>
///     SG1: BCL <c>[LoggerMessage]</c> delegates for <see cref="WriteTool" />.
///     Templates, levels and operands are 1-to-1 with the former <c>LogX</c> calls.
/// </summary>
internal static partial class WriteToolLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Writing: {Path} ({Chars} chars)")]
    public static partial void Writing(ILogger logger, string path, int chars);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "Write error: {Path}: {Error}")]
    public static partial void WriteError(ILogger logger, Exception ex, string path, string error);

    [LoggerMessage(EventId = 3, Level = LogLevel.Warning, Message = "Write rejected — file version changed: {Path}: {Reason}")]
    public static partial void VersionMismatch(ILogger logger, string path, string reason);

    [LoggerMessage(EventId = 4, Level = LogLevel.Warning, Message = "Could not read {Path} for the version check")]
    public static partial void VersionCheckReadFailed(ILogger logger, Exception ex, string path);

    [LoggerMessage(EventId = 5, Level = LogLevel.Warning, Message = "Access denied writing {Path}")]
    public static partial void AccessDenied(ILogger logger, Exception ex, string path);

    [LoggerMessage(EventId = 6, Level = LogLevel.Error, Message = "I/O error writing {Path}")]
    public static partial void IoFailed(ILogger logger, Exception ex, string path);
}
