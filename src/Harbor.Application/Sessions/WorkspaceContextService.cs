using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;

namespace Harbor.Application.Sessions;

/// <summary>
///     Discovers the workspace inputs of <see cref="SystemPromptContext" />:
///     project context files (<c>AGENTS.md</c>, <c>CLAUDE.md</c>) from the
///     session's working directory and skill files (<c>*.md</c>) from
///     <c>&lt;workdir&gt;/.harbor/skills</c> plus <c>~/.harbor/skills</c>
///     (ROP-C Z3 — the prompt builder rendered those sections, but the loop
///     hardcoded empty arrays).
/// </summary>
/// <remarks>
///     <para>
///         #1523: registered in the composition root as the singleton
///         <see cref="IWorkspaceContextSource" /> — the snapshot cache lives
///         on the instance, so its lifetime and invariants are declared in
///         one place and tests isolate via a fresh instance.
///     </para>
///     <para>
///         All lookups are existence-tolerant: a missing directory or file
///         yields an empty result, never a failure — a workspace without skills
///         is normal, not an error.
///     </para>
///     <para>
///         Skill format: <c>&lt;name&gt;/SKILL.md</c> in a skills root
///         (preferred — front-matter <c>name:</c>, else the directory name) or
///         a legacy flat <c>&lt;name&gt;.md</c> file. The description comes
///         from a front-matter <c>description:</c> line when present, otherwise
///         from the first non-empty line stripped of Markdown markers.
///         Skills are discovered from project, Harbor global, OpenCode global
///         and agents global roots; earlier roots shadow later ones by name.
///     </para>
///     <para>
///         Per-turn cost is bounded: two directory enumerations, a content
///         fingerprint of at most <see cref="MaxContextBytes" /> bytes per
///         context file, and the first few lines of every skill file. The
///         expensive prompt assembly itself stays behind
///         <c>CachingSystemPromptBuilder</c>'s content hash.
///     </para>
///     <para>
///         #2675 item 071: <c>HARBOR_IGNORE_GUIDANCE_FILES</c> (or its Amp alias
///         <c>AMP_IGNORE_GUIDANCE_FILES</c>) is a colon-separated glob list of
///         context file names to keep out of the prompt. Excluded files are
///         still readable by the tools on request; only prompt injection is
///         suppressed. The value participates in the snapshot version so a
///         change takes effect without a process restart.
///     </para>
///     <para>
///         #2675 item 070: candidates now come from
///         <see cref="GuidanceFileDiscovery"/>, so guidance files in ancestor
///         directories up to the user's home are always included and
///         <c>AGENT.md</c> is accepted as a fallback spelling. Ancestors are
///         labelled with their relative <c>../</c> path; working-directory
///         files keep their bare name for backward compatibility.
///     </para>
/// </remarks>
public sealed class WorkspaceContextService : IWorkspaceContextSource
{
    /// <summary>Project context files probed in each directory.</summary>
    public static readonly string[] ContextFileNames = GuidanceFileDiscovery.FileNames;

    private const string ProjectSkillsDir = ".harbor/skills";
    private const string SkillFileName = "SKILL.md";
    private const int MaxDescriptionLength = 160;
    private const string IgnoreGuidanceFilesVariable = "HARBOR_IGNORE_GUIDANCE_FILES";
    private const string AmpIgnoreGuidanceFilesVariable = "AMP_IGNORE_GUIDANCE_FILES";

    /// <summary>
    ///     Total byte budget shared by <em>all</em> project context files (#2230).
    ///     The old per-file 256 KiB valve did not bound the prompt at all: two
    ///     files under the cap contributed 512 KiB. Files are added in probed
    ///     order and the file that would cross the budget is cut to the bytes
    ///     that remain; later files are skipped with a warning.
    /// </summary>
    public const int MaxContextBytes = 32 * 1024;

    private static readonly byte[] Utf8Bom = Encoding.UTF8.GetPreamble();
    private static readonly byte[] Separator = [0];

    private sealed record CachedSnapshot(
        IReadOnlyList<ContextFile> Files,
        IReadOnlyList<SkillDescriptor> Skills,
        long Version);

