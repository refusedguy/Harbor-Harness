using System.Buffers;
using System.Text;
using Harbor.Abstractions.Extensions;
using Harbor.Abstractions.Providers;
using Harbor.Abstractions.Sessions;
using Harbor.Abstractions.Tools;

namespace Harbor.Application.Sessions;

/// <summary>
///     Measured size of the API tool-definition table.
/// </summary>
/// <param name="Count">Number of tool definitions in the table.</param>
/// <param name="Bytes">
///     UTF-8 byte length of the canonical JSON array carrying each tool's name,
///     description and input schema. This is the payload size, not a token count.
/// </param>
/// <param name="TokensEstimated">Local heuristic estimate of the canonical JSON text.</param>
public readonly record struct ToolDefinitionMetrics(int Count, long Bytes, int TokensEstimated);

/// <summary>
///     Fixed-overhead budget math for a request. The fixed overhead is the
///     assembled system prompt (which already includes the skill catalog and
///     project context) plus the API tool-definition table. Output tokens and
///     a safety reserve are subtracted before history gets a share.
/// </summary>
/// <param name="ContextWindow">Model context window; 0 means unknown.</param>
/// <param name="ReservedOutputTokens">Tokens reserved for the model response.</param>
/// <param name="FixedOverheadTokens">Estimated system prompt plus tool-definition tokens.</param>
/// <param name="SafetyReserveTokens">Headroom kept below the usable input budget.</param>
/// <param name="AvailableInputTokens">Window minus output reserve and fixed overhead before the safety reserve.</param>
/// <param name="HistoryBudgetTokens">Maximum estimated history before compaction triggers.</param>
/// <param name="RemainingBudgetTokens">Available input tokens minus the supplied history estimate.</param>
/// <param name="FitsWithEmptyHistory">Whether overhead and output reserve leave any room for history.</param>
public readonly record struct ContextBudgetPlan(
    int ContextWindow,
    int ReservedOutputTokens,
    int FixedOverheadTokens,
    int SafetyReserveTokens,
    int AvailableInputTokens,
    int HistoryBudgetTokens,
    int RemainingBudgetTokens,
    bool FitsWithEmptyHistory)
{
    /// <summary>Whether room remains for at least some history after overhead and output reserve.</summary>
    public bool CanCompactHistory => FitsWithEmptyHistory;
}

/// <summary>
///     Per-request context breakdown for observability. The fields stay in
///     three distinct units: character lengths, local token estimates, and the
///     provider's actual input-token count when it reported one.
/// </summary>
/// <param name="SystemPromptChars">UTF-16 character length of the assembled system prompt.</param>
/// <param name="SystemPromptTokensEstimated">
///     Local token estimate of the whole assembled system prompt. It already
///     includes the skill catalog and project-context sections; those are
///     subsets reported separately and must not be added again.
/// </param>
/// <param name="ToolDefinitionCount">Number of API tool definitions sent with the request.</param>
/// <param name="ToolDefinitionBytes">Canonical JSON UTF-8 byte length of the tool-definition table.</param>
/// <param name="ToolDefinitionTokensEstimated">Local token estimate of the tool-definition table.</param>
/// <param name="SkillCatalogCount">Number of model-facing skills available; the rendered catalog may be bounded below this count for small windows.</param>
/// <param name="SkillCatalogChars">Character length of the rendered skill catalog section.</param>
/// <param name="SkillCatalogTokensEstimated">Local token estimate of the rendered skill catalog section.</param>
/// <param name="ProjectContextTokensEstimated">
///     Local token estimate of the rendered dynamic project-context block. This
///     is a subset of <paramref name="SystemPromptTokensEstimated" />.
/// </param>
/// <param name="MessageHistoryTokensEstimated">Local token estimate of the message history sent with the request.</param>
/// <param name="ProviderInputTokensActual">
///     Provider-reported prompt tokens (uncached plus cache-read plus cache-write),
///     or null when the provider reported no usage. Never filled from a local estimate.
/// </param>
/// <param name="ContextWindow">Model context window; 0 means the provider reported none.</param>
/// <param name="ReservedOutputTokens">Tokens reserved for the model response (the model output cap).</param>
/// <param name="EstimatedRemainingBudget">
///     <c>context_window - reserved_output_tokens - (system_prompt_tokens_estimated +
///     tool_definition_tokens_estimated + message_history_tokens_estimated)</c>, or null
///     when the context window is unknown. Negative values mean the local estimate
///     already exceeds the budget.
/// </param>
public sealed record ContextObservabilitySnapshot(
    int SystemPromptChars,
    int SystemPromptTokensEstimated,
    int ToolDefinitionCount,
    long ToolDefinitionBytes,
    int ToolDefinitionTokensEstimated,
    int SkillCatalogCount,
    int SkillCatalogChars,
    int SkillCatalogTokensEstimated,
    int ProjectContextTokensEstimated,
    int MessageHistoryTokensEstimated,
    long? ProviderInputTokensActual,
    int ContextWindow,
    int ReservedOutputTokens,
    int? EstimatedRemainingBudget);

