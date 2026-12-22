using System.Buffers;
using System.Text;
using System.Text.RegularExpressions;
using AutoCtor;
using Harbor.Abstractions.Extensions;
using Microsoft.Extensions.Logging;
using Result = CSharpFunctionalExtensions.Result;

namespace Harbor.Tools.Builtin;
/// <summary>
///     Fast recursive content search. Local disk: sync bulk I/O + dir prune + binary skip.
///     Parallel across files; stops at maxResults.
/// </summary>
[ToolInfo(
    "grep",
    "Grep",
    "Search file contents with regex. Returns matching lines as file:line:content. Recurses from path; skips VCS/build dirs and binary files.",
    Glyph = "🔍",
    PromptSnippet = "grep: Search file contents",
    PromptGuidelines = new[]
    {
        "Use `grep` to find code or text by content",
        "Pattern is a regular expression",
        "Use `include` to limit search (e.g. '*.cs' or '*.{cs,ts}')"
    })]
[AutoConstruct]
[ToolSchema]
[ToolParam("pattern", "string", Description = "Regular expression pattern", Required = true)]
[ToolParam("path", "string", Description = "Base directory or file (default: cwd)")]
[ToolParam("include", "string", Description = "File name glob (e.g. '*.cs')")]
[ToolParam("ignoreCase", "boolean", Description = "Case-insensitive (default: false)")]
[ToolParam("maxResults", "integer", Description = "Max matches (default: 100)")]
public sealed partial class GrepTool : ITool
{

    private const int MaxFileBytes = 2 * 1024 * 1024; // 2 MiB — skip monsters
    private const int BinaryProbeBytes = 8192;