    private readonly ConcurrentDictionary<string, CachedSnapshot> _cache = new(StringComparer.Ordinal);

    // Published once at composition time by SetLogger (or supplied by the
    // constructor). Post-construction writes go through Volatile.Write and every
    // read goes through Volatile.Read via Logger, so a load racing with a late
    // attachment sees either the old or the new logger, never a torn value
    // (#2591).
    private ILogger<WorkspaceContextService>? _logger;

    private ILogger<WorkspaceContextService>? Logger => Volatile.Read(ref _logger);

    /// <summary>
    ///     Create a workspace source. The logger is optional: the static migration
    ///     facade and tests that only assert discovery do not need it, while the
    ///     composition root supplies one so truncation warnings reach the log.
    /// </summary>
    public WorkspaceContextService(ILogger<WorkspaceContextService>? logger = null) => _logger = logger;

    /// <summary>
    ///     Give the shared facade instance its host logger once, at composition
    ///     time. The static facade owns one process-wide instance so DI and
    ///     pre-DI callers share a cache; attaching here keeps that identity while
    ///     letting budget warnings reach the log (#2230).
    /// </summary>
    /// <remarks>
    ///     Composition-time only: call once, before the first workspace load.
    ///     The field is written through <see cref="Volatile.Write{T}(ref T, T)" />
    ///     and read through <see cref="Volatile.Read{T}(ref T)" />, so a load that
    ///     races with a late attachment observes either the old logger or the new
    ///     one, never a torn value; callers must not use this to swap a logger on
    ///     a live instance (#2591).
    /// </remarks>
    public void SetLogger(ILogger<WorkspaceContextService> logger)
    {
        ArgumentNullException.ThrowIfNull(logger);
        Volatile.Write(ref _logger, logger);
    }

    /// <summary>
    ///     Cached variant of the two per-turn loads. The version is a SHA-256
    ///     fingerprint of the context files' metadata (last-write ticks and
    ///     length) plus each resolved skill root path and the metadata of the
    ///     files and <c>SKILL.md</c> entries inside it. Unchanged turns therefore
    ///     do not read or hash context-file contents; an mtime, size, root or
    ///     entry change invalidates the snapshot.
    /// </summary>
    public (IReadOnlyList<ContextFile> Files, IReadOnlyList<SkillDescriptor> Skills) GetOrLoadCached(string workingDirectory)
    {
        long version = ComputeVersion(workingDirectory);

        if (_cache.TryGetValue(workingDirectory, out var snap) && snap.Version == version)
            return (snap.Files, snap.Skills);

        var files = LoadContextFiles(workingDirectory);
        var skills = LoadSkills(workingDirectory);
        var entry = new CachedSnapshot(files, skills, version);
        _cache[workingDirectory] = entry;
        return (files, skills);
    }

    /// <summary>
    ///     Metadata-derived snapshot version. Each context file contributes its
    ///     last-write ticks and length, so an mtime or size change invalidates the
    ///     cache without re-reading file contents on unchanged turns. Skill roots
    ///     contribute their path plus entry metadata so a global seed, a stale
    ///     rewrite, or a HARBOR_HOME change cannot be hidden by a cached snapshot.
    /// </summary>
    private long ComputeVersion(string workingDirectory)
    {
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> scratch = stackalloc byte[sizeof(long)];
        try
        {
            string ignored = IgnoreGuidanceFilesValue;
            AppendChars(hash, ignored);
            hash.AppendData(Separator); // exclusion policy participates in the cache key

            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            foreach (GuidanceFileDiscovery.GuidanceFile candidate in GuidanceFileDiscovery.Discover(workingDirectory, home))
            {
                string name = Path.GetFileName(candidate.FullPath) ?? candidate.Label;
                if (IsIgnored(name, ignored))
                    continue;

                AppendChars(hash, candidate.Label);
                hash.AppendData(Separator); // field separator
                var info = new FileInfo(candidate.FullPath);
                if (info.Exists)
                {
                    AppendLong(hash, info.LastWriteTimeUtc.Ticks, scratch);
                    AppendLong(hash, info.Length, scratch);
                }
                hash.AppendData(Separator); // record separator
            }

            foreach (SkillRoot root in SkillRootCatalog.Default(workingDirectory))
            {
                AppendChars(hash, root.Source);
                hash.AppendData(Separator);
                AppendChars(hash, root.Directory);
                hash.AppendData(Separator);
                var rootInfo = new DirectoryInfo(root.Directory);
                if (rootInfo.Exists)
                {
                    AppendLong(hash, rootInfo.LastWriteTimeUtc.Ticks, scratch);
                    hash.AppendData(Separator);
                    AppendSkillRootEntries(hash, root.Directory, scratch);
                }
                else
                {
                    AppendLong(hash, -1, scratch);
                }
                hash.AppendData(Separator);
            }
        }
        catch (Exception ex)
        {
            // Best-effort version: a partial fingerprint can match a stale
            // snapshot and serve an outdated prompt. Log the cause instead of
            // failing silently.
            if (Logger is { } logger)
                WorkspaceContextServiceLog.VersionFingerprintFailed(logger, ex);
        }

        return BitConverter.ToInt64(hash.GetHashAndReset(), 0);
    }