/// <summary>
///     Pure context-size measurement used by the trace flight recorder and by
///     deterministic budget tests. No prompt content is copied into metrics:
///     only lengths, counts and estimates are returned.
/// </summary>
public static class ContextObservability
{
    private static readonly HeuristicTokenEstimator DefaultEstimator = new();

    /// <summary>
    ///     Measures the API tool-definition table as a canonical JSON array of
    ///     <c>{name, description, input_schema}</c> objects.
    /// </summary>
    /// <param name="toolDefinitions">The definitions sent to the provider.</param>
    /// <param name="estimator">Token estimator; null uses the default heuristic estimator.</param>
    /// <returns>Count, UTF-8 bytes and local token estimate.</returns>
    public static ToolDefinitionMetrics MeasureToolDefinitions(
        IReadOnlyList<ToolDefinition> toolDefinitions,
        ITokenEstimator? estimator = null)
    {
        Ensure.NotNull(toolDefinitions);
        estimator ??= DefaultEstimator;
        if (toolDefinitions.Count == 0)
        {
            return new ToolDefinitionMetrics(0, 0, 0);
        }

        var buffer = new ArrayBufferWriter<byte>(256);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartArray();
            for (int i = 0; i < toolDefinitions.Count; i++)
            {
                ToolDefinition tool = toolDefinitions[i];
                writer.WriteStartObject();
                writer.WriteString("name", tool.Name);
                writer.WriteString("description", tool.Description);
                writer.WritePropertyName("input_schema");
                tool.InputSchema.RootElement.WriteTo(writer);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
        }

        long bytes = buffer.WrittenCount;
        string canonicalJson = Encoding.UTF8.GetString(buffer.WrittenSpan);
        int tokens = estimator.Estimate(canonicalJson);
        return new ToolDefinitionMetrics(toolDefinitions.Count, bytes, tokens);
    }

    /// <summary>
    ///     Measures the prompt, tool table, skill catalog, project context and
    ///     message history for one request. Skill and project-context sizes are
    ///     rendered through the same helpers the prompt builder uses, so they
    ///     measure the exact sections the model receives.
    /// </summary>
    /// <param name="systemPrompt">The assembled system prompt string.</param>
    /// <param name="toolDefinitions">The API tool definitions sent with the request.</param>
    /// <param name="skills">The model-facing skills rendered into the prompt.</param>
    /// <param name="contextFiles">The project context files rendered into the prompt.</param>
    /// <param name="messageHistory">The history sent with the request (after compaction/truncation).</param>
    /// <param name="model">The model whose window and output cap bound the budget.</param>
    /// <param name="estimator">Token estimator; null uses the default heuristic estimator.</param>
    /// <param name="providerInputTokensActual">Provider-reported prompt tokens, when already known.</param>
    /// <returns>The measured snapshot.</returns>
    public static ContextObservabilitySnapshot Measure(
        string systemPrompt,
        IReadOnlyList<ToolDefinition> toolDefinitions,
        IReadOnlyList<SkillDescriptor> skills,
        IReadOnlyList<ContextFile> contextFiles,
        IReadOnlyList<AgentMessage> messageHistory,
        ModelInfo model,
        ITokenEstimator? estimator = null,
        long? providerInputTokensActual = null)
    {
        Ensure.NotNull(toolDefinitions);
        estimator ??= DefaultEstimator;
        return Measure(
            systemPrompt,
            MeasureToolDefinitions(toolDefinitions, estimator),
            skills,
            contextFiles,
            messageHistory,
            model,
            estimator,
            providerInputTokensActual);
    }

