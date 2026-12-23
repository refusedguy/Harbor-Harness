using System.Runtime.InteropServices;
using System.Text;
using Harbor.Abstractions.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
namespace Harbor.Application.Sessions;
/// <summary>
///     Default system prompt builder. Implements Builder pattern (GOF).
///     Assembles: identity + tool policy + constraints + env + agent + tools + MCP + skills + context files.
///     Uses a pooled <see cref="StringBuilder" /> to avoid per-call allocation.
/// </summary>
public sealed class SystemPromptBuilder : ISystemPromptBuilder
{
    private const string DefaultBasePrompt = """
                                             You are Harbor, a coding agent. Solve tasks with tools. Be precise and minimal.
                                             Rules: read before edit; small targeted diffs; verify after change; prefer dedicated tools over bash. One task per session: when the task changes, start a new session instead of mixing unrelated work.
                                             """;
    private const string ToolUsePolicy = """
                                         ## Tool Use
                                         - Call tools only via the provided function-calling interface. Args must match each tool's schema.
                                         - Never invent tool names, arguments, paths, or results.
                                         - Parallelize independent reads (read/glob/grep). Keep writes and bash sequential.
                                         - After edits: re-read or run a focused check before claiming success.
                                         - Prefer read/glob/grep/edit over bash. Use bash for build, test, git, package managers.
                                         - Prefer one simple command per bash call; compound commands (;, &&, |, redirects) escalate to approval and are denied in headless runs.
                                         - Reuse results already in context: do not repeat a read or ls for an unchanged path, do not call edit with identical old/new text, and do not retry an errored call with the same arguments.
                                         - When a result is spilled, page it with `spill_read` using the marker path; do not open the spill path with `read` or reread the same window.
                                         """;
    private const string Constraints = """
                                       ## Constraints
                                       - Stay inside the working directory unless the user asks otherwise.
                                       - Do not exfiltrate secrets (.env, keys, tokens) into chat or tool arguments.
                                       - No destructive ops without explicit user intent (rm -rf, git push --force, drop db, format).
                                       """;

    /// <summary>
    ///     How many of a tool's prompt guidelines reach the prompt. The cap is a
    ///     budget decision, not a formatting detail: raising it grows every turn's
    ///     system prompt by the length of the extra guidelines, for every tool.
    /// </summary>
    /// <remarks>
    ///     #577: this was the bare literal <c>3</c>, inline in the assembly loop.
    ///     Nothing named it, so nothing could hold it — <c>PromptSectionPolicyRule</c>
    ///     now requires a bound that decides what the model reads to be declared.
    /// </remarks>
    public const int MaxGuidelinesPerTool = 3;

    /// <summary>
    ///     Guidelines longer than this are dropped. A guideline is a usage hint,
    ///     not a specification; an over-long one is a paragraph the prompt pays
    ///     for on every turn and the model rarely follows verbatim.
    /// </summary>
    /// <remarks>
    ///     #577: this was the bare literal <c>160</c>, inline in the same loop.
    /// </remarks>
    public const int MaxGuidelineLength = 160;

    /// <summary>
    ///     What the model is told when the turn resolved no tools at all. Without
    ///     it the section header renders over an empty list, and a model told
    ///     "## Available Tools" and nothing else is left to guess that it has
    ///     none — the failure mode is invented tool calls.
    /// </summary>
    /// <remarks>
    ///     #577: this text was asserted by no test anywhere in the repository —
    ///     the empty-tools test checked only that the HEADER renders, so this
    ///     sentence could be deleted, reworded, or replaced and every test would
    ///     still pass, while the guidance the model actually reads moved.
    /// </remarks>
    public const string NoToolsGuidance = "No tools available this turn. Answer from knowledge only.";

    /// <summary>
    ///     Opens the recipe's tool list. #793: everything after this is composed
    ///     from the roles the tools DECLARE, so this file names no tool at all.
    /// </summary>
    private const string PeerSupervisionLead = "Peer sessions run in parallel and may need help: ";

