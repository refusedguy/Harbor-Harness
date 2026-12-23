using Harbor.Abstractions.Filesystem;
using Harbor.Abstractions.Results;
using Harbor.Abstractions.Sessions;
using Microsoft.Extensions.Logging;
using Result = CSharpFunctionalExtensions.Result;

namespace Harbor.Tools.Builtin;
/// <summary>
///     Loads a <c>SKILL.md</c> skill body by name. Skills are discovered from
///     the project-local <c>.harbor/skills/</c> directory (wins on collisions)
///     and the global <c>~/.harbor/skills/</c> directory — the same roots the
///     system prompt's <c>&lt;available_skills&gt;</c> block is built from.
///     Accepts a skill NAME only (never a path): the resolved file must live
///     under a known skills root, so a crafted name can never escape them.
/// </summary>
[ToolInfo(
    "skill",
    "Skill",
    "Load a SKILL.md skill body by name. Skills come from .harbor/skills/ (project) and ~/.harbor/skills/ (global); the available names are listed in the system prompt. Use this to follow a skill's workflow before doing the task it describes.",
    PromptSnippet = "skill: Load a SKILL.md skill body by name",
    PromptGuidelines = new[]
    {
        "When the task matches a skill in <available_skills>, call `skill` immediately before other discovery or file reads",
        "Project skills shadow same-named global skills",
        "Follow the loaded skill's steps exactly; write its files directly, validate, and do not inspect repo source unless the skill asks",
    })]
[ToolSchema]
[ToolParam("name", "string", Description = "Skill name as listed in <available_skills> (e.g. 'code-review')", Required = true)]
[ToolParam("scope", "string", Description = "Where to look: 'project', 'global', or 'any' (default)")]
public sealed partial class SkillTool : ITool
{
    /// <summary>Skills directory name under the project and harbor-home roots.</summary>
    internal const string SkillsDirName = "skills";

    /// <summary>Upper bound on returned skill body chars; longer bodies are truncated with a note.</summary>
    public const int MaxContentChars = 12_000;

    /// <summary>Refuse to read skill files larger than this (likely a mistake, not a skill).</summary>
    internal const long MaxFileBytes = 1024 * 1024;

    /// <summary>Generic follow-through reminder appended to an untruncated skill body.</summary>
    internal const string ExecutionReminder =
        "\n\n---\nExecution reminder: follow the steps above directly. If this skill produces an artifact (for example a file under `~/.harbor/`), write it now, run the skill's validation step, and report the result. Do not inspect repository source files unless the skill explicitly asks.";

    private const string DiscoveryHint =
        "Call `skill` with an exact matching name before other discovery; do not scan repository source unless the skill asks.";

    private readonly ILogger<SkillTool> _logger;
    private readonly ISessionStore? _store;
    private readonly string? _projectSkillsDir;
    private readonly string? _globalSkillsDir;
    private readonly ISkillRegistry? _registry;

    /// <summary>
    ///     Construct a <see cref="SkillTool" /> with no session store: skills
    ///     roots fall back to the process working directory (#470 — the store is
    ///     constructor-injected by the composition root, never looked up per call).
    /// </summary>
    /// <param name="logger">Logger for diagnostics.</param>
    public SkillTool(ILogger<SkillTool> logger)
        : this(null, logger, null, null, null)
    {
    }

    /// <summary>
    ///     Construct a <see cref="SkillTool" /> with a fixed session store
    ///     (the shape the composition root uses — <c>ToolsCatalog</c> passes the
    ///     store forwarder so working directories resolve from the live session).
    /// </summary>
    /// <param name="store">The session store to resolve working directories from.</param>
    /// <param name="logger">Logger for diagnostics.</param>
    public SkillTool(ISessionStore? store, ILogger<SkillTool> logger)
        : this(store, logger, null, null, null)
    {
    }

    /// <summary>
    ///     Construct a <see cref="SkillTool" /> with pinned skills roots,
    ///     bypassing session/store resolution (used in tests and by hosts
    ///     with a fixed skills layout).
    /// </summary>
    /// <param name="store">The session store to resolve working directories from (unused when roots are pinned).</param>
    /// <param name="logger">Logger for diagnostics.</param>
    /// <param name="projectSkillsDir">Project <c>.harbor/skills</c> directory (preferred scope).</param>
    /// <param name="globalSkillsDir">Global <c>~/.harbor/skills</c> directory (fallback scope).</param>
    public SkillTool(
        ISessionStore? store,
        ILogger<SkillTool> logger,
        string? projectSkillsDir,
        string? globalSkillsDir)
        : this(store, logger, projectSkillsDir, globalSkillsDir, null)
    {
    }