    /// <summary>
    ///     Measures one request using an already-built tool-definition
    ///     measurement, so the runner can cache that cold-path calculation while
    ///     the tool table reference is unchanged.
    /// </summary>
    /// <param name="systemPrompt">The assembled system prompt string.</param>
    /// <param name="toolDefinitions">Precomputed tool-definition metrics.</param>
    /// <param name="skills">The model-facing skills rendered into the prompt.</param>
    /// <param name="contextFiles">The project context files rendered into the prompt.</param>
    /// <param name="messageHistory">The history sent with the request (after compaction/truncation).</param>
    /// <param name="model">The model whose window and output cap bound the budget.</param>
    /// <param name="estimator">Token estimator; null uses the default heuristic estimator.</param>
    /// <param name="providerInputTokensActual">Provider-reported prompt tokens, when already known.</param>
    /// <returns>The measured snapshot.</returns>
    public static ContextObservabilitySnapshot Measure(
        string systemPrompt,
        ToolDefinitionMetrics toolDefinitions,
        IReadOnlyList<SkillDescriptor> skills,
        IReadOnlyList<ContextFile> contextFiles,
        IReadOnlyList<AgentMessage> messageHistory,
        ModelInfo model,
        ITokenEstimator? estimator = null,
        long? providerInputTokensActual = null)
    {
        Ensure.NotNull(systemPrompt);
        Ensure.NotNull(skills);
        Ensure.NotNull(contextFiles);
        Ensure.NotNull(messageHistory);
        Ensure.NotNull(model);
        estimator ??= DefaultEstimator;

        int systemPromptChars = systemPrompt.Length;
        int systemPromptTokens = estimator.Estimate(systemPrompt);

        int skillCatalogChars = 0;
        int skillCatalogTokens = 0;
        if (skills.Count > 0)
        {
            using StringBuilderPool.PooledStringBuilder rented = StringBuilderPool.Rent(256);
            SystemPromptBuilder.AppendSkillsSection(rented.Builder, skills, model.ContextWindow);
            string catalog = rented.Builder.ToString();
            skillCatalogChars = catalog.Length;
            skillCatalogTokens = estimator.Estimate(catalog);
        }

        int projectContextTokens = 0;
        if (contextFiles.Count > 0)
        {
            string block = SystemPromptBuilder.BuildDynamicContextBlock(contextFiles);
            projectContextTokens = estimator.Estimate(block);
        }

        int messageHistoryTokens = estimator.EstimateMessages(messageHistory);
        int reservedOutputTokens = Math.Max(0, model.MaxOutputTokens);
        int? remaining = ComputeRemainingBudget(
            model.ContextWindow,
            reservedOutputTokens,
            systemPromptTokens,
            toolDefinitions.TokensEstimated,
            messageHistoryTokens);

        return new ContextObservabilitySnapshot(
            systemPromptChars,
            systemPromptTokens,
            toolDefinitions.Count,
            toolDefinitions.Bytes,
            toolDefinitions.TokensEstimated,
            skills.Count,
            skillCatalogChars,
            skillCatalogTokens,
            projectContextTokens,
            messageHistoryTokens,
            providerInputTokensActual,
            model.ContextWindow,
            reservedOutputTokens,
            remaining);
    }