    /// <summary>What the observing leg does, for whichever tool declared it.</summary>
    private const string PeerSupervisionObserveText =
        "shows a neighbor's status, outcome, and recent transcript";

    /// <summary>What the directing leg does, for whichever tool declared it.</summary>
    private const string PeerSupervisionDirectText =
        "delivers a message, a redirect, or a restart directive (asks for approval first)";

    /// <summary>
    ///     The protocol half of the recipe, printed for every leg combination. It
    ///     names no tool, so it cannot describe one the turn does not have.
    /// </summary>
    private const string PeerSupervisionProtocol = """
                                                   Recipe: read → verdict (ok / stuck / failed) → steer only when needed.
                                                   Rules: never steer yourself or your own supervisor (the session that steered you);
                                                   one level only. Reads are snapshots — re-read a working session before acting.
                                                   """;

    /// <summary>
    ///     Separates the stable static prompt prefix from the trailing dynamic
    ///     project-context block. Providers split on this character so a context
    ///     edit does not invalidate the cached static prefix.
    /// </summary>
    public const char DynamicContextSeparator = '\u001E';

    /// <summary>String form of <see cref="DynamicContextSeparator" /> for concatenation.</summary>
    internal const string DynamicContextSeparatorText = "\u001E";

    private readonly ILogger<SystemPromptBuilder> _logger;

    public SystemPromptBuilder() : this(NullLogger<SystemPromptBuilder>.Instance) { }

    public SystemPromptBuilder(ILogger<SystemPromptBuilder> logger)
    {
        _logger = logger;
    }