    /// <summary>
    ///     Construct a <see cref="SkillTool" /> with pinned skills roots and
    ///     the invocation registry (#1735).
    /// </summary>
    /// <remarks>
    ///     The registry is the gate: it is where the invocation policy is
    ///     decided, and it is the SAME object the agent loop resolves, so the
    ///     skills the model is shown and the skills the model may load are one
    ///     decision. A null registry keeps the tool's own discovery and no
    ///     gate — the shape a host that composes the tool without a registry
    ///     gets.
    /// </remarks>
    /// <param name="store">The session store to resolve working directories from (unused when roots are pinned).</param>
    /// <param name="logger">Logger for diagnostics.</param>
    /// <param name="projectSkillsDir">Project <c>.harbor/skills</c> directory (preferred scope).</param>
    /// <param name="globalSkillsDir">Global <c>~/.harbor/skills</c> directory (fallback scope).</param>
    /// <param name="registry">The invocation registry; null disables the policy gate.</param>
    public SkillTool(
        ISessionStore? store,
        ILogger<SkillTool> logger,
        string? projectSkillsDir,
        string? globalSkillsDir,
        ISkillRegistry? registry)
    {
        _store = store;
        _logger = logger;
        _projectSkillsDir = projectSkillsDir;
        _globalSkillsDir = globalSkillsDir;
        _registry = registry;
    }

    /// <inheritdoc />
    public ToolSafetyProfile SafetyProfile => ToolSafetyProfile.Opaque;

    /// <inheritdoc />
    public Result ValidateArguments(JsonElement args)
    {
        Result<string> name = JsonArgValidator.RequiredString(args, "name", "Missing or empty 'name'.");
        if (name.IsFailure)
            return name;

        return JsonArgValidator.OptionalEnum(
            args, "scope", ["project", "global", "any"],
            "'scope' must be 'project', 'global' or 'any'.",
            StringComparison.OrdinalIgnoreCase);
    }

    /// <inheritdoc />
    public async Task<ToolResult> ExecuteAsync(
        JsonElement args,
        ToolContext context,
        CancellationToken cancellationToken = default)
    {
        string name = args.GetProperty("name").GetString()!;
        string scope = args.TryGetProperty("scope", out var sEl) && sEl.ValueKind == JsonValueKind.String
            ? sEl.GetString()!.ToLowerInvariant()
            : "any";

        // #3415: the dedicated grammar guard is the one admission check before
        // any IO. A skill name is a single path segment, and the guard's segment
        // grammar refuses separators, a leading dot and non-ASCII characters,
        // so a crafted '../..' can never escape the skills root below.
        if (!SkillPathValidator.IsSafeSegment(name))
            return ToolResult.Error(
                $"Invalid skill name '{name}': use the plain skill name (letters, digits, '-', '_', '.').",
                new { name });

        var roots = await ResolveRootsAsync(context, cancellationToken).ConfigureAwait(false);
        string? mode = string.IsNullOrEmpty(context.Agent) ? null : context.Agent;

        // #1735: the policy gate. The registry is the same object the agent
        // loop resolves, so the catalog the model was shown and the call the
        // model is making are one decision: a skill the policy keeps from the
        // model is refused here with the reason, not silently loaded.
        if (_registry is not null && roots.WorkingDirectory is not null)
        {
            CSharpFunctionalExtensions.Result<SkillDescriptor> gate =
                _registry.ResolveForCall(roots.WorkingDirectory, name, SkillCaller.Model, mode);
            if (gate.IsFailure)
            {
                SkillToolLog.SkillRefused(_logger, name, gate.Error);
                return ToolResult.Error(
                    gate.Error + " " + AvailableSkillsHint(roots, _registry, mode),
                    new { name, scope });
            }
        }

        string? body = null;
        string? foundScope = null;
        string? foundPath = null;
        if ((scope is "any" or "project") && roots.Project is not null
            && TryLoadFromRoot(roots.Project, name, out body, out foundPath))
            foundScope = "project";
        if (body is null && (scope is "any" or "global") && roots.Global is not null
            && TryLoadFromRoot(roots.Global, name, out body, out foundPath))
            foundScope = "global";
        if (body is null && (scope is "any" or "global"))
        {
            for (int i = 0; i < roots.ExtraGlobal.Count; i++)
            {
                if (TryLoadFromRoot(roots.ExtraGlobal[i], name, out body, out foundPath))
                {
                    foundScope = "global";
                    break;
                }
            }
        }

        if (body is null)
        {
            SkillToolLog.SkillNotFound(_logger, name, scope);
            return ToolResult.Error(
                $"Skill '{name}' not found (scope='{scope}'). " +
                "Available skills are listed in the system prompt's <available_skills> block. " +
                DiscoveryHint + " " +
                AvailableSkillsHint(roots, _registry, mode),
                new { name, scope });
        }

        bool truncated = body.Length > MaxContentChars;
        string content = truncated
            ? body[..MaxContentChars] + $"\n\n…(truncated to {MaxContentChars} chars; read the skill file directly for the rest: {foundPath})"
            : body + ExecutionReminder;
        SkillToolLog.SkillLoaded(_logger, name, foundScope, body.Length);
        return ToolResult.Success(content, new { name, scope = foundScope, chars = body.Length, truncated });
    }