    private static readonly HashSet<string> IgnoredDirNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".hg", ".svn", ".vs", ".idea", ".vscode",
        "node_modules", "bin", "obj", "dist", "build", "out",
        "target", "vendor", "__pycache__", ".next", ".nuxt",
        "coverage", "packages", ".turbo", ".cache"
    };

    private static readonly HashSet<string> IgnoredExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".gif", ".webp", ".ico", ".bmp", ".svg",
        ".woff", ".woff2", ".ttf", ".eot", ".otf",
        ".zip", ".gz", ".7z", ".rar", ".tar", ".bz2",
        ".dll", ".exe", ".so", ".dylib", ".a", ".o", ".pdb",
        ".pdf", ".doc", ".docx", ".xls", ".xlsx",
        ".mp3", ".mp4", ".wav", ".avi", ".mov",
        ".nupkg", ".jar", ".class", ".pyc", ".pyo"
    };
    private readonly ILogger<GrepTool> _logger;

    /// <inheritdoc />
    public ToolSafetyProfile SafetyProfile => ToolSafetyProfile.Path();

    /// <summary>
    ///     Single regex compilation point (ROP-A Z1 п.5) backed by the
    ///     bounded <see cref="BoundedRegexCache" /> flyweight (#1585):
    ///     validation and execution share one compiled instance for
    ///     (pattern, options) — across calls, not just within one.
    /// </summary>
    private static Result<Regex> CompileRegex(string pattern, RegexOptions options) =>
        Result.Try(
            () => BoundedRegexCache.Shared.GetOrAdd(
                pattern, options, TimeSpan.FromSeconds(2),
                static (p, o, t) => new Regex(p, o, t)),
            ex => $"Invalid regex: {ex.Message}");

    public Result ValidateArguments(JsonElement args)
    {
        Result<string> pattern = JsonArgValidator.RequiredNonEmptyString(
            args, "pattern", "Missing required argument 'pattern'.");
        if (pattern.IsFailure)
            return pattern;

        return CompileRegex(pattern.Value, RegexOptions.CultureInvariant);
    }

    public Task<ToolResult> ExecuteAsync(
        JsonElement args,
        ToolContext context,
        CancellationToken cancellationToken = default)
    {
        // Local FS grep is CPU/disk bound — run sync work on threadpool once,
        // not await-per-line (that was the main slowness).
        return Task.Run(() => ExecuteCore(args, context, cancellationToken), cancellationToken);
    }

    private ToolResult ExecuteCore(JsonElement args, ToolContext context, CancellationToken ct)
    {
        string pattern = args.GetProperty("pattern").GetString()!;
        // S2 (#376): the default root and relative resolution anchor at the
        // context working directory (the isolated worktree for sub-agent runs).
        string baseDir = !string.IsNullOrWhiteSpace(context.WorkingDirectory)
            ? context.WorkingDirectory!
            : Environment.CurrentDirectory;
        string path = JsonArgs.GetString(args, "path") ?? baseDir;
        string? include = JsonArgs.GetString(args, "include");
        bool ignoreCase = JsonArgs.GetBool(args, "ignoreCase");
        int maxResults = JsonArgs.GetClampedInt(args, "maxResults", 1, 10_000, 100);

        // One-shot search: Compiled is often slower (JIT of regex). MatchTimeout = safety.
        var options = RegexOptions.CultureInvariant
                      | (ignoreCase ? RegexOptions.IgnoreCase : RegexOptions.None);
        var compiled = CompileRegex(pattern, options);
        if (compiled.IsFailure)
            return ToolResult.Error(compiled.Error);
        Regex regex = compiled.Value;

        Regex? includeRx = null;
        if (!string.IsNullOrWhiteSpace(include))
            includeRx = GlobToRegex(include!);

        var resolvedPath = ToolPaths.ResolveAgainst(baseDir, path);
        if (resolvedPath.IsFailure)
            return ToolResult.Error(resolvedPath.Error);
        path = resolvedPath.Value;

        GrepToolLog.Grepping(_logger, pattern, path);

        var results = new List<string>(Math.Min(maxResults, 128));
        bool truncated = false;
        Action<string, Exception> reportUnreadableFile =
            (file, ex) => GrepToolLog.SkippingUnreadableFile(_logger, ex, file);
        Action<string, Exception> reportUnreadableDirectory =
            (dir, ex) => GrepToolLog.SkippingUnreadableDirectory(_logger, ex, dir);

        try
        {
            if (File.Exists(path))
            {
                if (IsSearchableFile(path, includeRx))
                {
                    GrepFile(path, regex, results, maxResults, ct, reportUnreadableFile);
                    ct.ThrowIfCancellationRequested();
                }
            }
            else if (Directory.Exists(path))
            {
                truncated = SearchDirectory(
                    path, regex, includeRx, results, maxResults, ct,
                    reportUnreadableFile, reportUnreadableDirectory);
            }
            else
            {
                return ToolResult.Error($"Path not found: {path}");
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return ToolResult.Error("grep cancelled");
        }

        if (results.Count == 0)
            return ToolResult.Success($"No matches for pattern '{pattern}' in {path}");

        GrepToolLog.GrepComplete(_logger, results.Count, truncated);

        return FormatResults(pattern, path, results, maxResults, truncated);
    }

    /// <summary>
    ///     Parallel search over enumerated files with early stop at
    ///     <paramref name="maxResults" />. Returns whether output was truncated.
    /// </summary>
    private static bool SearchDirectory(
        string path,
        Regex regex,
        Regex? includeRx,
        List<string> results,
        int maxResults,
        CancellationToken ct,
        Action<string, Exception> reportUnreadableFile,
        Action<string, Exception> reportUnreadableDirectory)
    {
        // Parallel over files; shared results list guarded by lock.
        // Early stop is cooperative (maxResults is the normal, successful end
        // of a search): cancelling a Parallel.ForEach token made the normal
        // truncated-grep path throw OperationCanceledException and
        // AggregateException on every worker, which polluted exception counters
        // and never surfaced to the caller. Workers now leave their scan on the
        // stop token without throwing; only a real caller cancellation throws,
        // once, after the loop.
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var stop = linked.Token;

        var files = EnumerateFilesFast(path, includeRx, reportUnreadableDirectory);
        bool truncated = false;

        Parallel.ForEach(
            files,
            new ParallelOptions
            {
                MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount)
            },
            (file, state) =>
            {
                if (ct.IsCancellationRequested || stop.IsCancellationRequested || results.Count >= maxResults)
                {
                    state.Stop();
                    return;
                }

                var local = new List<string>(4);
                GrepFile(file, regex, local, maxResults, stop, reportUnreadableFile);

                if (local.Count == 0)
                    return;

                lock (results)
                {
                    foreach (string line in local)
                    {
                        if (results.Count >= maxResults)
                        {
                            truncated = true;
                            linked.Cancel();
                            state.Stop();
                            break;
                        }
                        results.Add(line);
                    }

                    if (results.Count >= maxResults)
                    {
                        truncated = true;
                        linked.Cancel();
                        state.Stop();
                    }
                }
            });

        ct.ThrowIfCancellationRequested();
        return truncated;
    }

    /// <summary>Formats the match list with a count header.</summary>
    private static ToolResult FormatResults(
        string pattern,
        string path,
        List<string> results,
        int maxResults,
        bool truncated)
    {
        string header = truncated || results.Count >= maxResults
            ? $"Found {results.Count}+ matches (showing {results.Count}):"
            : $"Found {results.Count} matches:";

        // Join without LINQ. #1097 (per-call builder): FormatResults runs on
        // every grep invocation, so rent instead of allocating a fresh builder.
        // Synchronous composition on a cold path; ToString() materialises the
        // result before the pooled builder is returned on dispose.
        using var sb = StringBuilderPool.Rent(results.Count * 64);
        sb.Builder.AppendLine(header);
        foreach (string t in results)
            sb.Builder.AppendLine(t);

        return ToolResult.Success(
            sb.ToString().TrimEnd(),
            new { count = results.Count, pattern, path, truncated });
    }

    private static void GrepFile(
        string file,
        Regex regex,
        List<string> sink,
        int maxResults,
        CancellationToken ct,
        Action<string, Exception> reportUnreadable)
    {
        try
        {
            var info = new FileInfo(file);
            if (!info.Exists || info.Length == 0 || info.Length > MaxFileBytes)
                return;

            // Binary probe
            if (IsBinaryFile(file, info.Length, reportUnreadable))
                return;

            // Sync line scan — orders of magnitude faster than ReadLineAsync per line.
            // FileShare.ReadWrite so we don't fail on locked logs/editor files.
            using var stream = new FileStream(
                file,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite,
                64 * 1024,
                FileOptions.SequentialScan);

            using var reader = new StreamReader(stream, Encoding.UTF8, true, 64 * 1024);

            int lineNum = 0;
            while (reader.ReadLine() is { } line)
            {
                if (ct.IsCancellationRequested)
                    return;
                lineNum++;

                if (sink.Count >= maxResults)
                    return;

                // MatchTimeout on regex prevents catastrophic backtracking freezes
                if (!regex.IsMatch(line))
                    continue;

                // Cap absurdly long lines (minified)
                string display = line.Length > 400 ? string.Concat(line.AsSpan(0, 400), "…") : line;
                sink.Add($"{file}:{lineNum}: {display}");
            }
        }
        catch (Exception ex)
        {
            // unreadable / encoding / race — skip and say why
            reportUnreadable(file, ex);
        }
    }

    /// <summary>
    ///     Stack-based walk that never enters ignored directories (unlike AllDirectories + filter).
    ///     Directory levels are materialised inside the guard so an unreadable directory is
    ///     skipped instead of throwing out of the lazy enumeration.
    /// </summary>
    private static IEnumerable<string> EnumerateFilesFast(
        string root,
        Regex? includeRx,
        Action<string, Exception> reportUnreadableDirectory)
    {
        var stack = new Stack<string>();
        stack.Push(root);

        while (stack.Count > 0)
        {
            string dir = stack.Pop();
            string[] subdirs;
            try
            {
                subdirs = Directory.GetDirectories(dir);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                reportUnreadableDirectory(dir, ex);
                continue;
            }

            foreach (string sub in subdirs)
            {
                string name = Path.GetFileName(sub);
                if (IgnoredDirNames.Contains(name))
                    continue;
                stack.Push(sub);
            }

            string[] files;
            try
            {
                files = Directory.GetFiles(dir);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                reportUnreadableDirectory(dir, ex);
                continue;
            }

            foreach (string file in files)
            {
                if (!IsSearchableFile(file, includeRx))
                    continue;
                yield return file;
            }
        }
    }

    private static bool IsSearchableFile(string file, Regex? includeRx)
    {
        string ext = Path.GetExtension(file);
        if (ext.Length > 0 && IgnoredExtensions.Contains(ext))
            return false;

        if (includeRx is not null && !includeRx.IsMatch(Path.GetFileName(file)))
            return false;

        return true;
    }

    private static bool IsBinaryFile(
        string path,
        long length,
        Action<string, Exception> reportProbeFailed)
    {
        try
        {
            int toRead = (int)Math.Min(length, BinaryProbeBytes);
            byte[] buffer = ArrayPool<byte>.Shared.Rent(toRead);
            try
            {
                using var fs = new FileStream(
                    path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite,
                    toRead, FileOptions.SequentialScan);
                int n = fs.Read(buffer, 0, toRead);
                // NUL byte ⇒ binary
                return buffer.AsSpan(0, n).IndexOf((byte)0) >= 0;
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            reportProbeFailed(path, ex);
            return true; // treat unreadable as skip
        }
    }

    private static Regex GlobToRegex(string glob)
    {
        // support simple "*.cs" and "*.{cs,ts}" lightly
        if (glob.Contains('{', StringComparison.Ordinal) && glob.Contains('}', StringComparison.Ordinal))
        {
            // very small brace expand: *.{cs,ts} → *.(cs|ts)
            int start = glob.IndexOf('{');
            int end = glob.IndexOf('}');
            if (start >= 0 && end > start)
            {
                string before = glob[..start];
                string after = glob[(end + 1)..];
                string[] alts = glob.Substring(start + 1, end - start - 1).Split(',');
                glob = before + "(" + string.Join("|", alts.Select(a => a.Trim())) + ")" + after;
            }
        }

        string pattern = "^" + Regex.Escape(glob)
                                 .Replace("\\*", ".*", StringComparison.Ordinal)
                                 .Replace("\\?", ".", StringComparison.Ordinal)
                                 // un-escape grouping we introduced for braces
                                 .Replace("\\(", "(", StringComparison.Ordinal)
                                 .Replace("\\)", ")", StringComparison.Ordinal)
                                 .Replace("\\|", "|", StringComparison.Ordinal)
                             + "$";

        // Flyweight (#1585): cache instance reuse for an unchanged include glob.
        return BoundedRegexCache.Shared.GetOrAdd(
            pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
            TimeSpan.FromSeconds(1),
            static (p, o, t) => new Regex(p, o, t));
    }
}

/// <summary>
///     SG1: BCL <c>[LoggerMessage]</c> delegates for <see cref="GrepTool" />.
///     Templates, levels and operands are 1-to-1 with the former <c>LogX</c> calls.
/// </summary>
internal static partial class GrepToolLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Debug, Message = "Grep: {Pattern} from {Path}")]
    public static partial void Grepping(ILogger logger, string pattern, string path);

    [LoggerMessage(EventId = 2, Level = LogLevel.Debug, Message = "Grep complete: {Count} matches, Truncated={Truncated}")]
    public static partial void GrepComplete(ILogger logger, int count, bool truncated);

    [LoggerMessage(EventId = 3, Level = LogLevel.Trace, Message = "grep: skipping unreadable file {File}")]
    public static partial void SkippingUnreadableFile(ILogger logger, Exception ex, string file);

    [LoggerMessage(EventId = 4, Level = LogLevel.Trace, Message = "grep: skipping unreadable directory {Dir}")]
    public static partial void SkippingUnreadableDirectory(ILogger logger, Exception ex, string dir);
}