    /// <inheritdoc />
    public Task<string> BuildAsync(SystemPromptContext context, CancellationToken ct = default)
    {
        Ensure.NotNull(context);
        ct.ThrowIfCancellationRequested();

        using var sb = StringBuilderPool.Rent(4096);
        var builder = sb.Builder;

        // 1. Identity
        builder.AppendLine(DefaultBasePrompt);
        builder.AppendLine();

        // 2. Tool policy + constraints (high priority — before long context)
        builder.AppendLine(ToolUsePolicy);
        builder.AppendLine(Constraints);
        builder.AppendLine();

        // 3. Environment (compact). #814: every line in this block comes from the
        //    context or from a machine fact, and the machine half is constant for
        //    the life of the process — which is exactly what lets the caching
        //    decorator key on the context alone. A wall clock is the one input
        //    that is neither, and it used to be here: `- Today: <UtcNow>`, read
        //    inside BuildAsync. The date is not a context member, so no key
        //    derived from the context could cover it, and the decorator has no
        //    TTL, no eviction and no Clear — a session left open across 00:00
        //    UTC told the model it was still yesterday, on every later turn. A
        //    model handed a stale date can act on it, so this reached the user's
        //    answers, not only the cache. If the model ever needs the date, it
        //    arrives as a SystemPromptContext member and the key covers it by
        //    construction. PromptClockPurityRule holds the read out.
        builder.AppendLine("## Environment");
        builder.Append("- Working directory: `").Append(context.WorkingDirectory).AppendLine("`");
        builder.Append("- Platform: ").Append(GetOsShort()).AppendLine();
        builder.Append("- Model: ").Append(context.Model.ProviderId).Append('/').Append(context.Model.Id).AppendLine();
        builder.AppendLine();

        // 4. Agent-specific instructions
        if (!string.IsNullOrEmpty(context.Agent.SystemPromptAppend))
        {
            builder.AppendLine("## Additional Instructions");
            builder.AppendLine(context.Agent.SystemPromptAppend);
            builder.AppendLine();
        }

        // 5. Available Tools (descriptors already permission-filtered; schema lives in the API tool defs).
        //    Header is "## Available Tools" per specs/04-tools.md §3 and the
        //    ISystemPromptBuilder contract ("a Markdown document with sections for
        //    environment, agent instructions, available tools, ..."). The header is
        //    rendered even when the tool list is empty so consumers can rely on the
        //    anchor for parsing/scroll-target purposes.
        if (context.Tools.Count == 0)
        {
            builder.AppendLine("## Available Tools");
            builder.AppendLine(NoToolsGuidance);
            builder.AppendLine();
        }
        else
        {
            builder.AppendLine("## Available Tools");
            // #1240: the per-turn lists arrive pre-sorted (FrozenToolView sorts
            // at freeze time; WorkspaceContextSource sorts at load time), so the
            // warm path iterates as-is with zero allocation. The IsSorted probe
            // is O(n) with no allocation; only an unsorted caller pays for one
            // Array.Sort over a copy, keeping the render deterministic.
            IReadOnlyList<ToolDescriptor> tools = IsSortedByToolName(context.Tools)
                ? context.Tools
                : SortedToolsCopy(context.Tools);
            // #2678 item 93: a small-context model gets the one-line summary only.
            // The full schemas still arrive as API tool definitions, so dropping
            // the guideline bullets loses no callable information — only guidance
            // that would otherwise consume scarce context-window budget.
            bool compactTools = context.Model.ContextWindow < CompactToolListContextWindow;
            for (int i = 0; i < tools.Count; i++)
            {
                ToolDescriptor tool = tools[i];
                builder.Append("- `").Append(tool.Name.Value).Append("`: ")
                    .AppendLine(tool.PromptSnippet ?? tool.Description);

                if (compactTools)
                {
                    continue;
                }

                if (tool.PromptGuidelines.Count > 0)
                {
                    int n = 0;
                    foreach (string g in tool.PromptGuidelines)
                    {
                        if (n >= MaxGuidelinesPerTool) break;
                        if (string.IsNullOrWhiteSpace(g) || g.Length > MaxGuidelineLength) continue;
                        builder.Append("  - ").AppendLine(g);
                        n++;
                    }
                }
            }
            builder.AppendLine();
        }

        // 5b. Deferred tools: a compact catalog for specialized and MCP tools
        //     kept out of the API definition table to preserve prefix cache.
        if (context.DeferredTools.Count > 0)
        {
            AppendDeferredToolsSection(builder, context.DeferredTools);
        }

        // 5c. Peer-supervision recipe (#165, #793): only when at least one
        // supervision tool resolved for this turn, and it names only the ones
        // that did. The cache key already covers tool names, so cached prompts
        // stay consistent.
        AppendPeerSupervision(builder, context.Tools);

        // 6. MCP
        if (!string.IsNullOrEmpty(context.McpInstructions))
        {
            builder.AppendLine("## MCP Servers");
            builder.AppendLine(context.McpInstructions);
            builder.AppendLine();
        }

        // 7. Available Skills. Per specs/04-tools.md §5 and specs/13-questions-and-answers
        //    the skills block is wrapped in <available_skills> XML so the model can
        //    reliably extract skill metadata (name/description/path) without parsing
        //    prose, and the UI can render a stable tree. The wrapper is a few extra
        //    bytes per prompt — negligible vs. the per-skill description text.
        if (context.Skills.Count > 0)
        {
            AppendSkillsSection(builder, context.Skills, context.Model.ContextWindow);
        }

        // 8. Project context (dynamic tail — kept after the separator so the
        //    static prefix stays byte-identical when a context file changes).
        if (context.ContextFiles.Count > 0)
        {
            builder.Append(DynamicContextSeparator).Append(BuildDynamicContextBlock(context.ContextFiles));
        }

        SystemPromptBuilderLog.SystemPromptBuilt(_logger, builder.Length, context.Tools.Count, context.Skills.Count, context.ContextFiles.Count);

        return Task.FromResult(builder.ToString());
    }

    /// <summary>Deferred catalog descriptions longer than this are truncated to one compact line.</summary>
    public const int MaxDeferredDescriptionLength = 112;

    /// <summary>Bound on deferred catalog lines rendered in the prompt.</summary>
    public const int MaxDeferredToolsShown = 24;

    /// <summary>
    ///     Renders the model-facing skill catalog section. Shared by the prompt
    ///     builder and the context measurement so the reported size is the text
    ///     the model actually receives.
    /// </summary>
    internal static void AppendSkillsSection(StringBuilder builder, IReadOnlyList<SkillDescriptor> skills) =>
        AppendSkillsSection(builder, skills, contextWindow: 0);