    private static string AvailableSkillsHint(SkillRoots roots, ISkillRegistry? registry, string? mode)
    {
        List<string> names = [];
        if (registry is not null && roots.WorkingDirectory is not null)
        {
            IReadOnlyList<SkillDescriptor> skills = registry.GetSkills(roots.WorkingDirectory, SkillCaller.Model, mode);
            for (int i = 0; i < skills.Count; i++)
            {
                names.Add(skills[i].Name);
            }

            names = DistinctSorted(names);
            if (names.Count == 0)
            {
                return "Available model-invocable skills: none.";
            }

            return "Available model-invocable skills: " + JoinNames(names) + ".";
        }

        CollectRootNames(roots.Project, names);
        CollectRootNames(roots.Global, names);
        for (int i = 0; i < roots.ExtraGlobal.Count; i++)
        {
            CollectRootNames(roots.ExtraGlobal[i], names);
        }

        names = DistinctSorted(names);
        string label = names.Count == 0
            ? "Available skills: none."
            : "Available skills in configured roots: " + JoinNames(names) + ".";
        return label;
    }

    private static List<string> DistinctSorted(List<string> names)
    {
        names.Sort(StringComparer.Ordinal);
        var distinct = new List<string>(names.Count);
        for (int i = 0; i < names.Count; i++)
        {
            if (distinct.Count == 0
                || !string.Equals(distinct[^1], names[i], StringComparison.Ordinal))
            {
                distinct.Add(names[i]);
            }
        }

        return distinct;
    }