    /// <summary>
    ///     Recomputes only the message-history estimate and remaining budget of
    ///     an existing snapshot, for a request rebuilt from a different history
    ///     (for example after reactive overflow compaction). Prompt, tool, skill
    ///     and project-context measurements are preserved unchanged.
    /// </summary>
    /// <param name="snapshot">The snapshot measured before the history changed.</param>
    /// <param name="messageHistory">The new history sent with the request.</param>
    /// <param name="estimator">Token estimator; null uses the default heuristic estimator.</param>
    /// <returns>The updated snapshot.</returns>
    public static ContextObservabilitySnapshot WithMessageHistory(
        ContextObservabilitySnapshot snapshot,
        IReadOnlyList<AgentMessage> messageHistory,
        ITokenEstimator? estimator = null)
    {
        Ensure.NotNull(snapshot);
        Ensure.NotNull(messageHistory);
        estimator ??= DefaultEstimator;

        int messageHistoryTokens = estimator.EstimateMessages(messageHistory);
        int? remaining = ComputeRemainingBudget(
            snapshot.ContextWindow,
            snapshot.ReservedOutputTokens,
            snapshot.SystemPromptTokensEstimated,
            snapshot.ToolDefinitionTokensEstimated,
            messageHistoryTokens);
        return snapshot with
        {
            MessageHistoryTokensEstimated = messageHistoryTokens,
            EstimatedRemainingBudget = remaining,
        };
    }

    /// <summary>Computes the signed local remaining budget for the request.</summary>
    /// <param name="contextWindow">Model context window; 0 means unknown.</param>
    /// <param name="reservedOutputTokens">Tokens reserved for the response.</param>
    /// <param name="systemPromptTokensEstimated">Estimated system prompt tokens.</param>
    /// <param name="toolDefinitionTokensEstimated">Estimated tool-definition tokens.</param>
    /// <param name="messageHistoryTokensEstimated">Estimated history tokens.</param>
    /// <returns>The signed remaining budget, or null when the window is unknown.</returns>
    public static int? ComputeRemainingBudget(
        int contextWindow,
        int reservedOutputTokens,
        int systemPromptTokensEstimated,
        int toolDefinitionTokensEstimated,
        int messageHistoryTokensEstimated)
    {
        if (contextWindow <= 0)
        {
            return null;
        }

        return contextWindow
            - reservedOutputTokens
            - systemPromptTokensEstimated
            - toolDefinitionTokensEstimated
            - messageHistoryTokensEstimated;
    }

    /// <summary>
    ///     Computes the fixed-overhead budget plan. The skill catalog and project
    ///     context are subsets of the system prompt and are never added again.
    /// </summary>
    /// <param name="model">The model whose window and output cap bound the budget.</param>
    /// <param name="fixedOverheadTokens">System prompt estimate plus tool-definition table estimate.</param>
    /// <param name="reserveTokens">Configured compaction reserve floor.</param>
    /// <param name="messageHistoryTokens">Estimated history tokens, or 0 for the overhead-only plan.</param>
    /// <returns>The budget plan; all fields are signed except the clamped safety reserve.</returns>
    public static ContextBudgetPlan ComputeBudget(
        ModelInfo model,
        int fixedOverheadTokens,
        int reserveTokens = CompactionPolicy.DefaultReserveTokens,
        int messageHistoryTokens = 0)
    {
        Ensure.NotNull(model);
        int window = model.ContextWindow;
        int reserved = Math.Max(0, model.MaxOutputTokens);
        int overhead = Math.Max(0, fixedOverheadTokens);
        int history = Math.Max(0, messageHistoryTokens);

        if (window <= 0)
        {
            return new ContextBudgetPlan(0, reserved, overhead, 0, 0, 0, 0, false);
        }

        int available = window - reserved - overhead;
        bool fits = available > 0;
        int safety = 0;
        int historyBudget = 0;
        if (fits)
        {
            int effectiveReserve = TokenTracker.ResolveEffectiveReserve(model, reserveTokens);
            safety = Math.Min(effectiveReserve, available / 2);
            historyBudget = available - safety;
        }

        return new ContextBudgetPlan(
            window,
            reserved,
            overhead,
            safety,
            available,
            historyBudget,
            available - history,
            fits);
    }

    /// <summary>Returns the fixed overhead estimate carried by an existing snapshot.</summary>
    public static int FixedOverheadTokens(ContextObservabilitySnapshot snapshot)
    {
        Ensure.NotNull(snapshot);
        return snapshot.SystemPromptTokensEstimated + snapshot.ToolDefinitionTokensEstimated;
    }
}