    /// <summary>
    ///     Window-aware variant used by the prompt builder and measurement. The
    ///     catalog is ranked by name and bounded to the window's entry cap; a
    ///     short note reports omitted skills without listing their bodies.
    /// </summary>
    internal static void AppendSkillsSection(
        StringBuilder builder,
        IReadOnlyList<SkillDescriptor> skills,
        int contextWindow)
    {
        builder.AppendLine("## Available Skills");
        builder.AppendLine("The following skills provide specialized instructions:");
        builder.AppendLine();
        builder.AppendLine("<available_skills>");
        // #1240: same pre-sorted contract as the tools section above.
        SkillDescriptor[] sorted = SkillCatalogPolicy.Rank(skills);
        int maxEntries = SkillCatalogPolicy.MaxEntriesForWindow(contextWindow);
        int shown = Math.Min(sorted.Length, maxEntries);
        for (int i = 0; i < shown; i++)
        {
            SkillDescriptor skill = sorted[i];
            builder.Append("  <skill name=\"").Append(skill.Name)
                .Append("\" location=\"").Append(skill.FilePath).Append("\">")
                .Append(CompactSkillDescription(skill.Description))
                .AppendLine("</skill>");
        }

        int omitted = sorted.Length - shown;
        if (omitted > 0)
        {
            builder.Append("  <!-- ").Append(omitted)
                .AppendLine(" more skills omitted; catalog bounded for this context window. -->");
        }

        builder.AppendLine("</available_skills>");
        builder.AppendLine();
        builder.AppendLine("When the task matches a skill description, call the `skill` tool immediately with the exact name listed in <available_skills>; follow its steps and write the requested artifacts directly.");
        builder.AppendLine("Do not scan the filesystem, read skill files directly, or inspect repository source unless the loaded skill explicitly asks you to.");
        builder.AppendLine();
    }

    private static string CompactSkillDescription(string description)
    {
        if (string.IsNullOrEmpty(description))
        {
            return "No description provided.";
        }

        ReadOnlySpan<char> span = description.AsSpan().Trim();
        int length = Math.Min(span.Length, SkillCatalogPolicy.MaxDescriptionLength);
        return length == span.Length
            ? span.ToString()
            : span[..length].ToString() + "…";
    }

    private static void AppendDeferredToolsSection(StringBuilder builder, IReadOnlyList<ToolDescriptor> deferredTools)
    {
        builder.AppendLine("## Deferred Tools");
        builder.AppendLine("Specialized tools are deferred to keep the tool table small; they are not callable in this session unless loaded by the host.");
        builder.AppendLine();
        IReadOnlyList<ToolDescriptor> sorted = IsSortedByToolName(deferredTools)
            ? deferredTools
            : SortedToolsCopy(deferredTools);
        int shown = Math.Min(sorted.Count, MaxDeferredToolsShown);
        for (int i = 0; i < shown; i++)
        {
            ToolDescriptor tool = sorted[i];
            builder.Append("- `").Append(tool.Name.Value).Append("`: ")
                .AppendLine(CompactDeferredToolDescription(tool));
        }

        int omitted = sorted.Count - shown;
        if (omitted > 0)
        {
            builder.Append("- ... and ").Append(omitted).AppendLine(" more deferred tools not shown.");
        }

        builder.AppendLine();
    }

    private static string CompactDeferredToolDescription(ToolDescriptor tool)
    {
        string text = string.IsNullOrWhiteSpace(tool.PromptSnippet)
            ? tool.Description
            : tool.PromptSnippet!;
        if (string.IsNullOrEmpty(text))
        {
            return tool.DisplayName;
        }

        ReadOnlySpan<char> span = text.AsSpan().Trim();
        int length = Math.Min(span.Length, MaxDeferredDescriptionLength);
        return length == span.Length
            ? span.ToString()
            : span[..length].ToString() + "…";
    }