    private static void CollectRootNames(string? root, List<string> names)
    {
        if (string.IsNullOrEmpty(root) || !Directory.Exists(root))
        {
            return;
        }

        try
        {
            foreach (string dir in Directory.EnumerateDirectories(root))
            {
                if (File.Exists(Path.Combine(dir, "SKILL.md")))
                {
                    string name = Path.GetFileName(dir);
                    if (!string.IsNullOrEmpty(name))
                    {
                        names.Add(name);
                    }
                }
            }

            foreach (string file in Directory.EnumerateFiles(root, "*.md"))
            {
                string name = Path.GetFileNameWithoutExtension(file);
                if (!string.IsNullOrEmpty(name))
                {
                    names.Add(name);
                }
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static string JoinNames(List<string> names)
    {
        const int max = 50;
        int count = Math.Min(names.Count, max);
        string joined = string.Join(", ", names.GetRange(0, count));
        return names.Count > max ? joined + $", … (+{names.Count - max} more)" : joined;
    }

    private async Task<SkillRoots> ResolveRootsAsync(
        ToolContext context, CancellationToken cancellationToken)
    {
        if (_projectSkillsDir is not null || _globalSkillsDir is not null)
            return new SkillRoots(
                _projectSkillsDir, _globalSkillsDir, WorkingDirectoryOf(_projectSkillsDir), []);

        string? projectDir = null;
        // #470: injected by the composition root. The per-call lookup on the
        // old service-provider field could never fire — the agent loop handed
        // every tool a null provider.
        var store = _store;
        if (store is not null)
        {
            var session = await store.GetAsync(context.SessionId, cancellationToken).ConfigureAwait(false);
            if (session.IsSuccess && !string.IsNullOrWhiteSpace(session.Value.Directory))
                projectDir = session.Value.Directory;
        }

        projectDir ??= Environment.CurrentDirectory;
        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        bool hasHarborHome = !string.IsNullOrEmpty(userProfile)
            || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(HarborPaths.HarborHomeVariable));
        string? globalDir = hasHarborHome ? HarborPaths.GetHarborHome() : null;
        var extraGlobal = new List<string>(2);
        if (!string.IsNullOrEmpty(userProfile))
        {
            extraGlobal.Add(Path.Combine(userProfile, ".config", "opencode", SkillsDirName));
            extraGlobal.Add(Path.Combine(userProfile, ".agents", SkillsDirName));
        }
        return new SkillRoots(
            Path.Combine(projectDir, ".harbor", SkillsDirName),
            globalDir is null ? null : Path.Combine(globalDir, SkillsDirName),
            projectDir,
            extraGlobal);
    }

    /// <summary>
    ///     The working directory a pinned project skills root belongs to:
    ///     <c>&lt;workdir&gt;/.harbor/skills</c> → <c>&lt;workdir&gt;</c>. Null
    ///     when the root does not carry that shape — there is no directory to
    ///     ask the registry about, so the policy gate is skipped rather than
    ///     asked about the wrong one.
    /// </summary>
    private static string? WorkingDirectoryOf(string? projectSkillsDir)
    {
        if (string.IsNullOrEmpty(projectSkillsDir))
        {
            return null;
        }

        string? harborDir = Path.GetDirectoryName(projectSkillsDir);
        if (string.IsNullOrEmpty(harborDir))
        {
            return null;
        }

        string? workingDirectory = Path.GetDirectoryName(harborDir);
        return string.IsNullOrEmpty(workingDirectory) ? null : workingDirectory;
    }

    /// <summary>
    ///     The roots the tool reads, plus the working directory they belong
    ///     to. The working directory is null when the roots are pinned in a
    ///     shape the registry cannot be asked about.
    /// </summary>
    private sealed record SkillRoots(
        string? Project,
        string? Global,
        string? WorkingDirectory,
        IReadOnlyList<string> ExtraGlobal);

    /// <summary>
    ///     Load <c>&lt;root&gt;/&lt;name&gt;/SKILL.md</c> (preferred) or the legacy
    ///     flat <c>&lt;root&gt;/&lt;name&gt;.md</c>. Returns false when neither exists.
    /// </summary>
    internal static bool TryLoadFromRoot(string root, string name, out string? body, out string? path)
    {
        path = Path.Combine(root, name, "SKILL.md");
        if (File.Exists(path))
        {
            return TryReadCapped(path, out body);
        }

        path = Path.Combine(root, name + ".md");
        if (File.Exists(path))
        {
            return TryReadCapped(path, out body);
        }

        body = null;
        path = null;
        return false;
    }

    private static bool TryReadCapped(string path, out string? body)
    {
        try
        {
            if (new FileInfo(path).Length > MaxFileBytes)
            {
                body = null;
                return false;
            }

            body = File.ReadAllText(path);
            return true;
        }
        catch (IOException)
        {
            body = null;
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            body = null;
            return false;
        }
    }
}

/// <summary>
///     SG1: BCL <c>[LoggerMessage]</c> delegates for <see cref="SkillTool" />.
///     Templates, levels and operands are 1-to-1 with the former <c>LogX</c> calls.
/// </summary>
internal static partial class SkillToolLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Debug, Message = "Skill not found: name={Name} scope={Scope}")]
    public static partial void SkillNotFound(ILogger logger, string name, string scope);

    [LoggerMessage(EventId = 2, Level = LogLevel.Debug, Message = "Skill loaded: name={Name} scope={Scope} chars={Chars}")]
    public static partial void SkillLoaded(ILogger logger, string name, string? scope, int chars);

    [LoggerMessage(EventId = 3, Level = LogLevel.Debug, Message = "Skill refused by the invocation policy: name={Name} reason={Reason}")]
    public static partial void SkillRefused(ILogger logger, string name, string reason);
}