    private static void AppendSkillRootEntries(IncrementalHash hash, string directory, Span<byte> scratch)
    {
        string[] files = Directory.GetFiles(directory, "*.md", SearchOption.TopDirectoryOnly);
        Array.Sort(files, StringComparer.Ordinal);
        for (int i = 0; i < files.Length; i++)
        {
            AppendChars(hash, Path.GetFileName(files[i]) ?? string.Empty);
            hash.AppendData(Separator);
            AppendFileStamp(hash, files[i], scratch);
        }

        string[] subdirs = Directory.GetDirectories(directory);
        Array.Sort(subdirs, StringComparer.Ordinal);
        for (int i = 0; i < subdirs.Length; i++)
        {
            AppendChars(hash, Path.GetFileName(subdirs[i]) ?? string.Empty);
            hash.AppendData(Separator);
            AppendFileStamp(hash, Path.Combine(subdirs[i], SkillFileName), scratch);
        }
    }

    private static void AppendFileStamp(IncrementalHash hash, string path, Span<byte> scratch)
    {
        var info = new FileInfo(path);
        if (info.Exists)
        {
            AppendLong(hash, info.LastWriteTimeUtc.Ticks, scratch);
            AppendLong(hash, info.Length, scratch);
        }
        else
        {
            AppendLong(hash, -1, scratch);
            AppendLong(hash, -1, scratch);
        }
        hash.AppendData(Separator);
    }

    /// <summary>
    ///     Colon-separated glob list of guidance files to keep out of the prompt.
    ///     The Harbor-native variable wins; the Amp spelling is accepted as an
    ///     alias. An empty value means no exclusions.
    /// </summary>
    private static string IgnoreGuidanceFilesValue =>
        Environment.GetEnvironmentVariable(IgnoreGuidanceFilesVariable)
        ?? Environment.GetEnvironmentVariable(AmpIgnoreGuidanceFilesVariable)
        ?? string.Empty;