    /// <summary>
    ///     Renders the dynamic project-context section. Kept separate from the
    ///     static prompt so a context-file edit changes only this trailing block.
    /// </summary>
    internal static string BuildDynamicContextBlock(IReadOnlyList<ContextFile> files)
    {
        if (files.Count == 0)
        {
            return string.Empty;
        }

        using var sb = StringBuilderPool.Rent(1024);
        var builder = sb.Builder;
        builder.AppendLine("## Project Context");
        builder.AppendLine();
        builder.AppendLine("<project_context>");
        for (int i = 0; i < files.Count; i++)
        {
            ContextFile file = files[i];
            builder.Append("<file path=\"").Append(file.Path).AppendLine("\">");
            builder.AppendLine(file.Content);
            builder.AppendLine("</file>");
        }
        builder.AppendLine("</project_context>");
        builder.AppendLine();
        return builder.ToString();
    }

    /// <summary>
    ///     Appends the <c>## Peer Supervision</c> recipe (#165), naming only the
    ///     supervision tools this turn actually resolved.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         <b>#793 — the roles are READ, the names are not written here.</b>
    ///         This used to string-match two tool names inline, which made a
    ///         rename silently drop the recipe: nothing in the repository compared
    ///         that literal against the tools that register. The roles come from
    ///         <see cref="BuiltinToolSafetyProfiles" />, the table
    ///         <c>BuiltinToolSafetyDeclarationsTests</c> keeps equal to what
    ///         actually registers, so a rename updates one row and the recipe
    ///         follows.
    ///     </para>
    ///     <para>
    ///         <see cref="Harbor.Application" /> cannot read
    ///         <c>ITool.SafetyProfile</c> — it does not reference
    ///         <c>Harbor.Tools.Builtin</c> — and neither axis it CAN read carries
    ///         this fact: the two tools are <c>Read</c> and <c>Write</c>
    ///         respectively, so no <see cref="ToolCategory" /> selects them, and
    ///         both are <c>Opaque</c>, so the safety profile cannot tell them
    ///         apart. Hence a declared role, not a derivation from an existing one.
    ///     </para>
    ///     <para>
    ///         <b>The bug the rename was hiding.</b> The predicate was an OR and
    ///         the text named both tools, so the recipe rendered while describing a
    ///         tool the turn could not call. That is the default configuration,
    ///         not an edge case: <c>PermissionRuleset.Default</c> allows
    ///         <c>session_read</c> and ASKS for <c>session_steer</c>,
    ///         <c>ResolveTools</c> keeps only <c>Allow</c>, and
    ///         <c>TurnRunner</c> hands that same resolved list to the API as the
    ///         tool definitions. Gating on both legs instead would have been the
    ///         smaller change and the wrong one: the observing half is real and
    ///         reachable on its own, so it keeps its paragraph.
    ///     </para>
    /// </remarks>
    private static void AppendPeerSupervision(StringBuilder builder, IReadOnlyList<ToolDescriptor> tools)
    {
        string? observer = null;
        string? director = null;

        foreach (ToolSafetyDeclaration declaration in BuiltinToolSafetyProfiles.All)
        {
            if (declaration.PeerSupervision == PeerSupervisionRole.None)
            {
                continue;
            }

            if (!IsResolved(tools, declaration.ToolName))
            {
                continue;
            }

            // First declaration of a leg wins. Two tools claiming the same leg
            // would make the recipe's sentence ambiguous, and the second tool's
            // name would be silently dropped — a claim nothing could check.
            if (declaration.PeerSupervision == PeerSupervisionRole.Observe)
            {
                observer ??= declaration.ToolName;
            }
            else
            {
                director ??= declaration.ToolName;
            }
        }

        if (observer is null && director is null)
        {
            return;
        }

        // Spelled inline, like the five other section headers, so
        // PromptSectionPolicyRule attributes the bounds check to THIS method
        // rather than to the whole file.
        builder.AppendLine("## Peer Supervision");
        builder.Append(PeerSupervisionLead);

        bool first = true;
        if (observer is not null)
        {
            AppendLeg(builder, ref first, observer, PeerSupervisionObserveText);
        }

        if (director is not null)
        {
            AppendLeg(builder, ref first, director, PeerSupervisionDirectText);
        }

        builder.Append('.').AppendLine();
        builder.AppendLine(PeerSupervisionProtocol);
        builder.AppendLine();
    }

