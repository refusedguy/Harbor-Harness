using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Tools;
namespace Harbor.Abstractions.Sessions;
/// <summary>
///     Builds system prompt from agent definition, tools, context files, etc.
///     Implements Builder pattern (GOF).
/// </summary>
/// <remarks>
///     <para>
///         The system prompt builder is responsible for assembling the prompt that anchors every
///         LLM call in a turn. The default <c>SystemPromptBuilder</c> in <c>Harbor.Application</c> produces
///         a Markdown document with sections for environment, agent instructions, available tools,
///         MCP instructions, skills, and project context files.
///     </para>
///     <para>
///         Implementations MUST be thread-safe.
///     </para>
///     <para>
///         Implementations MUST also be <b>pure functions of the context</b>: the
///         same context yields the same prompt, byte for byte, at any time of
///         day. #814: this was implied and never stated, which let a wall-clock
///         read into the prompt — <c>- Today: 2026-09-29</c> — reach the model
///         through a cache that cannot be keyed on a date, so a session left
///         open across midnight kept serving yesterday's. Anything the prompt
///         needs that varies — the date, a machine name, a counter — arrives as a
///         member of <see cref="SystemPromptContext" />, where the cache key
///         already reaches it. Enforced by <c>PromptClockPurityRule</c> in the
///         architecture tests.
///     </para>
/// </remarks>
public interface ISystemPromptBuilder
{
    /// <summary>
    ///     Build the system prompt string from the supplied context.
    /// </summary>
    /// <param name="context">The prompt context (agent, model, tools, files, skills, etc.).</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The assembled system prompt string.</returns>
    public Task<string> BuildAsync(SystemPromptContext context, CancellationToken ct = default);
}

/// <summary>
///     Context for <see cref="ISystemPromptBuilder.BuildAsync" />.
/// </summary>
/// <param name="Agent">The agent definition driving this run.</param>
/// <param name="Model">The model being called.</param>
/// <param name="Tools">The tools available to the model this turn.</param>
/// <param name="ContextFiles">Project context files to embed (e.g. AGENTS.md, CLAUDE.md).</param>
/// <param name="Skills">Skills available for the model to load.</param>
/// <param name="McpInstructions">Optional MCP server instructions.</param>
/// <param name="WorkingDirectory">The current working directory.</param>
public sealed record SystemPromptContext(
    AgentDefinition Agent,
    ModelInfo Model,
    IReadOnlyList<ToolDescriptor> Tools,
    IReadOnlyList<ContextFile> ContextFiles,
    IReadOnlyList<SkillDescriptor> Skills,
    string? McpInstructions,
    string WorkingDirectory)
{
    /// <summary>
    ///     Specialized tools held back from the API tool table for this turn.
    ///     Rendered as a compact catalog rather than full definitions, so the
    ///     model can see what exists without paying the schema cost.
    /// </summary>
    public IReadOnlyList<ToolDescriptor> DeferredTools { get; init; } = Array.Empty<ToolDescriptor>();
}

/// <summary>
///     A project context file to embed in the system prompt.
/// </summary>
/// <param name="Path">The file path (for display).</param>
/// <param name="Content">The file's contents.</param>
public sealed record ContextFile(string Path, string Content);

/// <summary>
///     A skill available for the model to load.
/// </summary>
/// <param name="Name">The skill name.</param>
/// <param name="Description">A short description of when to use the skill.</param>
/// <param name="FilePath">The path to the skill file (typically a Markdown file).</param>
public sealed record SkillDescriptor(
    string Name,
    string Description,
    string FilePath)
{
    /// <summary>
    ///     Whether the MODEL may invoke this skill. Defaults to true.
    /// </summary>
    /// <remarks>
    ///     The flag is the skill's own, declared where the skill is declared
    ///     (the file's front-matter) or by the provider that supplies it — not
    ///     a decision the caller site makes. A slash-command-shaped workflow is
    ///     useful to the human and noise to the model, and this is the flag
    ///     that says so.
    /// </remarks>
    public bool ModelInvocable { get; init; } = true;

    /// <summary>
    ///     Whether the HUMAN may invoke this skill. Defaults to true.
    /// </summary>
    /// <remarks>
    ///     The mirror of <see cref="ModelInvocable" />: a prompt fragment the
    ///     model should follow on its own can be noise to the human, who asked
    ///     a question rather than for a checklist.
    /// </remarks>
    public bool UserInvocable { get; init; } = true;
}

/// <summary>
///     Provides skill discovery and content loading for a working directory.
/// </summary>
/// <remarks>
///     A provider is a SOURCE of skills, not a skill: the filesystem, a
///     plugin's bundled catalog, a remote service. Several providers may be
///     registered at once, and <see cref="ISkillRegistry" /> merges them.
/// </remarks>
public interface ISkillProvider
{
    /// <summary>
    ///     The provider's name. Unique among the registered providers; it is
    ///     what a duplicate-skill warning names.
    /// </summary>
    string Name { get; }

    /// <summary>
    ///     The provider's rank. When two providers offer the same skill name,
    ///     the HIGHER rank wins; equal ranks are broken by the provider name
    ///     (ordinal), so the outcome never depends on registration order.
    /// </summary>
    /// <remarks>
    ///     The rank is a number the provider declares, not the order it
    ///     happened to be registered in — which is what makes the rule
    ///     predictable when a second source is added.
    /// </remarks>
    int Priority { get; }

    /// <summary>List all available skills for the given working directory.</summary>
    IReadOnlyList<SkillDescriptor> GetSkills(string workingDirectory);

    /// <summary>Read the full content of a skill by name.</summary>
    /// <returns>The skill's Markdown content, or null if not found.</returns>
    string? ReadSkill(string workingDirectory, string name);
}