    /// <summary>Match a context file name against the exclusion list (#2675 item 071).</summary>
    private static bool IsIgnored(string fileName, string patterns)
    {
        if (patterns.Length == 0)
            return false;

        foreach (string pattern in patterns.Split(':', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (pattern.Length == 0)
                continue;
            if (pattern == "*")
                return true;
            if (pattern[^1] == '*' && fileName.StartsWith(pattern[..^1], StringComparison.OrdinalIgnoreCase))
                return true;
            if (string.Equals(pattern, fileName, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    private static void AppendLong(IncrementalHash hash, long value, Span<byte> scratch)
    {
        System.Buffers.Binary.BinaryPrimitives.WriteInt64LittleEndian(scratch, value);
        hash.AppendData(scratch);
    }

    private static void AppendChars(IncrementalHash hash, ReadOnlySpan<char> chars)
    {
        Span<byte> scratch = stackalloc byte[128];
        while (chars.Length > 0)
        {
            int take = Math.Min(chars.Length, 32);
            int written = Encoding.UTF8.GetBytes(chars[..take], scratch);
            hash.AppendData(scratch[..written]);
            chars = chars[take..];
        }
    }

    /// <summary>Evict one directory from this instance's workspace cache (tests/benchmarks).</summary>
    public void Invalidate(string workingDirectory) => _cache.TryRemove(workingDirectory, out _);

    /// <summary>
    ///     Load project context files found in <paramref name="workingDirectory" />,
    ///     enforcing one byte budget across ALL of them (#2230). Files are added
    ///     in probed order; the file that would exceed the remaining budget is cut
    ///     to that remainder and every later file is skipped. Both decisions emit
    ///     a warning so the cut is visible in the log.
    /// </summary>
    public IReadOnlyList<ContextFile> LoadContextFiles(string workingDirectory)
    {
        var files = new List<ContextFile>(ContextFileNames.Length * 2);
        int remaining = MaxContextBytes;
        string ignored = IgnoreGuidanceFilesValue;
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        foreach (GuidanceFileDiscovery.GuidanceFile candidate in GuidanceFileDiscovery.Discover(workingDirectory, home))
        {
            string name = Path.GetFileName(candidate.FullPath) ?? candidate.Label;
            if (IsIgnored(name, ignored))
                continue;

            string label = candidate.Label;
            string path = candidate.FullPath;

            if (remaining <= 0)
            {
                Logger?.LogWarning(
                    "Project context budget: skipped '{File}' because the combined {Budget}-byte budget is already exhausted. Trim the guidance files or move content into a skill.",
                    label, MaxContextBytes);
                continue;
            }

            try
            {
                var info = new FileInfo(path);
                if (info.Length == 0)
                {
                    continue;
                }

                byte[] bytes = File.ReadAllBytes(path);
                if (bytes.Length > remaining)
                {
                    Logger?.LogWarning(
                        "Project context budget: truncated '{File}' to {Kept} of {Total} bytes under the combined {Budget}-byte budget. Trim the guidance files or move content into a skill.",
                        label, remaining, bytes.Length, MaxContextBytes);
                    bytes = bytes[..remaining];
                    remaining = 0;
                }
                else
                {
                    remaining -= bytes.Length;
                }

                files.Add(new ContextFile(label, Decode(bytes)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Unreadable context file — skip it; the prompt builds without it.
                if (Logger is { } logger)
                    WorkspaceContextServiceLog.ContextFileSkipped(logger, ex, name);
            }
        }

        return files;
    }

    /// <summary>Decode context bytes as UTF-8, dropping a leading BOM like <c>File.ReadAllText</c>.</summary>
    private static string Decode(byte[] bytes)
    {
        ReadOnlySpan<byte> span = bytes;
        if (span.StartsWith(Utf8Bom))
        {
            span = span[Utf8Bom.Length..];
        }
        return Encoding.UTF8.GetString(span);
    }

    /// <summary>
    ///     Render aggregated MCP server instructions as a prompt block
    ///     (ROP-D Z3). Returns <c>null</c> when no server reported instructions
    ///     so the builder skips the section entirely.
    /// </summary>
    public string? FormatMcpInstructions(IReadOnlyList<McpServerInstructions>? servers)
    {
        if (servers is null || servers.Count == 0)
        {
            return null;
        }

        var sb = new StringBuilder("Instructions from connected MCP servers:");
        foreach (McpServerInstructions server in servers)
        {
            sb.Append("\n- ").Append(server.ServerName).Append(": ")
              .Append(server.Instructions.ReplaceLineEndings(" "));
        }

        return sb.ToString();
    }

    /// <summary>
    ///     Load available skills from every default root: project-local,
    ///     Harbor global, OpenCode global, and agents global. Earlier roots win
    ///     on name collisions; missing roots contribute nothing.
    /// </summary>
    public IReadOnlyList<SkillDescriptor> LoadSkills(string workingDirectory) =>
        LoadSkillsFromRoots(SkillRootCatalog.Default(workingDirectory));

    /// <summary>
    ///     Testable core: the global skill directory is injected instead of
    ///     resolved from the user profile.
    /// </summary>
    public IReadOnlyList<SkillDescriptor> LoadSkills(string workingDirectory, string? globalSkillsDir)
    {
        string projectSkillsDir = Path.Combine(workingDirectory, ProjectSkillsDir);
        return LoadSkillsFromRoots(projectSkillsDir, globalSkillsDir);
    }

    /// <summary>
    ///     Load skills from explicit skills roots (e.g. CLI <c>skill list</c>
    ///     with injected roots). Project root wins on name collisions.
    ///     Does not add the OpenCode or agents roots; use the overload that
    ///     takes <see cref="SkillRoot" /> entries when those are wanted.
    /// </summary>
    /// <remarks>
    ///     #1240: the returned array is sorted by name (ordinal) — a frozen
    ///     snapshot the per-turn consumer (<c>SystemPromptBuilder</c>) iterates
    ///     as-is instead of paying an <c>OrderBy</c> per turn. Discovery walks
    ///     two roots (project, then global) and two shapes per root (flat, then
    ///     directory), so per-root ordering alone cannot yield a globally
    ///     sorted list; the sort here is what makes it total. A front-matter
    ///     <c>name:</c> can also reorder within one root for the same reason.
    /// </remarks>
    public IReadOnlyList<SkillDescriptor> LoadSkillsFromRoots(string? projectSkillsDir, string? globalSkillsDir)
    {
        var roots = new List<SkillRoot>(2);
        if (!string.IsNullOrEmpty(projectSkillsDir))
            roots.Add(new SkillRoot(projectSkillsDir, SkillRootCatalog.ProjectSource));
        if (!string.IsNullOrEmpty(globalSkillsDir))
            roots.Add(new SkillRoot(globalSkillsDir, SkillRootCatalog.HarborSource));
        return LoadSkillsFromRoots(roots);
    }

    /// <summary>
    ///     Load skills from an ordered root list. The first root to offer a
    ///     skill name (case-insensitive identity) keeps it; the returned
    ///     snapshot is sorted ordinal by name.
    /// </summary>
    public IReadOnlyList<SkillDescriptor> LoadSkillsFromRoots(IReadOnlyList<SkillRoot> roots)
    {
        var skills = new List<SkillDescriptor>();
        var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (roots is null)
            return [];

        for (int i = 0; i < roots.Count; i++)
            CollectSkills(roots[i].Directory, skills, seenNames);

        skills.Sort(CompareSkillsByName);
        return skills.ToArray();
    }

    private static int CompareSkillsByName(SkillDescriptor left, SkillDescriptor right) =>
        string.CompareOrdinal(left.Name, right.Name);

    private void CollectSkills(string? directory, List<SkillDescriptor> skills, HashSet<string> seenNames)
    {
        if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
        {
            return;
        }

        string[] skillFiles;
        try
        {
            skillFiles = Directory.GetFiles(directory, "*.md", SearchOption.TopDirectoryOnly);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (Logger is { } logger)
                WorkspaceContextServiceLog.SkillRootUnreadable(logger, ex, directory);
            return;
        }

        Array.Sort(skillFiles, StringComparer.Ordinal);

        foreach (string filePath in skillFiles)
        {
            string name = Path.GetFileNameWithoutExtension(filePath);
            if (name.Length == 0 || !seenNames.Add(name))
            {
                continue;
            }

            var (_, description) = ReadSkillMetadata(filePath);
            skills.Add(new SkillDescriptor(name, description, filePath));
        }

        CollectSkillDirectories(directory, skills, seenNames);
    }

    /// <summary>
    ///     Second discovery shape: <c>&lt;root&gt;/&lt;name&gt;/SKILL.md</c>.
    ///     The skill name is the front-matter <c>name:</c> when present, else
    ///     the directory name. Runs after the flat scan in the same root so a
    ///     flat <c>&lt;name&gt;.md</c> wins ties within one root (documented
    ///     precedence); project-vs-global shadowing is unchanged.
    /// </summary>
    private void CollectSkillDirectories(string? directory, List<SkillDescriptor> skills, HashSet<string> seenNames)
    {
        if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
        {
            return;
        }

        string[] subdirs;
        try
        {
            subdirs = Directory.GetDirectories(directory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (Logger is { } logger)
                WorkspaceContextServiceLog.SkillRootUnreadable(logger, ex, directory);
            return;
        }

        Array.Sort(subdirs, StringComparer.Ordinal);

        foreach (string subdir in subdirs)
        {
            string skillFile = Path.Combine(subdir, SkillFileName);
            if (!File.Exists(skillFile))
            {
                continue;
            }

            var (frontMatterName, description) = ReadSkillMetadata(skillFile);
            string name = frontMatterName ?? Path.GetFileName(subdir);
            if (string.IsNullOrEmpty(name) || !seenNames.Add(name))
            {
                continue;
            }

            skills.Add(new SkillDescriptor(name, description, skillFile));
        }
    }

    /// <summary>
    ///     Read a skill file once: front-matter <c>name:</c> (null when absent)
    ///     and the short description (front-matter <c>description:</c> when
    ///     present, else the first non-empty prose line stripped of Markdown
    ///     heading/list markers), capped to keep prompts lean.
    /// </summary>
    private (string? Name, string Description) ReadSkillMetadata(string filePath)
    {
        try
        {
            using var reader = new StreamReader(filePath);
            bool inFrontMatter = false;
            string? name = null;
            string? description = null;
            int linesRead = 0;
            while (linesRead++ < 20 && reader.ReadLine() is { } line)
            {
                if (linesRead == 1 && line.TrimEnd() == "---")
                {
                    inFrontMatter = true;
                    continue;
                }

                if (inFrontMatter)
                {
                    if (line.TrimEnd() == "---")
                    {
                        inFrontMatter = false;
                        continue;
                    }

                    // Issue #1580: the trim → case-insensitive prefix → trim
                    // → empty→null chain lives in FrontMatter.
                    if (name is null && FrontMatter.GetFrontMatterField(line, "name") is { } parsedName)
                    {
                        name = parsedName;
                    }

                    if (description is null && FrontMatter.GetFrontMatterField(line, "description") is { } parsedDescription)
                    {
                        // Cap stays here: the helper returns the raw field, the
                        // prompt-lean cap is a description-call-site policy.
                        description = Cap(parsedDescription);
                    }

                    continue;
                }

                if (description is null)
                {
                    string prose = line.TrimStart();
                    if (prose.Length > 0)
                    {
                        prose = prose.TrimStart('#', ' ', '-', '*').Trim();
                        if (prose.Length > 0)
                        {
                            description = Cap(prose);
                        }
                    }
                }
            }

            return (name, description ?? "No description provided.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Fall through to the generic descriptor below.
            if (Logger is { } logger)
                WorkspaceContextServiceLog.SkillFrontMatterUnreadable(logger, ex, filePath);
            return (null, "No description provided.");
        }
    }

    private static string Cap(string description) =>
        description.Length <= MaxDescriptionLength ? description : description[..MaxDescriptionLength];
}

/// <summary>
///     SG2: BCL <c>[LoggerMessage]</c> delegates for <see cref="WorkspaceContextService" />.
///     Each line closes an existence-tolerant fallback that used to swallow the
///     reason: a partial version fingerprint, a skipped context file, an
///     unreadable skill root, or a skill whose front-matter could not be read.
/// </summary>
internal static partial class WorkspaceContextServiceLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Debug, Message = "Workspace context version fingerprint failed; the snapshot version is derived from partial input")]
    public static partial void VersionFingerprintFailed(ILogger logger, Exception ex);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "Unreadable project context file '{File}' skipped while building the prompt")]
    public static partial void ContextFileSkipped(ILogger logger, Exception ex, string file);

    [LoggerMessage(EventId = 3, Level = LogLevel.Debug, Message = "Cannot enumerate skills in {Directory}; no skills contributed from this root")]
    public static partial void SkillRootUnreadable(ILogger logger, Exception ex, string directory);

    [LoggerMessage(EventId = 4, Level = LogLevel.Debug, Message = "Cannot read front-matter from skill file {File}; falling back to the directory name and generic description")]
    public static partial void SkillFrontMatterUnreadable(ILogger logger, Exception ex, string file);
}