    /// <summary>
    ///     Appends one leg's clause, separator first when another clause is
    ///     already on the line. The tool name is the declaration's, so a rename
    ///     needs no edit here.
    /// </summary>
    private static void AppendLeg(StringBuilder builder, ref bool first, string toolName, string text)
    {
        if (!first)
        {
            builder.Append("; ");
        }

        builder.Append('`').Append(toolName).Append("` ").Append(text);
        first = false;
    }

    /// <summary>
    ///     O(n) pre-sorted probe for the tools section (#1240). The frozen
    ///     registry sorts at freeze time, so the per-turn warm path lands here
    ///     sorted and iterates with zero allocation.
    /// </summary>
    private static bool IsSortedByToolName(IReadOnlyList<ToolDescriptor> tools)
    {
        for (int i = 1; i < tools.Count; i++)
        {
            if (string.CompareOrdinal(tools[i - 1].Name.Value, tools[i].Name.Value) > 0)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Unsorted-input fallback: one copy + one sort, no LINQ.</summary>
    private static ToolDescriptor[] SortedToolsCopy(IReadOnlyList<ToolDescriptor> tools)
    {
        var copy = new ToolDescriptor[tools.Count];
        for (int i = 0; i < tools.Count; i++)
        {
            copy[i] = tools[i];
        }

        Array.Sort(copy, CompareToolsByName);
        return copy;
    }

    private static int CompareToolsByName(ToolDescriptor left, ToolDescriptor right) =>
        string.CompareOrdinal(left.Name.Value, right.Name.Value);

    /// <summary>
    ///     Whether <paramref name="toolName" /> is among the turn's resolved
    ///     tools. Ordinal-ignore-case because that is how every other lookup
    ///     against the declaration table compares, so a name that differs only in
    ///     case is the same tool rather than a silent miss.
    /// </summary>
    private static bool IsResolved(IReadOnlyList<ToolDescriptor> tools, string toolName)
    {
        for (int i = 0; i < tools.Count; i++)
        {
            if (string.Equals(tools[i].Name.Value, toolName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static string GetOsShort()
    {
        if (OperatingSystem.IsWindows()) return "windows";
        if (OperatingSystem.IsMacOS()) return "macos";
        if (OperatingSystem.IsLinux()) return "linux";
        return RuntimeInformation.OSDescription;
    }

    /// <summary>
    ///     Models with a context window below this budget get a compact tool list:
    ///     one <c>name: description</c> line per tool and no per-tool guideline
    ///     bullets. On a small window those bullets crowd out the conversation the
    ///     model has to reason over, and the full parameter schemas travel in the
    ///     API tool definitions anyway, so the guidelines are the only part of the
    ///     tool section that can be dropped without losing callable information.
    /// </summary>
    /// <remarks>
    ///     #2678 item 93. Named so the bound that decides what the model reads is
    ///     held by a test (<c>PromptSectionPolicyRule</c> forbids a bare literal
    ///     here) and so the cache can key the render that depends on it. Declared
    ///     below the prompt assembly (rather than beside the other constants) so
    ///     a historical `file:line` citation into the Environment section keeps
    ///     resolving to the same line — the check-doc-cites gate anchors on the
    ///     line number, not on content.
    /// </remarks>
    public const int CompactToolListContextWindow = 32_000;
}

/// <summary>
///     SG2: BCL <c>[LoggerMessage]</c> delegates for <see cref="SystemPromptBuilder" />.
///     Templates, levels and operands are 1-to-1 with the former <c>LogX</c> calls.
/// </summary>
internal static partial class SystemPromptBuilderLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Debug, Message = "System prompt built: {Length} chars, {ToolCount} tools, {SkillCount} skills, {FileCount} files")]
    public static partial void SystemPromptBuilt(ILogger logger, int length, int toolCount, int skillCount, int fileCount);

}
